using System;
using System.Collections.Generic;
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

        byte[] prevBytes;
        int prevRowOffset;
        if (previousFrame is not null && previousFrame.PixelWidth == w && previousFrame.PixelHeight == nextH)
        {
            prevBytes = ToBgraBytes(previousFrame);
            prevRowOffset = 0;
        }
        else
        {
            if (accH < nextH)
                return (accumulated, 0);
            prevBytes = accBytes;
            prevRowOffset = accH - nextH;
        }

        if (!TryComputeStitch(prevBytes, prevRowOffset, nextBytes, w, nextH, out int headerH, out int footerH, out int bestDy))
            return (accumulated, 0);

        // Compose: accumulated without footer + newly revealed dy rows + nextFrame's footer
        int contentH = nextH - headerH - footerH;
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

    private static bool TryComputeStitch(
        byte[] prevBytes,
        int prevRowOffset,
        byte[] nextBytes,
        int w,
        int frameH,
        out int headerH,
        out int footerH,
        out int bestDy)
    {
        headerH = 0;
        footerH = 0;
        bestDy = 0;

        int stride = w * 4;
        int margin = Math.Min(18, Math.Max(0, w / 10));
        int sampleStart = margin;
        int sampleEnd = Math.Max(sampleStart + 1, w - margin);

        // Identical frame check
        double fullMad = ComputeRegionMad(prevBytes, prevRowOffset, nextBytes, 0, frameH, stride, sampleStart, sampleEnd);
        if (fullMad < 1.5)
            return false;

        // Detect fixed sticky top header (up to 35% of frame height)
        int maxHeader = frameH * 35 / 100;
        while (headerH < maxHeader && ComputeRowMad(prevBytes, prevRowOffset + headerH, nextBytes, headerH, stride, sampleStart, sampleEnd) < 2.0)
        {
            headerH++;
        }

        // Detect fixed bottom footer (up to 25% of frame height)
        int maxFooter = Math.Min(frameH * 25 / 100, frameH - headerH - 16);
        while (footerH < maxFooter && ComputeRowMad(prevBytes, prevRowOffset + frameH - 1 - footerH, nextBytes, frameH - 1 - footerH, stride, sampleStart, sampleEnd) < 2.0)
        {
            footerH++;
        }

        int contentH = frameH - headerH - footerH;
        if (contentH < 24)
            return false;

        int minOverlap = Math.Clamp(contentH / 4, 24, 140);
        int maxShift = contentH - minOverlap;
        if (maxShift < 4)
            return false;

        // Search vertical shift dy where prev[headerH + dy .. headerH + contentH] matches next[headerH .. headerH + contentH - dy]
        double bestMad = double.MaxValue;
        int step = Math.Max(1, (sampleEnd - sampleStart) / 96);

        for (int dy = 4; dy <= maxShift; dy++)
        {
            int overlap = contentH - dy;
            double mad = ComputeOverlapMad(prevBytes, prevRowOffset + headerH + dy, nextBytes, headerH, overlap, stride, sampleStart, sampleEnd, step);
            if (mad < bestMad)
            {
                bestMad = mad;
                bestDy = dy;
                if (bestMad < 1.2)
                    break;
            }
        }

        return bestDy > 0 && bestMad < 12.0;
    }

    public static async Task<BitmapSource> RunAsync(
        ScreenCaptureService captureService,
        RECT physicalRegion,
        IProgress<(int Frames, int TotalHeight)>? progress,
        CancellationToken ct,
        int maxFrames = 25,
        int maxHeightPx = 15800,
        int scrollDelayMs = 260,
        Func<POINT, bool>? isCursorOverControl = null)
    {
        ArgumentNullException.ThrowIfNull(captureService);

        int centerX = physicalRegion.Left + physicalRegion.Width / 2;
        int centerY = physicalRegion.Top + physicalRegion.Height / 2;
        NativeMethods.SetCursorPos(centerX, centerY);

        BitmapSource firstFrame = captureService.CaptureRegion(physicalRegion);
        int w = firstFrame.PixelWidth;
        int frameH = firstFrame.PixelHeight;
        int stride = w * 4;
        byte[] prevBytes = ToBgraBytes(firstFrame);

        var bodyStrips = new List<(byte[] Data, int Rows)> { (prevBytes, frameH) };
        int totalBodyRows = frameH;
        byte[]? tailFooter = null;
        int tailFooterRows = 0;

        int frames = 1;
        int identicalStreak = 0;
        progress?.Report((frames, totalBodyRows + tailFooterRows));

        while (!ct.IsCancellationRequested && frames < maxFrames && (totalBodyRows + tailFooterRows) < maxHeightPx)
        {
            if (NativeMethods.GetCursorPos(out POINT cur)
                && (Math.Abs(cur.X - centerX) > 24 || Math.Abs(cur.Y - centerY) > 24)
                && !physicalRegion.Contains(cur.X, cur.Y))
            {
                if (isCursorOverControl?.Invoke(cur) == true)
                {
                    try
                    {
                        await Task.Delay(120, ct);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    continue;
                }
                break;
            }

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
            if (nextFrame.PixelWidth != w || nextFrame.PixelHeight != frameH)
                break;

            (bool Ok, byte[] NextBytes, int HeaderH, int FooterH, int Added) stitchResult;
            try
            {
                stitchResult = await Task.Run(() =>
                {
                    byte[] nextBytes = ToBgraBytes(nextFrame);
                    bool ok = TryComputeStitch(prevBytes, 0, nextBytes, w, frameH, out int headerH, out int footerH, out int bestDy);
                    return (Ok: ok, NextBytes: nextBytes, HeaderH: headerH, FooterH: footerH, Added: bestDy);
                }, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!stitchResult.Ok || stitchResult.Added <= 0)
            {
                identicalStreak++;
                if (identicalStreak >= 2)
                    break;
            }
            else
            {
                int bestDy = stitchResult.Added;
                if (totalBodyRows + tailFooterRows + bestDy > maxHeightPx)
                    break;

                int footerH = stitchResult.FooterH;
                int headerH = stitchResult.HeaderH;
                byte[] nextBytes = stitchResult.NextBytes;

                // Keep bodyStrips ending at (currentTotal - footerH)
                if (footerH > tailFooterRows)
                {
                    int drop = footerH - tailFooterRows;
                    while (drop > 0 && bodyStrips.Count > 0)
                    {
                        var last = bodyStrips[^1];
                        if (last.Rows <= drop)
                        {
                            bodyStrips.RemoveAt(bodyStrips.Count - 1);
                            totalBodyRows -= last.Rows;
                            drop -= last.Rows;
                        }
                        else
                        {
                            int keepRows = last.Rows - drop;
                            bodyStrips[^1] = (last.Data, keepRows);
                            totalBodyRows -= drop;
                            drop = 0;
                        }
                    }
                }
                else if (footerH < tailFooterRows && tailFooter is not null)
                {
                    int restoreRows = tailFooterRows - footerH;
                    byte[] restored = new byte[restoreRows * stride];
                    Buffer.BlockCopy(tailFooter, 0, restored, 0, restored.Length);
                    bodyStrips.Add((restored, restoreRows));
                    totalBodyRows += restoreRows;
                }

                // Append newly revealed content strip
                int contentH = frameH - headerH - footerH;
                int newRowsStartInNext = headerH + contentH - bestDy;
                byte[] addedStrip = new byte[bestDy * stride];
                Buffer.BlockCopy(nextBytes, newRowsStartInNext * stride, addedStrip, 0, addedStrip.Length);
                bodyStrips.Add((addedStrip, bestDy));
                totalBodyRows += bestDy;

                // Update tail footer buffer
                if (footerH > 0)
                {
                    int footerStartInNext = frameH - footerH;
                    tailFooter = new byte[footerH * stride];
                    Buffer.BlockCopy(nextBytes, footerStartInNext * stride, tailFooter, 0, tailFooter.Length);
                    tailFooterRows = footerH;
                }
                else
                {
                    tailFooter = null;
                    tailFooterRows = 0;
                }

                identicalStreak = 0;
                prevBytes = nextBytes;
                frames++;
                progress?.Report((frames, totalBodyRows + tailFooterRows));
            }
        }

        if (frames == 1)
            return firstFrame;

        return await Task.Run(() =>
        {
            int finalHeight = totalBodyRows + tailFooterRows;
            byte[] combined = new byte[stride * finalHeight];
            int dstOffset = 0;
            foreach (var (data, rows) in bodyStrips)
            {
                int bytesToCopy = rows * stride;
                Buffer.BlockCopy(data, 0, combined, dstOffset, bytesToCopy);
                dstOffset += bytesToCopy;
            }
            if (tailFooter is not null && tailFooterRows > 0)
            {
                Buffer.BlockCopy(tailFooter, 0, combined, dstOffset, tailFooterRows * stride);
            }

            var result = BitmapSource.Create(w, finalHeight, 96.0, 96.0, PixelFormats.Bgra32, null, combined, stride);
            result.Freeze();
            return result;
        });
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
