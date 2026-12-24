using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Annotations;

public abstract class AnnotationItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Color Color { get; set; } = Color.FromRgb(239, 68, 68);
    public double StrokeThickness { get; set; } = 3.0;

    public abstract Rect GetBounds();
    public abstract bool HitTest(Point point, double tolerance = 8.0);
    public abstract void Move(Vector delta);
    public abstract void Resize(ResizeHandle handle, Point currentPoint, bool keepAspectRatio = false);
    public abstract void Render(DrawingContext dc, BitmapSource? backgroundImage);
    public abstract AnnotationItem Clone();
    public abstract void CopyStateFrom(AnnotationItem other);

    public virtual IReadOnlyList<(ResizeHandle Handle, Point Position)> GetHandles()
    {
        Rect b = GetBounds();
        if (b.IsEmpty) return Array.Empty<(ResizeHandle, Point)>();

        double cx = b.Left + b.Width / 2.0;
        double cy = b.Top + b.Height / 2.0;

        return new (ResizeHandle, Point)[]
        {
            (ResizeHandle.TopLeft, b.TopLeft),
            (ResizeHandle.Top, new Point(cx, b.Top)),
            (ResizeHandle.TopRight, b.TopRight),
            (ResizeHandle.Right, new Point(b.Right, cy)),
            (ResizeHandle.BottomRight, b.BottomRight),
            (ResizeHandle.Bottom, new Point(cx, b.Bottom)),
            (ResizeHandle.BottomLeft, b.BottomLeft),
            (ResizeHandle.Left, new Point(b.Left, cy))
        };
    }

    public virtual ResizeHandle HitTestHandle(Point point, double handleRadius = 7.0)
    {
        var handles = GetHandles();
        double r2 = handleRadius * handleRadius;
        foreach (var (handle, pos) in handles)
        {
            double dx = point.X - pos.X;
            double dy = point.Y - pos.Y;
            if (dx * dx + dy * dy <= r2)
                return handle;
        }
        return ResizeHandle.None;
    }

    public virtual void InvalidateCache()
    {
    }

    protected static double DistanceToSegment(Point p, Point a, Point b)
    {
        Vector ab = b - a;
        double lenSq = ab.LengthSquared;
        if (lenSq < 1e-6)
            return (p - a).Length;

        double t = Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / lenSq, 0.0, 1.0);
        Point proj = new(a.X + t * ab.X, a.Y + t * ab.Y);
        return (p - proj).Length;
    }

    public static Point SnapTo45Degrees(Point origin, Point target)
    {
        double dx = target.X - origin.X;
        double dy = target.Y - origin.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist < 1e-3) return target;

        double angle = Math.Atan2(dy, dx);
        double snappedAngle = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
        return new Point(
            origin.X + Math.Cos(snappedAngle) * dist,
            origin.Y + Math.Sin(snappedAngle) * dist);
    }

    public static Rect ApplyRectResize(Rect original, ResizeHandle handle, Point currentPoint, bool keepAspectRatio)
    {
        double left = original.Left;
        double top = original.Top;
        double right = original.Right;
        double bottom = original.Bottom;

        switch (handle)
        {
            case ResizeHandle.TopLeft:
                left = currentPoint.X;
                top = currentPoint.Y;
                break;
            case ResizeHandle.Top:
                top = currentPoint.Y;
                break;
            case ResizeHandle.TopRight:
                right = currentPoint.X;
                top = currentPoint.Y;
                break;
            case ResizeHandle.Right:
                right = currentPoint.X;
                break;
            case ResizeHandle.BottomRight:
                right = currentPoint.X;
                bottom = currentPoint.Y;
                break;
            case ResizeHandle.Bottom:
                bottom = currentPoint.Y;
                break;
            case ResizeHandle.BottomLeft:
                left = currentPoint.X;
                bottom = currentPoint.Y;
                break;
            case ResizeHandle.Left:
                left = currentPoint.X;
                break;
            default:
                return original;
        }

        if (keepAspectRatio && handle is ResizeHandle.TopLeft or ResizeHandle.TopRight or ResizeHandle.BottomLeft or ResizeHandle.BottomRight)
        {
            double w = Math.Abs(right - left);
            double h = Math.Abs(bottom - top);
            double side = Math.Max(w, h);

            if (handle is ResizeHandle.TopLeft or ResizeHandle.BottomLeft)
                left = right - Math.Sign(right - left == 0 ? 1 : right - left) * side;
            else
                right = left + Math.Sign(right - left == 0 ? 1 : right - left) * side;

            if (handle is ResizeHandle.TopLeft or ResizeHandle.TopRight)
                top = bottom - Math.Sign(bottom - top == 0 ? 1 : bottom - top) * side;
            else
                bottom = top + Math.Sign(bottom - top == 0 ? 1 : bottom - top) * side;
        }

        double x = Math.Min(left, right);
        double y = Math.Min(top, bottom);
        double width = Math.Max(4.0, Math.Abs(right - left));
        double height = Math.Max(4.0, Math.Abs(bottom - top));
        return new Rect(x, y, width, height);
    }

    protected static Color GetContrastingTextColor(Color background)
    {
        double luminance = 0.299 * background.R + 0.587 * background.G + 0.114 * background.B;
        return luminance > 175 ? Color.FromRgb(18, 20, 26) : Colors.White;
    }
}
