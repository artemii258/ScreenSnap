using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Annotations;

public sealed class TextAnnotation : AnnotationItem
{
    private const double PadX = 10.0;
    private const double PadY = 5.0;

    public Point Position { get; set; }
    public string Text { get; set; } = string.Empty;
    public double FontSize { get; set; } = 20.0;
    public bool HasBackground { get; set; } = true;
    public string FontFamilyName { get; set; } = "Segoe UI";

    private FormattedText BuildFormattedText(Brush foreground)
    {
        string display = string.IsNullOrEmpty(Text) ? " " : Text;
        return new FormattedText(
            display,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(FontFamilyName), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            Math.Clamp(FontSize, 10.0, 120.0),
            foreground,
            1.0);
    }

    public override Rect GetBounds()
    {
        var ft = BuildFormattedText(Brushes.White);
        double w = Math.Max(20.0, ft.WidthIncludingTrailingWhitespace);
        double h = Math.Max(FontSize, ft.Height);

        return HasBackground
            ? new Rect(Position.X, Position.Y, w + PadX * 2, h + PadY * 2)
            : new Rect(Position.X, Position.Y, w + 4, h + 4);
    }

    public override IReadOnlyList<(ResizeHandle Handle, Point Position)> GetHandles()
    {
        // Text is repositioned by dragging and resized via FontSize toolbar controls
        return Array.Empty<(ResizeHandle, Point)>();
    }

    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        Rect b = GetBounds();
        b.Inflate(tolerance, tolerance);
        return b.Contains(point);
    }

    public override void Move(Vector delta)
    {
        Position += delta;
    }

    public override void Resize(ResizeHandle handle, Point currentPoint, bool keepAspectRatio = false)
    {
        // Resized via FontSize
    }

    public override void Render(DrawingContext dc, BitmapSource? backgroundImage)
    {
        if (string.IsNullOrWhiteSpace(Text)) return;

        if (HasBackground)
        {
            var bgBrush = new SolidColorBrush(Color);
            bgBrush.Freeze();

            Color fgColor = GetContrastingTextColor(Color);
            var fgBrush = new SolidColorBrush(fgColor);
            fgBrush.Freeze();

            var ft = BuildFormattedText(fgBrush);
            Rect rect = new(Position.X, Position.Y, ft.WidthIncludingTrailingWhitespace + PadX * 2, ft.Height + PadY * 2);

            // Subtle drop shadow
            var shadowBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0));
            shadowBrush.Freeze();
            dc.DrawRoundedRectangle(shadowBrush, null, new Rect(rect.X + 1.5, rect.Y + 2, rect.Width, rect.Height), 6, 6);

            dc.DrawRoundedRectangle(bgBrush, null, rect, 6, 6);
            dc.DrawText(ft, new Point(Position.X + PadX, Position.Y + PadY));
        }
        else
        {
            // Dark readability shadow behind bare text
            var shadowBrush = new SolidColorBrush(Color.FromArgb(165, 0, 0, 0));
            shadowBrush.Freeze();
            var shadowFt = BuildFormattedText(shadowBrush);
            dc.DrawText(shadowFt, new Point(Position.X + 1.5, Position.Y + 1.5));

            var fgBrush = new SolidColorBrush(Color);
            fgBrush.Freeze();
            var ft = BuildFormattedText(fgBrush);
            dc.DrawText(ft, Position);
        }
    }

    public override AnnotationItem Clone() => new TextAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        Position = Position,
        Text = Text,
        FontSize = FontSize,
        HasBackground = HasBackground,
        FontFamilyName = FontFamilyName
    };

    public override void CopyStateFrom(AnnotationItem other)
    {
        if (other is not TextAnnotation src) return;
        Color = src.Color;
        StrokeThickness = src.StrokeThickness;
        Position = src.Position;
        Text = src.Text;
        FontSize = src.FontSize;
        HasBackground = src.HasBackground;
        FontFamilyName = src.FontFamilyName;
    }
}
