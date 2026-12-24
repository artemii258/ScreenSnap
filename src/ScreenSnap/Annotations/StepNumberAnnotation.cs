using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Annotations;

public sealed class StepNumberAnnotation : AnnotationItem
{
    public Point Center { get; set; }
    public int Number { get; set; } = 1;
    public double Radius { get; set; } = 16.0;

    public override Rect GetBounds() => new(Center.X - Radius, Center.Y - Radius, Radius * 2, Radius * 2);

    public override IReadOnlyList<(ResizeHandle Handle, Point Position)> GetHandles()
    {
        return Array.Empty<(ResizeHandle, Point)>();
    }

    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        double hitRadius = Radius + tolerance * 0.6;
        return (point - Center).Length <= hitRadius;
    }

    public override void Move(Vector delta)
    {
        Center += delta;
    }

    public override void Resize(ResizeHandle handle, Point currentPoint, bool keepAspectRatio = false)
    {
        // Controlled via Radius / size preset
    }

    public override void Render(DrawingContext dc, BitmapSource? backgroundImage)
    {
        // Subtle shadow
        var shadowBrush = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0));
        shadowBrush.Freeze();
        dc.DrawEllipse(shadowBrush, null, new Point(Center.X + 1, Center.Y + 2), Radius + 1, Radius + 1);

        // Filled badge with crisp white outer ring
        var fillBrush = new SolidColorBrush(Color);
        fillBrush.Freeze();
        var ringPen = new Pen(Brushes.White, 2.0);
        ringPen.Freeze();
        dc.DrawEllipse(fillBrush, ringPen, Center, Radius, Radius);

        // Centered bold number
        string text = Number.ToString(CultureInfo.InvariantCulture);
        double fontSize = text.Length > 1 ? Radius * 0.95 : Radius * 1.15;
        var fgBrush = new SolidColorBrush(GetContrastingTextColor(Color));
        fgBrush.Freeze();

        var ft = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            fontSize,
            fgBrush,
            1.0);

        Point textOrigin = new(Center.X - ft.Width / 2.0, Center.Y - ft.Height / 2.0 - 0.5);
        dc.DrawText(ft, textOrigin);
    }

    public override AnnotationItem Clone() => new StepNumberAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        Center = Center,
        Number = Number,
        Radius = Radius
    };

    public override void CopyStateFrom(AnnotationItem other)
    {
        if (other is not StepNumberAnnotation src) return;
        Color = src.Color;
        StrokeThickness = src.StrokeThickness;
        Center = src.Center;
        Number = src.Number;
        Radius = src.Radius;
    }
}
