using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Native;

namespace ScreenSnap.Services;

public static class ScrollingCaptureService
{
    public static (BitmapSource Combined, int AddedPixels) StitchFrames(
        BitmapSource accumulated,
        BitmapSource nextFrame,
        BitmapSource? previousFrame = null)
    {
        ArgumentNullException.ThrowIfNull(accumulated);
        ArgumentNullException.ThrowIfNull(nextFrame);

        if (accumulated.PixelWidth != nextFrame.PixelWidth || accumulated.PixelWidth <= 0 || nextFrame.PixelHeight <= 0)
            return (accumulated, 0);

        int w = accumulated.PixelWidth;
        int accH = accumulated.PixelHeight;
        int nextH = nextFrame.PixelHeight;
        int stride = w * 4;

        byte[] accBytes = ToBgraBytes(accumulated);
        byte[] nextBytes = ToBgraBytes(nextFrame);
        int prevYOffset = previousFrame is not null && previousFrame.PixelHeight <= accH
            ? accH - previousFrame.PixelHeight
            : Math.Max(0, accH - nextH);
        int prevH = accH - prevYOffset;
        if (prevH != nextH)
            return (accumulated, 0);

        int margin = Math.Min(18, Math.Max(0, w / 10));
        int sampleStart = margin;
        int sampleEnd = Math.Max(sampleStart + 1, w - margin);

        // Identical frame check
        double fullMad = ComputeRegionMad(accBytes, prevYOffset, nextBytes, 0, nextH, stride, sampleStart, sampleEnd);
        if (fullMad < 1.5)
            return (accumulated, 0);

        // Detect fixed sticky top header (up to 35% of frame height)
        int maxHeader = nextH * 35 / 100;
        int headerH = 0;
        while (headerH < maxHeader && ComputeRowMad(accBytes, prevYOffset + headerH, nextBytes, headerH, stride, sampleStart, sampleEnd) < 2.0)
        {
            headerH++;
        }

        // Detect fixed bottom footer (up to 25% of frame height)
        int maxFooter = Math.Min(nextH * 25 / 100, nextH - headerH - 16);
        int footerH = 0;
        while (footerH < maxFooter && ComputeRowMad(accBytes, prevYOffset + nextH - 1 - footerH, nextBytes, nextH - 1 - footerH, stride, sampleStart, sampleEnd) < 2.0)
        {
            footerH++;
        }

        int contentH = nextH - headerH - footerH;
        if (contentH < 24)
            return (accumulated, 0);

        int minOverlap = Math.Clamp(contentH / 4, 24, 140);
        int maxShift = contentH - minOverlap;
        if (maxShift < 4)
            return (accumulated, 0);

        // Search vertical shift dy where prev[headerH + dy .. headerH + contentH] matches next[headerH .. headerH + contentH - dy]
        int bestDy = 0;
        double bestMad = double.MaxValue;
        int step = Math.Max(1, (sampleEnd - sampleStart) / 96);

        for (int dy = 4; dy <= maxShift; dy++)
        {
            int overlap = contentH - dy;
            double mad = ComputeOverlapMad(accBytes, prevYOffset + headerH + dy, nextBytes, headerH, overlap, stride, sampleStart, sampleEnd, step);
            if (mad < bestMad)
            {
                bestMad = mad;
                bestDy = dy;
                if (bestMad < 1.2)
                    break;
            }
        }

        if (bestDy <= 0 || bestMad >= 12.0)
            return (accumulated, 0);

        // Compose: accumulated without footer + newly revealed dy rows + nextFrame's footer
        int baseKeepH = accH - footerH;
        int newTotalH = baseKeepH + bestDy + footerH;
        byte[] combined = new byte[stride * newTotalH];

        Buffer.BlockCopy(accBytes, 0, combined, 0, baseKeepH * stride);
        int newRowsStartInNext = headerH + contentH - bestDy;
        Buffer.BlockCopy(nextBytes, newRowsStartInNext * stride, combined, baseKeepH * stride, bestDy * stride);
        if (footerH > 0)
        {
            int footerStartInNext = nextH - footerH;
            Buffer.BlockCopy(nextBytes, footerStartInNext * stride, combined, (baseKeepH + bestDy) * stride, footerH * stride);
        }

        var result = BitmapSource.Create(w, newTotalH, 96.0, 96.0, PixelFormats.Bgra32, null, combined, stride);
        result.Freeze();
        return (result, bestDy);
    }

