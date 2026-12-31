using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Native;

namespace ScreenSnap.Services;

public sealed record CapturedScreen(BitmapSource Image, RECT VirtualBounds);

public sealed class ScreenCaptureService
{
    public CapturedScreen CaptureVirtualScreen()
    {
        RECT bounds = NativeMethods.GetVirtualScreenRect();
        BitmapSource image = CaptureRegion(bounds);
        return new CapturedScreen(image, bounds);
    }

    public CapturedScreen CaptureCurrentMonitor()
    {
        NativeMethods.GetCursorPos(out POINT cursor);
        IntPtr hMonitor = NativeMethods.MonitorFromPoint(cursor, NativeConstants.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };

        RECT bounds = NativeMethods.GetMonitorInfo(hMonitor, ref info) && !info.rcMonitor.IsEmpty
            ? info.rcMonitor
            : NativeMethods.GetVirtualScreenRect();

        BitmapSource image = CaptureRegion(bounds);
        return new CapturedScreen(image, bounds);
    }

    public BitmapSource? CaptureActiveWindow()
    {
        if (!WindowEnumerator.TryGetActiveWindowBounds(out RECT bounds))
            return null;

        return CaptureRegion(bounds);
    }

    public BitmapSource CaptureRegion(RECT physicalRect)
    {
        if (physicalRect.Width <= 0 || physicalRect.Height <= 0)
            throw new ArgumentException("Capture region must have positive width and height.", nameof(physicalRect));

        int width = physicalRect.Width;
        int height = physicalRect.Height;

        IntPtr screenDc = IntPtr.Zero;
        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            screenDc = NativeMethods.GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
                throw new InvalidOperationException("Failed to acquire screen DC.");

            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                throw new InvalidOperationException("Failed to create compatible DC.");

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeConstants.BI_RGB
                }
            };

            hBitmap = NativeMethods.CreateDIBSection(
                memDc,
                ref bmi,
                NativeConstants.DIB_RGB_COLORS,
                out IntPtr bitsPtr,
                IntPtr.Zero,
                0);

            if (hBitmap == IntPtr.Zero || bitsPtr == IntPtr.Zero)
                throw new InvalidOperationException("Failed to create DIB section for screen capture.");

            oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);

            bool ok = NativeMethods.BitBlt(
                memDc,
                0,
                0,
                width,
                height,
                screenDc,
                physicalRect.Left,
                physicalRect.Top,
                NativeConstants.SRCCOPY | NativeConstants.CAPTUREBLT);

            if (!ok)
            {
                // Fallback without CAPTUREBLT if needed
                bool fallbackOk = NativeMethods.BitBlt(
                    memDc,
                    0,
                    0,
                    width,
                    height,
                    screenDc,
                    physicalRect.Left,
                    physicalRect.Top,
                    NativeConstants.SRCCOPY);
                if (!fallbackOk)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "BitBlt screen capture failed.");
                }
            }

            int stride = width * 4;
            int totalBytes = checked(stride * height);

            // Force opaque alpha directly in the DIB buffer (avoids allocating a multi-MB LOH byte[])
            unsafe
            {
                byte* ptr = (byte*)bitsPtr;
                for (int i = 3; i < totalBytes; i += 4)
                {
                    ptr[i] = 255;
                }
            }

            var bitmap = BitmapSource.Create(
                width,
                height,
                96.0,
                96.0,
                PixelFormats.Bgra32,
                null,
                bitsPtr,
                totalBytes,
                stride);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero)
                NativeMethods.SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero)
                NativeMethods.DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero)
                NativeMethods.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero)
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public static BitmapSource CropBitmap(BitmapSource source, Int32Rect pixelRect)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.PixelWidth <= 0 || source.PixelHeight <= 0)
            throw new ArgumentException("Source bitmap must have positive dimensions.", nameof(source));

        int left = Math.Max(0, pixelRect.X);
        int top = Math.Max(0, pixelRect.Y);
        int right = Math.Min(source.PixelWidth, pixelRect.X + pixelRect.Width);
        int bottom = Math.Min(source.PixelHeight, pixelRect.Y + pixelRect.Height);
        int x = left;
        int y = top;
        int w = right - left;
        int h = bottom - top;
        if (w <= 0 || h <= 0)
            throw new ArgumentException("Crop rectangle does not intersect the source image.", nameof(pixelRect));

        BitmapSource normalized = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int stride = w * 4;
        byte[] buffer = new byte[stride * h];
        normalized.CopyPixels(new Int32Rect(x, y, w, h), buffer, stride, 0);

        // Standalone copy releases reference to full-screen source bitmap
        var cropped = BitmapSource.Create(w, h, 96.0, 96.0, PixelFormats.Bgra32, null, buffer, stride);
        cropped.Freeze();
        return cropped;
    }

    public static Color GetPixelColor(BitmapSource source, int pixelX, int pixelY)
    {
        if (source.PixelWidth <= 0 || source.PixelHeight <= 0)
            return Colors.Black;

        int x = Math.Clamp(pixelX, 0, source.PixelWidth - 1);
        int y = Math.Clamp(pixelY, 0, source.PixelHeight - 1);

        BitmapSource normalized = source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Bgr32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        byte[] pixel = new byte[4];
        normalized.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }
}
