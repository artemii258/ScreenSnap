using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;
using ScreenSnap.Services;

namespace ScreenSnap.Annotations;

public sealed class BlurAnnotation : AnnotationItem
{
    private BitmapSource? _cachedPatch;
    private BitmapSource? _cachedSource;
    private Int32Rect _cachedPixelRect;
    private BlurMode _cachedMode;
    private int _cachedStrength;
    private Color _cachedColor;

    public Rect Bounds { get; set; }
    public BlurMode Mode { get; set; } = BlurMode.Pixelate;
    public int Strength { get; set; } = 12;

    public override Rect GetBounds() => Bounds;

    public override bool HitTest(Point point, double tolerance = 8.0)
    {
        Rect b = Bounds;
        b.Inflate(tolerance * 0.5, tolerance * 0.5);
        return b.Contains(point);
    }

    public override void Move(Vector delta)
    {
        Bounds = new Rect(Bounds.X + delta.X, Bounds.Y + delta.Y, Bounds.Width, Bounds.Height);
    }

    public override void Resize(ResizeHandle handle, Point currentPoint, bool keepAspectRatio = false)
    {
        Bounds = ApplyRectResize(Bounds, handle, currentPoint, keepAspectRatio);
    }

    public override void InvalidateCache()
    {
        _cachedPatch = null;
        _cachedSource = null;
    }

    public override void Render(DrawingContext dc, BitmapSource? backgroundImage)
    {
        if (Bounds.Width < 2 || Bounds.Height < 2) return;

        if (backgroundImage is null)
        {
            var fallback = new SolidColorBrush(Color.FromArgb(140, 128, 128, 128));
            fallback.Freeze();
            dc.DrawRectangle(fallback, null, Bounds);
            return;
        }

        int x = Math.Max(0, (int)Math.Floor(Bounds.X));
        int y = Math.Max(0, (int)Math.Floor(Bounds.Y));
        int r = Math.Min(backgroundImage.PixelWidth, (int)Math.Ceiling(Bounds.Right));
        int b = Math.Min(backgroundImage.PixelHeight, (int)Math.Ceiling(Bounds.Bottom));
        int w = r - x;
        int h = b - y;
        if (w <= 0 || h <= 0) return;

        var pixelRect = new Int32Rect(x, y, w, h);

        if (_cachedPatch is null
            || !ReferenceEquals(_cachedSource, backgroundImage)
            || _cachedPixelRect != pixelRect
            || _cachedMode != Mode
            || _cachedStrength != Strength
            || (Mode == BlurMode.Solid && _cachedColor != Color))
        {
            _cachedPatch = BlurProcessor.ProcessRegion(
                backgroundImage,
                pixelRect,
                Mode,
                Strength,
                Mode == BlurMode.Solid ? Color : null);
            _cachedSource = backgroundImage;
            _cachedPixelRect = pixelRect;
            _cachedMode = Mode;
            _cachedStrength = Strength;
            _cachedColor = Color;
        }

        if (_cachedPatch is not null)
        {
            dc.DrawImage(_cachedPatch, new Rect(pixelRect.X, pixelRect.Y, pixelRect.Width, pixelRect.Height));
        }
    }

    public override AnnotationItem Clone() => new BlurAnnotation
    {
        Id = Id,
        Color = Color,
        StrokeThickness = StrokeThickness,
        Bounds = Bounds,
        Mode = Mode,
        Strength = Strength
    };

    public override void CopyStateFrom(AnnotationItem other)
    {
        if (other is not BlurAnnotation src) return;
        Color = src.Color;
        StrokeThickness = src.StrokeThickness;
        Bounds = src.Bounds;
        Mode = src.Mode;
        Strength = src.Strength;
        InvalidateCache();
    }
}
