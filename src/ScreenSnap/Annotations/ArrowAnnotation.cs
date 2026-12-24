using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScreenSnap.Annotations;

public sealed class ArrowAnnotation : LineAnnotation
{
    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        double hitDist = Math.Max(tolerance, StrokeThickness * 1.2 + 6.0);
        return DistanceToSegment(point, Start, End) <= hitDist;
    }

    public override void Render(DrawingContext dc, BitmapSource? backgroundImage)
    {
        Vector dir = End - Start;
        double length = dir.Length;
        if (length < 1.0)
            return;

        dir /= length;
        Vector perp = new(-dir.Y, dir.X);

        double maxHead = Math.Min(46.0, length * 0.65);
        double headLength = Math.Min(Math.Max(14.0, 11.0 + StrokeThickness * 2.8), maxHead);
        double headHalfWidth = headLength * 0.42;

        // Shorten shaft slightly behind tip so round cap never protrudes past arrow point
        Point shaftEnd = End - dir * (headLength * 0.65);

        var brush = new SolidColorBrush(Color);
        brush.Freeze();

        if (length > headLength * 0.65)
        {
            var pen = new Pen(brush, StrokeThickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Flat
            };
            pen.Freeze();
            dc.DrawLine(pen, Start, shaftEnd);
        }

        Point baseCenter = End - dir * headLength;
        Point wingLeft = baseCenter + perp * headHalfWidth;
        Point wingRight = baseCenter - perp * headHalfWidth;
        Point notch = End - dir * (headLength * 0.78);

        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(End, isFilled: true, isClosed: true);
            ctx.LineTo(wingLeft, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(notch, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(wingRight, isStroked: false, isSmoothJoin: false);
        }
        geometry.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    public override AnnotationItem Clone() => new ArrowAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        Start = Start,
        End = End
    };
}