    public static async Task<BitmapSource> RunAsync(
        ScreenCaptureService captureService,
        RECT physicalRegion,
        IProgress<(int Frames, int TotalHeight)>? progress,
        CancellationToken ct,
        int maxFrames = 25,
        int maxHeightPx = 16000,
        int scrollDelayMs = 260)
    {
        ArgumentNullException.ThrowIfNull(captureService);

        int centerX = physicalRegion.Left + physicalRegion.Width / 2;
        int centerY = physicalRegion.Top + physicalRegion.Height / 2;
        NativeMethods.SetCursorPos(centerX, centerY);

        BitmapSource accumulated = captureService.CaptureRegion(physicalRegion);
        BitmapSource prevFrame = accumulated;
        int frames = 1;
        int identicalStreak = 0;
        progress?.Report((frames, accumulated.PixelHeight));

        while (!ct.IsCancellationRequested && frames < maxFrames && accumulated.PixelHeight < maxHeightPx)
        {
            NativeMethods.SendMouseWheel(-360);
            try
            {
                await Task.Delay(scrollDelayMs, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (ct.IsCancellationRequested)
                break;

            BitmapSource nextFrame = captureService.CaptureRegion(physicalRegion);
            var (combined, added) = StitchFrames(accumulated, nextFrame, prevFrame);
            if (added <= 0)
            {
                identicalStreak++;
                if (identicalStreak >= 2)
                    break;
            }
            else
            {
                identicalStreak = 0;
                accumulated = combined;
                prevFrame = nextFrame;
                frames++;
                progress?.Report((frames, accumulated.PixelHeight));
            }
        }

        return accumulated;
    }

    private static byte[] ToBgraBytes(BitmapSource source)
    {
        BitmapSource bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int stride = bgra.PixelWidth * 4;
        byte[] bytes = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(bytes, stride, 0);
        return bytes;
    }

    private static double ComputeRowMad(byte[] a, int rowA, byte[] b, int rowB, int stride, int xStart, int xEnd)
    {
        long sum = 0;
        int count = 0;
        int offA = rowA * stride;
        int offB = rowB * stride;
        for (int x = xStart; x < xEnd; x += 2)
        {
            int i = x * 4;
            sum += Math.Abs(a[offA + i] - b[offB + i]);
            sum += Math.Abs(a[offA + i + 1] - b[offB + i + 1]);
            sum += Math.Abs(a[offA + i + 2] - b[offB + i + 2]);
            count += 3;
        }
        return count == 0 ? 0 : (double)sum / count;
    }

    private static double ComputeRegionMad(byte[] a, int startRowA, byte[] b, int startRowB, int rows, int stride, int xStart, int xEnd)
    {
        int rowStep = Math.Max(1, rows / 40);
        double total = 0;
        int sampled = 0;
        for (int r = 0; r < rows; r += rowStep)
        {
            total += ComputeRowMad(a, startRowA + r, b, startRowB + r, stride, xStart, xEnd);
            sampled++;
        }
        return sampled == 0 ? 0 : total / sampled;
    }

    private static double ComputeOverlapMad(byte[] a, int startRowA, byte[] b, int startRowB, int overlapRows, int stride, int xStart, int xEnd, int xStep)
    {
        int rowStep = Math.Max(1, overlapRows / 24);
        long sum = 0;
        long count = 0;
        for (int r = 0; r < overlapRows; r += rowStep)
        {
            int offA = (startRowA + r) * stride;
            int offB = (startRowB + r) * stride;
            for (int x = xStart; x < xEnd; x += xStep)
            {
                int i = x * 4;
                sum += Math.Abs(a[offA + i] - b[offB + i]);
                sum += Math.Abs(a[offA + i + 1] - b[offB + i + 1]);
                sum += Math.Abs(a[offA + i + 2] - b[offB + i + 2]);
                count += 3;
            }
        }
        return count == 0 ? double.MaxValue : (double)sum / count;
    }
}
