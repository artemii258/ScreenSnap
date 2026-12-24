using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;
using ScreenSnap.Services;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class BlurProcessorTests
{
    private static void SetPixel(byte[] bgra, int width, int x, int y, byte b, byte g, byte r, byte a)
    {
        int idx = (y * width + x) * 4;
        bgra[idx] = b;
        bgra[idx + 1] = g;
        bgra[idx + 2] = r;
        bgra[idx + 3] = a;
    }

    private static (byte B, byte G, byte R, byte A) GetPixel(byte[] bgra, int width, int x, int y)
    {
        int idx = (y * width + x) * 4;
        return (bgra[idx], bgra[idx + 1], bgra[idx + 2], bgra[idx + 3]);
    }

    private static byte[] CreateGradientBuffer(int width, int height)
    {
        byte[] buffer = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                SetPixel(
                    buffer,
                    width,
                    x,
                    y,
                    (byte)(x * 20),
                    (byte)(y * 30),
                    (byte)((x + y) * 10),
                    255);
            }
        }
        return buffer;
    }

    [Fact]
    public void ApplyPixelate_4x4BlockSize2_ProducesExactHandDerivedQuadrantAverages()
    {
        const int w = 4, h = 4;
        byte[] buffer = new byte[w * h * 4];

        // Top-left 2x2: sum=(160, 200, 240, 1020) -> avg=(40, 50, 60, 255)
        SetPixel(buffer, w, 0, 0, 10, 20, 30, 255);
        SetPixel(buffer, w, 1, 0, 30, 40, 50, 255);
        SetPixel(buffer, w, 0, 1, 50, 60, 70, 255);
        SetPixel(buffer, w, 1, 1, 70, 80, 90, 255);

        // Top-right 2x2: sum=(24, 424, 824, 824) -> avg=(6, 106, 206, 206)
        SetPixel(buffer, w, 2, 0, 0, 100, 200, 200);
        SetPixel(buffer, w, 3, 0, 4, 104, 204, 204);
        SetPixel(buffer, w, 2, 1, 8, 108, 208, 208);
        SetPixel(buffer, w, 3, 1, 12, 112, 212, 212);

        // Bottom-left 2x2: sum=(804, 404, 204, 1016) -> avg=(201, 101, 51, 254)
        SetPixel(buffer, w, 0, 2, 200, 100, 50, 255);
        SetPixel(buffer, w, 1, 2, 200, 100, 50, 255);
        SetPixel(buffer, w, 0, 3, 200, 100, 50, 255);
        SetPixel(buffer, w, 1, 3, 204, 104, 54, 251);

        // Bottom-right 2x2: sum=(101, 0, 1020, 400) -> avg=(25, 0, 255, 100) (floor truncation)
        SetPixel(buffer, w, 2, 2, 10, 0, 255, 100);
        SetPixel(buffer, w, 3, 2, 20, 0, 255, 100);
        SetPixel(buffer, w, 2, 3, 30, 0, 255, 100);
        SetPixel(buffer, w, 3, 3, 41, 0, 255, 100);

        BlurProcessor.ApplyPixelate(buffer, w, h, blockSize: 2);

        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 2; x++)
                Assert.Equal(((byte)40, (byte)50, (byte)60, (byte)255), GetPixel(buffer, w, x, y));

        for (int y = 0; y < 2; y++)
            for (int x = 2; x < 4; x++)
                Assert.Equal(((byte)6, (byte)106, (byte)206, (byte)206), GetPixel(buffer, w, x, y));

        for (int y = 2; y < 4; y++)
            for (int x = 0; x < 2; x++)
                Assert.Equal(((byte)201, (byte)101, (byte)51, (byte)254), GetPixel(buffer, w, x, y));

        for (int y = 2; y < 4; y++)
            for (int x = 2; x < 4; x++)
                Assert.Equal(((byte)25, (byte)0, (byte)255, (byte)100), GetPixel(buffer, w, x, y));
    }

    [Fact]
    public void ApplyPixelate_NonDivisible5x3_AveragesPartialEdgeBlocksSafely()
    {
        const int w = 5, h = 3;
        byte[] buffer = new byte[w * h * 4];

        // Fill everything with (0,0,0,255) first, then set edge partial blocks
        for (int i = 3; i < buffer.Length; i += 4)
            buffer[i] = 255;

        // Rightmost partial block (x=4, y=0..1): 1x2 -> avg (15, 30, 45, 255)
        SetPixel(buffer, w, 4, 0, 10, 20, 30, 255);
        SetPixel(buffer, w, 4, 1, 20, 40, 60, 255);

        // Bottom partial block (x=0..1, y=2): 2x1 -> avg (100, 150, 200, 255)
        SetPixel(buffer, w, 0, 2, 80, 120, 160, 255);
        SetPixel(buffer, w, 1, 2, 120, 180, 240, 255);

        // Bottom-right corner partial block (x=4, y=2): 1x1 -> unchanged (77, 88, 99, 255)
        SetPixel(buffer, w, 4, 2, 77, 88, 99, 255);

        BlurProcessor.ApplyPixelate(buffer, w, h, blockSize: 2);

        Assert.Equal(((byte)15, (byte)30, (byte)45, (byte)255), GetPixel(buffer, w, 4, 0));
        Assert.Equal(((byte)15, (byte)30, (byte)45, (byte)255), GetPixel(buffer, w, 4, 1));
        Assert.Equal(((byte)100, (byte)150, (byte)200, (byte)255), GetPixel(buffer, w, 0, 2));
        Assert.Equal(((byte)100, (byte)150, (byte)200, (byte)255), GetPixel(buffer, w, 1, 2));
        Assert.Equal(((byte)77, (byte)88, (byte)99, (byte)255), GetPixel(buffer, w, 4, 2));
    }

    [Fact]
    public void ApplyPixelate_EdgeCases_BlockSize1LargeBlockAndInvalidBuffers()
    {
        byte[] singleStep = CreateGradientBuffer(4, 3);
        byte[] original = (byte[])singleStep.Clone();
        BlurProcessor.ApplyPixelate(singleStep, 4, 3, blockSize: 1);
        Assert.Equal(original, singleStep);

        // Block size larger than max dimension averages entire 2x2 image
        byte[] whole = new byte[2 * 2 * 4];
        SetPixel(whole, 2, 0, 0, 0, 40, 80, 200);
        SetPixel(whole, 2, 1, 0, 20, 40, 80, 200);
        SetPixel(whole, 2, 0, 1, 40, 40, 80, 200);
        SetPixel(whole, 2, 1, 1, 60, 40, 80, 200);
        BlurProcessor.ApplyPixelate(whole, 2, 2, blockSize: 50);
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 2; x++)
                Assert.Equal(((byte)30, (byte)40, (byte)80, (byte)200), GetPixel(whole, 2, x, y));

        // Empty / short / zero-dimension buffers return safely without throwing
        byte[] empty = Array.Empty<byte>();
        BlurProcessor.ApplyPixelate(empty, 0, 0, 4);
        byte[] tooShort = new byte[8];
        byte[] tooShortCopy = (byte[])tooShort.Clone();
        BlurProcessor.ApplyPixelate(tooShort, 4, 4, 2);
        Assert.Equal(tooShortCopy, tooShort);
    }

    [Fact]
    public void ApplyBoxBlur_UniformImage_StaysExactWithNoRoundingDrift()
    {
        const int w = 8, h = 6;
        byte[] buffer = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                SetPixel(buffer, w, x, y, 123, 77, 211, 255);

        byte[] expected = (byte[])buffer.Clone();

        BlurProcessor.ApplyBoxBlur(buffer, w, h, radius: 4, passes: 3);

        Assert.Equal(expected, buffer);
    }

    [Fact]
    public void ApplyBoxBlur_Checkerboard_ReducesContrastKeepsOpaqueAlphaAndAverageBrightness()
    {
        const int w = 8, h = 8;
        byte[] buffer = new byte[w * h * 4];
        double originalSum = 0;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                byte v = ((x + y) % 2 == 0) ? (byte)0 : (byte)255;
                SetPixel(buffer, w, x, y, v, v, v, 255);
                originalSum += v;
            }
        }

        double originalAvg = originalSum / (w * h);

        BlurProcessor.ApplyBoxBlur(buffer, w, h, radius: 1, passes: 3);

        byte min = 255, max = 0;
        double blurredSum = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                var p = GetPixel(buffer, w, x, y);
                Assert.Equal(255, p.A);
                min = Math.Min(min, p.R);
                max = Math.Max(max, p.R);
                blurredSum += p.R;
            }
        }

        int contrast = max - min;
        double blurredAvg = blurredSum / (w * h);
        Assert.True(contrast < 200, $"Expected strict contrast reduction on checkerboard, got {contrast} (min={min}, max={max}).");
        Assert.InRange(blurredAvg, originalAvg - 2.0, originalAvg + 2.0);
    }

    [Fact]
    public void ApplyBoxBlur_BoundarySizesAndRadiusZero_DoNotThrowOrCorrupt()
    {
        // 1x1 stays unchanged
        byte[] oneByOne = { 10, 20, 30, 255 };
        BlurProcessor.ApplyBoxBlur(oneByOne, 1, 1, radius: 5, passes: 3);
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, oneByOne);

        // 2x2 with radius > image dimensions stays safe and keeps opaque alpha
        byte[] twoByTwo = new byte[2 * 2 * 4];
        SetPixel(twoByTwo, 2, 0, 0, 0, 0, 0, 255);
        SetPixel(twoByTwo, 2, 1, 0, 255, 255, 255, 255);
        SetPixel(twoByTwo, 2, 0, 1, 255, 255, 255, 255);
        SetPixel(twoByTwo, 2, 1, 1, 0, 0, 0, 255);
        BlurProcessor.ApplyBoxBlur(twoByTwo, 2, 2, radius: 10, passes: 3);
        for (int y = 0; y < 2; y++)
            for (int x = 0; x < 2; x++)
                Assert.Equal(255, GetPixel(twoByTwo, 2, x, y).A);

        // radius = 0 is a no-op
        byte[] radiusZero = CreateGradientBuffer(4, 4);
        byte[] expected = (byte[])radiusZero.Clone();
        BlurProcessor.ApplyBoxBlur(radiusZero, 4, 4, radius: 0, passes: 3);
        Assert.Equal(expected, radiusZero);
    }

    [Theory]
    [InlineData(BlurMode.Pixelate)]
    [InlineData(BlurMode.BoxBlur)]
    public void ProcessRegion_ClampsBeyondSourceBoundsAndReturnsFrozenBitmap(BlurMode mode)
    {
        const int srcW = 10, srcH = 8;
        byte[] srcPixels = CreateGradientBuffer(srcW, srcH);
        var source = BitmapSource.Create(srcW, srcH, 96.0, 96.0, PixelFormats.Bgra32, null, srcPixels, srcW * 4);
        source.Freeze();

        // Region extends past right (8+10 > 10) and bottom (5+10 > 8) -> clamped to 2x3
        BitmapSource? result = BlurProcessor.ProcessRegion(source, new Int32Rect(8, 5, 10, 10), mode, strength: 4);

        Assert.NotNull(result);
        Assert.True(result.IsFrozen);
        Assert.Equal(2, result.PixelWidth);
        Assert.Equal(3, result.PixelHeight);
        Assert.Equal(PixelFormats.Bgra32, result.Format);

        // Empty region returns null
        Assert.Null(BlurProcessor.ProcessRegion(source, new Int32Rect(0, 0, 0, 5), mode, strength: 4));
    }

    [Theory]
    [InlineData(BlurMode.Pixelate)]
    [InlineData(BlurMode.BoxBlur)]
    public void ProcessRegion_NegativeOriginAndOutOfBounds_IntersectsTrueBounds(BlurMode mode)
    {
        const int srcW = 10, srcH = 8;
        byte[] srcPixels = CreateGradientBuffer(srcW, srcH);
        var source = BitmapSource.Create(srcW, srcH, 96.0, 96.0, PixelFormats.Bgra32, null, srcPixels, srcW * 4);
        source.Freeze();

        // (-3, -2, 6, 5) intersected with (0, 0, 10, 8) == (0, 0, 3, 3)
        BitmapSource? neg = BlurProcessor.ProcessRegion(source, new Int32Rect(-3, -2, 6, 5), mode, strength: 2);
        Assert.NotNull(neg);
        Assert.Equal(3, neg.PixelWidth);
        Assert.Equal(3, neg.PixelHeight);

        // Completely out of bounds returns null instead of 1px corner strip
        Assert.Null(BlurProcessor.ProcessRegion(source, new Int32Rect(20, 20, 5, 5), mode, strength: 2));
        Assert.Null(BlurProcessor.ProcessRegion(source, new Int32Rect(-10, -10, 5, 5), mode, strength: 2));
    }
}
