using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Annotations;

public sealed class EllipseAnnotation : AnnotationItem
{
    public Rect Bounds { get; set; }
    public bool IsFilled { get; set; }

    public override Rect GetBounds() => Bounds;

    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0)
            return false;

        double rx = Bounds.Width / 2.0;
        double ry = Bounds.Height / 2.0;
        double cx = Bounds.Left + rx;
        double cy = Bounds.Top + ry;
        double tol = Math.Max(tolerance, StrokeThickness * 0.5 + 4.0);

        double outerRx = rx + tol;
        double outerRy = ry + tol;
        double dx = point.X - cx;
        double dy = point.Y - cy;

        double outerVal = (dx * dx) / (outerRx * outerRx) + (dy * dy) / (outerRy * outerRy);
        if (outerVal > 1.0)
            return false;

        if (IsFilled)
            return true;

        double innerRx = Math.Max(0.1, rx - tol);
        double innerRy = Math.Max(0.1, ry - tol);
        if (rx <= tol || ry <= tol)
            return true;

        double innerVal = (dx * dx) / (innerRx * innerRx) + (dy * dy) / (innerRy * innerRy);
        return innerVal >= 1.0;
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

        double rx = Bounds.Width / 2.0;
        double ry = Bounds.Height / 2.0;
        Point center = new(Bounds.Left + rx, Bounds.Top + ry);

        var brush = new SolidColorBrush(Color);
        brush.Freeze();

        if (IsFilled)
        {
            dc.DrawEllipse(brush, null, center, rx, ry);
        }
        else
        {
            var pen = new Pen(brush, StrokeThickness);
            pen.Freeze();
            dc.DrawEllipse(null, pen, center, rx, ry);
        }
    }

    public override AnnotationItem Clone() => new EllipseAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        Bounds = Bounds,
        IsFilled = IsFilled
    };

    public override void CopyStateFrom(AnnotationItem other)
    {
        if (other is not EllipseAnnotation src) return;
        Color = src.Color;
        StrokeThickness = src.StrokeThickness;
        Bounds = src.Bounds;
        IsFilled = src.IsFilled;
    }
}
