using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Annotations;

public sealed class RectangleAnnotation : AnnotationItem
{
    public Rect Bounds { get; set; }
    public bool IsFilled { get; set; }

    public override Rect GetBounds() => Bounds;

    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return false;

        double tol = Math.Max(tolerance, StrokeThickness * 0.5 + 4.0);
        if (IsFilled)
        {
            Rect expanded = Bounds;
            expanded.Inflate(tol, tol);
            return expanded.Contains(point);
        }

        Point tl = Bounds.TopLeft;
        Point tr = Bounds.TopRight;
        Point br = Bounds.BottomRight;
        Point bl = Bounds.BottomLeft;

        return DistanceToSegment(point, tl, tr) <= tol
            || DistanceToSegment(point, tr, br) <= tol
            || DistanceToSegment(point, br, bl) <= tol
            || DistanceToSegment(point, bl, tl) <= tol;
    }

    public override void Move(Vector delta)
    {
        Bounds = new Rect(Bounds.X + delta.X, Bounds.Y + delta.Y, Bounds.Width, Bounds.Height);
    }

    public override void Resize(ResizeHandle handle, Point currentPoint, bool keepAspectRatio = false)
    {
        Bounds = ApplyRectResize(Bounds, handle, currentPoint, keepAspectRatio);
    }

    public override void Render(DrawingContext dc, BitmapSource? backgroundImage)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1) return;

        var brush = new SolidColorBrush(Color);
        brush.Freeze();

        if (IsFilled)
        {
            dc.DrawRectangle(brush, null, Bounds);
        }
        else
        {
            var pen = new Pen(brush, StrokeThickness)
            {
                LineJoin = PenLineJoin.Miter
            };
            pen.Freeze();
            dc.DrawRectangle(null, pen, Bounds);
        }
    }

    public override AnnotationItem Clone() => new RectangleAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        Bounds = Bounds,
        IsFilled = IsFilled
    };

    public override void CopyStateFrom(AnnotationItem other)
    {
        if (other is not RectangleAnnotation src) return;
        Color = src.Color;
        StrokeThickness = src.StrokeThickness;
        Bounds = src.Bounds;
        IsFilled = src.IsFilled;
    }
}
