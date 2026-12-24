using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Annotations;

public class LineAnnotation : AnnotationItem
{
    public Point Start { get; set; }
    public Point End { get; set; }

    public override Rect GetBounds()
    {
        double x = Math.Min(Start.X, End.X);
        double y = Math.Min(Start.Y, End.Y);
        double w = Math.Max(1.0, Math.Abs(End.X - Start.X));
        double h = Math.Max(1.0, Math.Abs(End.Y - Start.Y));
        return new Rect(x, y, w, h);
    }

    public override IReadOnlyList<(ResizeHandle Handle, Point Position)> GetHandles() => new (ResizeHandle, Point)[]
    {
        (ResizeHandle.StartPoint, Start),
        (ResizeHandle.EndPoint, End)
    };

    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        double hitDist = Math.Max(tolerance, StrokeThickness * 0.75 + 4.0);
        return DistanceToSegment(point, Start, End) <= hitDist;
    }

    public override void Move(Vector delta)
    {
        Start += delta;
        End += delta;
    }

    public override void Resize(ResizeHandle handle, Point currentPoint, bool keepAspectRatio = false)
    {
        if (handle == ResizeHandle.StartPoint)
        {
            Start = keepAspectRatio ? SnapTo45Degrees(End, currentPoint) : currentPoint;
        }
        else if (handle == ResizeHandle.EndPoint)
        {
            End = keepAspectRatio ? SnapTo45Degrees(Start, currentPoint) : currentPoint;
        }
    }

    public override void Render(DrawingContext dc, BitmapSource? backgroundImage)
    {
        var brush = new SolidColorBrush(Color);
        brush.Freeze();
        var pen = new Pen(brush, StrokeThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        dc.DrawLine(pen, Start, End);
    }

    public override AnnotationItem Clone() => new LineAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        Start = Start,
        End = End
    };

    public override void CopyStateFrom(AnnotationItem other)
    {
        if (other is not LineAnnotation src) return;
        Color = src.Color;
        StrokeThickness = src.StrokeThickness;
        Start = src.Start;
        End = src.End;
    }
}
