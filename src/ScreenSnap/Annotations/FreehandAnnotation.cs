using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Annotations;

public sealed class FreehandAnnotation : AnnotationItem
{
    public List<Point> Points { get; set; } = new();
    public bool IsHighlighter { get; set; }
    public double HighlighterOpacity { get; set; } = 0.40;
    public bool IsStraightLine { get; set; }

    public double EffectiveStrokeThickness => IsHighlighter
        ? Math.Max(14.0, StrokeThickness * 4.0)
        : StrokeThickness;

    public void AddPoint(Point point)
    {
        if (Points.Count == 0)
        {
            Points.Add(point);
            return;
        }

        Point last = Points[^1];
        if ((point - last).LengthSquared >= 2.25) // >= 1.5 px
        {
            Points.Add(point);
        }
    }

    public override Rect GetBounds()
    {
        if (Points.Count == 0) return Rect.Empty;

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (var p in Points)
        {
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        return new Rect(minX, minY, Math.Max(1.0, maxX - minX), Math.Max(1.0, maxY - minY));
    }

    public override IReadOnlyList<(ResizeHandle Handle, Point Position)> GetHandles()
    {
        Rect b = GetBounds();
        if (b.IsEmpty) return Array.Empty<(ResizeHandle, Point)>();

        return new (ResizeHandle, Point)[]
        {
            (ResizeHandle.TopLeft, b.TopLeft),
            (ResizeHandle.TopRight, b.TopRight),
            (ResizeHandle.BottomRight, b.BottomRight),
            (ResizeHandle.BottomLeft, b.BottomLeft)
        };
    }

    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        if (Points.Count == 0) return false;
        double hitDist = Math.Max(tolerance, EffectiveStrokeThickness * 0.5 + 4.0);

        if (Points.Count == 1)
            return (point - Points[0]).Length <= hitDist;

        for (int i = 0; i < Points.Count - 1; i++)
        {
            if (DistanceToSegment(point, Points[i], Points[i + 1]) <= hitDist)
                return true;
        }
        return false;
    }

    public override void Move(Vector delta)
    {
        for (int i = 0; i < Points.Count; i++)
        {
            Points[i] += delta;
        }
    }

    public override void Resize(ResizeHandle handle, Point currentPoint, bool keepAspectRatio = false)
    {
        Rect oldBounds = GetBounds();
        if (oldBounds.IsEmpty || oldBounds.Width < 1 || oldBounds.Height < 1) return;

        Rect newBounds = ApplyRectResize(oldBounds, handle, currentPoint, keepAspectRatio);
        double sx = newBounds.Width / oldBounds.Width;
        double sy = newBounds.Height / oldBounds.Height;

        for (int i = 0; i < Points.Count; i++)
        {
            double nx = newBounds.Left + (Points[i].X - oldBounds.Left) * sx;
            double ny = newBounds.Top + (Points[i].Y - oldBounds.Top) * sy;
            Points[i] = new Point(nx, ny);
        }
    }

    public override void Render(DrawingContext dc, BitmapSource? backgroundImage)
    {
        if (Points.Count == 0) return;

        byte alpha = IsHighlighter
            ? (byte)Math.Round(Math.Clamp(HighlighterOpacity, 0.15, 0.85) * 255.0)
            : (byte)255;

        Color drawColor = IsHighlighter
            ? Color.FromArgb(alpha, Color.R, Color.G, Color.B)
            : Color;

        var brush = new SolidColorBrush(drawColor);
        brush.Freeze();

        double thickness = EffectiveStrokeThickness;

        if (Points.Count == 1)
        {
            dc.DrawEllipse(brush, null, Points[0], thickness / 2.0, thickness / 2.0);
            return;
        }

        PenLineCap cap = IsHighlighter && IsStraightLine ? PenLineCap.Flat : PenLineCap.Round;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(Points[0], isFilled: false, isClosed: false);
            if (IsHighlighter && IsStraightLine)
            {
                ctx.LineTo(Points[^1], isStroked: true, isSmoothJoin: false);
            }
            else if (Points.Count == 2)
            {
                ctx.LineTo(Points[1], isStroked: true, isSmoothJoin: true);
            }
            else
            {
                for (int i = 1; i < Points.Count - 1; i++)
                {
                    Point mid = new(
                        (Points[i].X + Points[i + 1].X) / 2.0,
                        (Points[i].Y + Points[i + 1].Y) / 2.0);
                    ctx.QuadraticBezierTo(Points[i], mid, isStroked: true, isSmoothJoin: true);
                }
                ctx.LineTo(Points[^1], isStroked: true, isSmoothJoin: true);
            }
        }
        geometry.Freeze();

        var pen = new Pen(brush, thickness)
        {
            StartLineCap = cap,
            EndLineCap = cap,
            LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    public override AnnotationItem Clone() => new FreehandAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        IsHighlighter = IsHighlighter,
        HighlighterOpacity = HighlighterOpacity,
        IsStraightLine = IsStraightLine,
        Points = Points.ToList()
    };

    public override void CopyStateFrom(AnnotationItem other)
    {
        if (other is not FreehandAnnotation src) return;
        Color = src.Color;
        StrokeThickness = src.StrokeThickness;
        IsHighlighter = src.IsHighlighter;
        HighlighterOpacity = src.HighlighterOpacity;
        IsStraightLine = src.IsStraightLine;
        Points = src.Points.ToList();
    }
}
