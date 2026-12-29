using System;
using System.Windows;
using ScreenSnap.Native;

namespace ScreenSnap.Services;

/// <summary>
/// Pure coordinate conversion helpers between WPF DIPs (canvas space),
/// captured image physical pixels (0..PixelWidth, 0..PixelHeight),
/// and virtual screen physical coordinates (VirtualLeft..VirtualRight).
/// </summary>
public static class CoordinateMapper
{
    public static Point CanvasToPixel(Point canvasPoint, double canvasWidth, double canvasHeight, int pixelWidth, int pixelHeight)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0 || pixelWidth <= 0 || pixelHeight <= 0)
            return new Point(0, 0);

        double x = canvasPoint.X * pixelWidth / canvasWidth;
        double y = canvasPoint.Y * pixelHeight / canvasHeight;
        return new Point(
            Math.Clamp(x, 0, pixelWidth),
            Math.Clamp(y, 0, pixelHeight));
    }

    public static Point PixelToCanvas(Point pixelPoint, double canvasWidth, double canvasHeight, int pixelWidth, int pixelHeight)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0 || pixelWidth <= 0 || pixelHeight <= 0)
            return new Point(0, 0);

        double x = pixelPoint.X * canvasWidth / pixelWidth;
        double y = pixelPoint.Y * canvasHeight / pixelHeight;
        return new Point(x, y);
    }

    public static Int32Rect CanvasRectToPixelRect(Rect canvasRect, double canvasWidth, double canvasHeight, int pixelWidth, int pixelHeight)
    {
        if (canvasRect.IsEmpty || canvasRect.Width <= 0 || canvasRect.Height <= 0 ||
            canvasWidth <= 0 || canvasHeight <= 0 || pixelWidth <= 0 || pixelHeight <= 0)
        {
            return Int32Rect.Empty;
        }

        double scaleX = pixelWidth / canvasWidth;
        double scaleY = pixelHeight / canvasHeight;

        int rawLeft = (int)Math.Round(canvasRect.Left * scaleX);
        int rawTop = (int)Math.Round(canvasRect.Top * scaleY);
        int rawRight = (int)Math.Round(canvasRect.Right * scaleX);
        int rawBottom = (int)Math.Round(canvasRect.Bottom * scaleY);

        int left = Math.Max(0, rawLeft);
        int top = Math.Max(0, rawTop);
        int right = Math.Min(pixelWidth, rawRight);
        int bottom = Math.Min(pixelHeight, rawBottom);

        int width = right - left;
        int height = bottom - top;
        return width > 0 && height > 0 ? new Int32Rect(left, top, width, height) : Int32Rect.Empty;
    }

    public static Rect VirtualRectToCanvasRect(RECT virtualWindowRect, RECT virtualScreenBounds, double canvasWidth, double canvasHeight)
    {
        var clipped = virtualWindowRect.Intersect(virtualScreenBounds);
        if (clipped.IsEmpty || virtualScreenBounds.Width <= 0 || virtualScreenBounds.Height <= 0 ||
            canvasWidth <= 0 || canvasHeight <= 0)
        {
            return Rect.Empty;
        }

        double relLeft = clipped.Left - virtualScreenBounds.Left;
        double relTop = clipped.Top - virtualScreenBounds.Top;

        double scaleX = canvasWidth / virtualScreenBounds.Width;
        double scaleY = canvasHeight / virtualScreenBounds.Height;

        return new Rect(
            relLeft * scaleX,
            relTop * scaleY,
            clipped.Width * scaleX,
            clipped.Height * scaleY);
    }

    public static POINT CanvasPointToVirtualScreenPoint(Point canvasPoint, double canvasWidth, double canvasHeight, RECT virtualScreenBounds)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0 || virtualScreenBounds.Width <= 0 || virtualScreenBounds.Height <= 0)
            return new POINT(virtualScreenBounds.Left, virtualScreenBounds.Top);

        int x = virtualScreenBounds.Left + (int)Math.Round(canvasPoint.X * virtualScreenBounds.Width / canvasWidth);
        int y = virtualScreenBounds.Top + (int)Math.Round(canvasPoint.Y * virtualScreenBounds.Height / canvasHeight);
        return new POINT(
            Math.Clamp(x, virtualScreenBounds.Left, virtualScreenBounds.Right - 1),
            Math.Clamp(y, virtualScreenBounds.Top, virtualScreenBounds.Bottom - 1));
    }

    public static Rect NormalizeRect(Point p1, Point p2)
    {
        double x = Math.Min(p1.X, p2.X);
        double y = Math.Min(p1.Y, p2.Y);
        double w = Math.Abs(p2.X - p1.X);
        double h = Math.Abs(p2.Y - p1.Y);
        return new Rect(x, y, w, h);
    }

    public static Rect ClampRect(Rect rect, double maxWidth, double maxHeight)
    {
        if (maxWidth <= 0 || maxHeight <= 0) return Rect.Empty;
        double left = Math.Clamp(rect.Left, 0, maxWidth);
        double top = Math.Clamp(rect.Top, 0, maxHeight);
        double right = Math.Clamp(rect.Right, 0, maxWidth);
        double bottom = Math.Clamp(rect.Bottom, 0, maxHeight);
        return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    public static RECT ClampRegionToBounds(RECT region, RECT bounds)
    {
        RECT clipped = region.Intersect(bounds);
        return clipped.Width >= 1 && clipped.Height >= 1 ? clipped : default;
    }
}
