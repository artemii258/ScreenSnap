using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Annotations;
using ScreenSnap.Models;

namespace ScreenSnap.Services;

public static class ImageExportService
{
    /// <summary>
    /// Renders base screenshot and all vector annotations 1:1 in exact pixel resolution (96 DPI).
    /// </summary>
    public static BitmapSource RenderComposite(BitmapSource baseImage, IReadOnlyList<AnnotationItem> annotations)
    {
        ArgumentNullException.ThrowIfNull(baseImage);

        if (annotations.Count == 0)
            return baseImage;

        int width = baseImage.PixelWidth;
        int height = baseImage.PixelHeight;

        var visual = new DrawingVisual();
        VisualTreeHelper.SetRootDpi(visual, new DpiScale(1.0, 1.0));
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawImage(baseImage, new Rect(0, 0, width, height));

            // Clip annotations to image bounds so nothing overflows outside
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
            foreach (var item in annotations)
            {
                item.Render(dc, baseImage);
            }
            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(width, height, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public static bool CopyToClipboard(BitmapSource image)
    {
        ArgumentNullException.ThrowIfNull(image);

        // Encode PNG stream too so apps like Discord/Telegram/Office receive lossless image data
        using var pngStream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(pngStream);
        byte[] pngBytes = pngStream.ToArray();

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                var dataObject = new DataObject();
                dataObject.SetImage(image);
                dataObject.SetData("PNG", new MemoryStream(pngBytes), false);
                Clipboard.SetDataObject(dataObject, copy: true);
                return true;
            }
            catch (ExternalException)
            {
                Thread.Sleep(25);
            }
        }

        return false;
    }

    public static void SaveToFile(BitmapSource image, string filePath, SaveImageFormat format, int jpegQuality = 92)
    {
        ArgumentNullException.ThrowIfNull(image);

        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tempPath = filePath + ".tmp";
        try
        {
            if (format == SaveImageFormat.WebP)
            {
                using var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
                WebPEncoder.Encode(image, fs);
            }
            else
            {
                BitmapSource toEncode = format is SaveImageFormat.Jpeg or SaveImageFormat.Bmp
                    ? FlattenOnWhiteIfNeeded(image)
                    : image;

                BitmapEncoder encoder = format switch
                {
                    SaveImageFormat.Jpeg => new JpegBitmapEncoder { QualityLevel = Math.Clamp(jpegQuality, 50, 100) },
                    SaveImageFormat.Bmp => new BmpBitmapEncoder(),
                    _ => new PngBitmapEncoder()
                };

                encoder.Frames.Add(BitmapFrame.Create(toEncode));
                using var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
                encoder.Save(fs);
            }
            File.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static BitmapSource FlattenOnWhiteIfNeeded(BitmapSource source)
    {
        if (source.Format == PixelFormats.Bgr24 || source.Format == PixelFormats.Bgr32)
            return source;

        int w = source.PixelWidth;
        int h = source.PixelHeight;
        var visual = new DrawingVisual();
        VisualTreeHelper.SetRootDpi(visual, new DpiScale(1.0, 1.0));
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawImage(source, new Rect(0, 0, w, h));
        }

        var rtb = new RenderTargetBitmap(w, h, 96.0, 96.0, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    public static SaveImageFormat DetectFormatFromPath(string filePath, SaveImageFormat fallback = SaveImageFormat.Png)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => SaveImageFormat.Jpeg,
            ".bmp" => SaveImageFormat.Bmp,
            ".webp" => SaveImageFormat.WebP,
            ".png" => SaveImageFormat.Png,
            _ => fallback
        };
    }
}
