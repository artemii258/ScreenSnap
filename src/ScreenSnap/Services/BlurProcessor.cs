using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Services;

/// <summary>
/// Fast algorithmic Pixelate and 3-pass Separable Box Blur on BGRA32 pixel buffers.
/// </summary>
public static class BlurProcessor
{
    public static BitmapSource? ProcessRegion(BitmapSource source, Int32Rect region, BlurMode mode, int strength, Color? solidColor = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.PixelWidth <= 0 || source.PixelHeight <= 0 || region.Width <= 0 || region.Height <= 0)
            return null;

        int left = Math.Max(0, region.X);
        int top = Math.Max(0, region.Y);
        int right = Math.Min(source.PixelWidth, region.X + region.Width);
        int bottom = Math.Min(source.PixelHeight, region.Y + region.Height);
        int x = left;
        int y = top;
        int w = right - left;
        int h = bottom - top;
        if (w <= 0 || h <= 0)
            return null;

        int stride = w * 4;
        byte[] buffer = new byte[stride * h];

        if (mode == BlurMode.Solid)
        {
            Color fill = solidColor ?? Color.FromRgb(15, 23, 42);
            for (int i = 0; i < buffer.Length; i += 4)
            {
                buffer[i] = fill.B;
                buffer[i + 1] = fill.G;
                buffer[i + 2] = fill.R;
                buffer[i + 3] = 255;
            }
        }
        else
        {
            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            bgra.CopyPixels(new Int32Rect(x, y, w, h), buffer, stride, 0);

            if (mode == BlurMode.Pixelate)
            {
                ApplyPixelate(buffer, w, h, Math.Clamp(strength, 2, 64));
            }
            else
            {
                ApplyBoxBlur(buffer, w, h, Math.Clamp(strength, 1, 40), passes: 3);
            }
        }

        var result = BitmapSource.Create(w, h, 96.0, 96.0, PixelFormats.Bgra32, null, buffer, stride);
        result.Freeze();
        return result;
    }

    public static void ApplyPixelate(byte[] bgra, int width, int height, int blockSize)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return;

        int step = Math.Clamp(blockSize, 1, Math.Max(width, height));
        if (step <= 1) return;

        int stride = width * 4;

        for (int by = 0; by < height; by += step)
        {
            int yEnd = Math.Min(by + step, height);
            for (int bx = 0; bx < width; bx += step)
            {
                int xEnd = Math.Min(bx + step, width);
                long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
                int count = (yEnd - by) * (xEnd - bx);

                for (int y = by; y < yEnd; y++)
                {
                    int row = y * stride;
                    for (int x = bx; x < xEnd; x++)
                    {
                        int idx = row + x * 4;
                        sumB += bgra[idx];
                        sumG += bgra[idx + 1];
                        sumR += bgra[idx + 2];
                        sumA += bgra[idx + 3];
                    }
                }

                byte avgB = (byte)(sumB / count);
                byte avgG = (byte)(sumG / count);
                byte avgR = (byte)(sumR / count);
                byte avgA = (byte)(sumA / count);

                for (int y = by; y < yEnd; y++)
                {
                    int row = y * stride;
                    for (int x = bx; x < xEnd; x++)
                    {
                        int idx = row + x * 4;
                        bgra[idx] = avgB;
                        bgra[idx + 1] = avgG;
                        bgra[idx + 2] = avgR;
                        bgra[idx + 3] = avgA;
                    }
                }
            }
        }
    }

    public static void ApplyBoxBlur(byte[] bgra, int width, int height, int radius, int passes = 3)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4)
            return;

        int r = Math.Clamp(radius, 0, 64);
        if (r == 0 || (width == 1 && height == 1))
            return;

        byte[] temp = new byte[width * height * 4];
        int actualPasses = Math.Max(1, passes);

        for (int p = 0; p < actualPasses; p++)
        {
            HorizontalBoxPass(bgra, temp, width, height, r);
            VerticalBoxPass(temp, bgra, width, height, r);
        }
    }

    private static void HorizontalBoxPass(byte[] src, byte[] dst, int width, int height, int r)
    {
        int stride = width * 4;
        int diameter = r * 2 + 1;

        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            int sumB = src[row] * (r + 1);
            int sumG = src[row + 1] * (r + 1);
            int sumR = src[row + 2] * (r + 1);
            int sumA = src[row + 3] * (r + 1);

            for (int k = 1; k <= r; k++)
            {
                int sx = Math.Min(k, width - 1);
                int idx = row + sx * 4;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
                sumA += src[idx + 3];
            }

            for (int x = 0; x < width; x++)
            {
                int outIdx = row + x * 4;
                dst[outIdx] = (byte)((sumB + r) / diameter);
                dst[outIdx + 1] = (byte)((sumG + r) / diameter);
                dst[outIdx + 2] = (byte)((sumR + r) / diameter);
                dst[outIdx + 3] = (byte)((sumA + r) / diameter);

                int addX = Math.Min(x + r + 1, width - 1);
                int remX = Math.Max(x - r, 0);
                int addIdx = row + addX * 4;
                int remIdx = row + remX * 4;

                sumB += src[addIdx] - src[remIdx];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
                sumA += src[addIdx + 3] - src[remIdx + 3];
            }
        }
    }

    private static void VerticalBoxPass(byte[] src, byte[] dst, int width, int height, int r)
    {
        int stride = width * 4;
        int diameter = r * 2 + 1;

        for (int x = 0; x < width; x++)
        {
            int col = x * 4;
            int sumB = src[col] * (r + 1);
            int sumG = src[col + 1] * (r + 1);
            int sumR = src[col + 2] * (r + 1);
            int sumA = src[col + 3] * (r + 1);

            for (int k = 1; k <= r; k++)
            {
                int sy = Math.Min(k, height - 1);
                int idx = sy * stride + col;
                sumB += src[idx];
                sumG += src[idx + 1];
                sumR += src[idx + 2];
                sumA += src[idx + 3];
            }

            for (int y = 0; y < height; y++)
            {
                int outIdx = y * stride + col;
                dst[outIdx] = (byte)((sumB + r) / diameter);
                dst[outIdx + 1] = (byte)((sumG + r) / diameter);
                dst[outIdx + 2] = (byte)((sumR + r) / diameter);
                dst[outIdx + 3] = (byte)((sumA + r) / diameter);

                int addY = Math.Min(y + r + 1, height - 1);
                int remY = Math.Max(y - r, 0);
                int addIdx = addY * stride + col;
                int remIdx = remY * stride + col;

                sumB += src[addIdx] - src[remIdx];
                sumG += src[addIdx + 1] - src[remIdx + 1];
                sumR += src[addIdx + 2] - src[remIdx + 2];
                sumA += src[addIdx + 3] - src[remIdx + 3];
            }
        }
    }
}
