using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Services;

public static class BeautifyProcessor
{
    public static LinearGradientBrush CreatePresetBrush(string? presetId)
    {
        BeautifyPreset preset = BeautifyPreset.GetById(presetId);
        var brush = new LinearGradientBrush(preset.StartColor, preset.EndColor, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    public static BitmapSource Apply(BitmapSource source, BeautifyOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (options is null || !options.Enabled)
            return source;

        int pad = Math.Clamp(options.Padding, 0, 160);
        double radius = Math.Clamp(options.CornerRadius, 0, 48);
        double shadowOpacity = Math.Clamp(options.ShadowOpacity, 0.0, 0.75);

        int imgW = source.PixelWidth;
        int imgH = source.PixelHeight;
        int totalW = imgW + pad * 2;
        int totalH = imgH + pad * 2;

        var visual = new DrawingVisual();
        VisualTreeHelper.SetRootDpi(visual, new DpiScale(1.0, 1.0));
        using (DrawingContext dc = visual.RenderOpen())
        {
            // 1. Gradient backdrop
            dc.DrawRectangle(CreatePresetBrush(options.PresetId), null, new Rect(0, 0, totalW, totalH));

            var imgRect = new Rect(pad, pad, imgW, imgH);
            var clipGeo = new RectangleGeometry(imgRect, radius, radius);
            clipGeo.Freeze();

            // 2. Soft drop shadow layered behind rounded frame
            if (shadowOpacity > 0.01 && pad > 0)
            {
                var shadowHost = new DrawingVisual();
                using (DrawingContext sdc = shadowHost.RenderOpen())
                {
                    sdc.DrawRoundedRectangle(Brushes.Black, null, imgRect, radius, radius);
                }
                shadowHost.Effect = new DropShadowEffect
                {
                    BlurRadius = Math.Clamp(pad * 0.9, 10, 44),
                    ShadowDepth = Math.Clamp(pad * 0.25, 4, 14),
                    Direction = 270,
                    Opacity = shadowOpacity,
                    Color = Color.FromRgb(10, 12, 20)
                };
                // Draw shadow via VisualBrush workaround isn't supported with Effect inside RenderOpen; use layered rounded rects
                shadowHost.Effect = null;
                int layers = 6;
                for (int i = layers; i >= 1; i--)
                {
                    double spread = i * Math.Max(1.8, pad * 0.14);
                    double offsetY = i * Math.Max(1.0, pad * 0.04);
                    byte alpha = (byte)Math.Clamp((int)(shadowOpacity * 90 / layers), 4, 48);
                    var sb = new SolidColorBrush(Color.FromArgb(alpha, 10, 12, 20));
                    sb.Freeze();
                    var sr = new Rect(imgRect.X - spread, imgRect.Y - spread * 0.5 + offsetY, imgRect.Width + spread * 2, imgRect.Height + spread * 1.5);
                    dc.DrawRoundedRectangle(sb, null, sr, radius + spread * 0.5, radius + spread * 0.5);
                }
            }

            // 3. Clipped screenshot
            dc.PushClip(clipGeo);
            dc.DrawImage(source, imgRect);
            dc.Pop();

            // Subtle crisp border on card
            var borderPen = new Pen(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), 1.0);
            borderPen.Freeze();
            dc.DrawRoundedRectangle(null, borderPen, imgRect, radius, radius);
        }

        var rtb = new RenderTargetBitmap(totalW, totalH, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }
}
