using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Annotations;
using ScreenSnap.Models;
using ScreenSnap.Services;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class V110FeaturesTests
{
    private static BitmapSource CreateBitmap(int w, int h, Func<int, int, Color> pixelAt)
    {
        int stride = w * 4;
        byte[] px = new byte[stride * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Color c = pixelAt(x, y);
                int i = y * stride + x * 4;
                px[i] = c.B;
                px[i + 1] = c.G;
                px[i + 2] = c.R;
                px[i + 3] = c.A;
            }
        }
        var bmp = BitmapSource.Create(w, h, 96.0, 96.0, PixelFormats.Bgra32, null, px, stride);
        bmp.Freeze();
        return bmp;
    }

    private static byte[] GetBgraBytes(BitmapSource bmp)
    {
        BitmapSource norm = bmp.Format == PixelFormats.Bgra32
            ? bmp
            : new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        int stride = norm.PixelWidth * 4;
        byte[] px = new byte[stride * norm.PixelHeight];
        norm.CopyPixels(px, stride, 0);
        return px;
    }

    [Fact]
    public async Task WebPEncoder_RoundTripsPixelPerfect_AcrossSimpleLz77AndAlphaImages()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapWebPTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var cases = new (string Name, BitmapSource Bitmap)[]
            {
                ("1x1", CreateBitmap(1, 1, (_, _) => Color.FromArgb(255, 12, 34, 56))),
                ("solid_1color", CreateBitmap(32, 24, (_, _) => Color.FromArgb(255, 140, 170, 238))),
                ("checker_2color", CreateBitmap(20, 20, (x, y) => ((x + y) % 2 == 0) ? Color.FromRgb(30, 40, 50) : Color.FromRgb(220, 230, 240))),
                ("ui_repeats", CreateBitmap(96, 64, (x, y) =>
                    y < 10 ? Color.FromRgb(46, 52, 64)
                    : (x >= 10 && x < 86 && y >= 18 && y < 54 && (y % 8 < 3)
                        ? Color.FromRgb(136, 192, 208)
                        : Color.FromRgb(236, 239, 244)))),
                ("alpha_grad", CreateBitmap(40, 30, (x, y) => Color.FromArgb(
                    (byte)(x * 255 / 39),
                    (byte)(y * 255 / 29),
                    (byte)((x * 5 + y * 3) % 256),
                    (byte)(255 - x * 255 / 39))))
            };

            foreach (var (name, src) in cases)
            {
                string path = Path.Combine(tempDir, $"{name}.webp");
                ImageExportService.SaveToFile(src, path, SaveImageFormat.WebP);

                byte[] fileBytes = await File.ReadAllBytesAsync(path);
                Assert.True(fileBytes.Length >= 20, $"{name}: file too short");
                Assert.Equal((byte)'R', fileBytes[0]);
                Assert.Equal((byte)'I', fileBytes[1]);
                Assert.Equal((byte)'F', fileBytes[2]);
                Assert.Equal((byte)'F', fileBytes[3]);
                Assert.Equal((byte)'W', fileBytes[8]);
                Assert.Equal((byte)'E', fileBytes[9]);
                Assert.Equal((byte)'B', fileBytes[10]);
                Assert.Equal((byte)'P', fileBytes[11]);
                Assert.Equal((byte)'V', fileBytes[12]);
                Assert.Equal((byte)'P', fileBytes[13]);
                Assert.Equal((byte)'8', fileBytes[14]);
                Assert.Equal((byte)'L', fileBytes[15]);

                // Independently decode using Windows.Graphics.Imaging (Microsoft.WebpImageExtension)
                StorageFile file = await StorageFile.GetFileFromPathAsync(path);
                using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
                global::Windows.Graphics.Imaging.BitmapDecoder decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                Assert.Equal((uint)src.PixelWidth, decoder.PixelWidth);
                Assert.Equal((uint)src.PixelHeight, decoder.PixelHeight);

                PixelDataProvider data = await decoder.GetPixelDataAsync(
                    BitmapPixelFormat.Bgra8,
                    BitmapAlphaMode.Straight,
                    new BitmapTransform(),
                    ExifOrientationMode.IgnoreExifOrientation,
                    ColorManagementMode.DoNotColorManage);

                byte[] actual = data.DetachPixelData();
                byte[] expected = GetBgraBytes(src);
                Assert.Equal(expected.Length, actual.Length);
                for (int i = 0; i < expected.Length; i += 4)
                {
                    byte expA = expected[i + 3];
                    byte actA = actual[i + 3];
                    Assert.True(expA == actA, $"{name} px {i / 4} A: expected {expA}, actual {actA}");
                    if (expA == 0) continue; // Fully transparent RGB values may be zeroed by decoder
                    Assert.True(
                        expected[i] == actual[i] && expected[i + 1] == actual[i + 1] && expected[i + 2] == actual[i + 2],
                        $"{name} px {i / 4}: expected BGRA({expected[i]},{expected[i + 1]},{expected[i + 2]},{expA}), actual BGRA({actual[i]},{actual[i + 1]},{actual[i + 2]},{actA})");
                }
            }

            Assert.Equal(SaveImageFormat.WebP, ImageExportService.DetectFormatFromPath(@"C:\foo\bar.webp"));
            Assert.Equal(".webp", SettingsService.GetExtension(SaveImageFormat.WebP));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BlurProcessor_SolidMode_FillsExactOpaqueColor()
    {
        var src = CreateBitmap(40, 30, (x, y) => Color.FromRgb((byte)(x * 6), (byte)(y * 8), 200));
        var fill = Color.FromRgb(15, 23, 42);
        BitmapSource? patch = BlurProcessor.ProcessRegion(src, new Int32Rect(5, 5, 20, 10), BlurMode.Solid, strength: 12, solidColor: fill);

        Assert.NotNull(patch);
        Assert.Equal(20, patch!.PixelWidth);
        Assert.Equal(10, patch.PixelHeight);
        Color center = ScreenCaptureService.GetPixelColor(patch, 10, 5);
        Assert.Equal(fill.R, center.R);
        Assert.Equal(fill.G, center.G);
        Assert.Equal(fill.B, center.B);
    }

    [Fact]
    public void BeautifyProcessor_RespectsEnabledFlagPaddingAndAllPresets()
    {
        var src = CreateBitmap(100, 60, (_, _) => Colors.White);

        var disabled = new BeautifyOptions { Enabled = false, Padding = 32 };
        Assert.Same(src, BeautifyProcessor.Apply(src, disabled));

        foreach (BeautifyPreset preset in BeautifyPreset.Presets)
        {
            var opts = new BeautifyOptions { Enabled = true, Padding = 24, CornerRadius = 12, ShadowOpacity = 0.35, PresetId = preset.Id };
            BitmapSource outBmp = BeautifyProcessor.Apply(src, opts);
            Assert.Equal(148, outBmp.PixelWidth);
            Assert.Equal(108, outBmp.PixelHeight);
            Assert.True(outBmp.IsFrozen);
        }
    }

    [Fact]
    public void ReorderAnnotationCommand_ExecutesAndUndoesZOrder()
    {
        var a = new RectangleAnnotation { Bounds = new Rect(0, 0, 10, 10) };
        var b = new RectangleAnnotation { Bounds = new Rect(5, 5, 10, 10) };
        var c = new RectangleAnnotation { Bounds = new Rect(10, 10, 10, 10) };
        var list = new List<AnnotationItem> { a, b, c };
        var history = new HistoryManager();

        history.Execute(new ReorderAnnotationCommand(list, a, 2, "На передний план"));
        Assert.Same(b, list[0]);
        Assert.Same(c, list[1]);
        Assert.Same(a, list[2]);

        Assert.True(history.Undo());
        Assert.Same(a, list[0]);
        Assert.Same(b, list[1]);
        Assert.Same(c, list[2]);

        Assert.True(history.Redo());
        Assert.Same(a, list[2]);
    }

    [Fact]
    public void ScreenshotHistoryService_RenameEntry_ValidatesAndRenamesSavedFileSafely()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapRename_" + Guid.NewGuid().ToString("N"));
        string savesDir = Path.Combine(tempDir, "saves");
        Directory.CreateDirectory(savesDir);
        try
        {
            string savedPath = Path.Combine(savesDir, "shot1.png");
            string existingOther = Path.Combine(savesDir, "taken.png");
            File.WriteAllBytes(savedPath, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(existingOther, new byte[] { 4, 5, 6 });

            var svc = new ScreenshotHistoryService(Path.Combine(tempDir, "history"));
            var entry = svc.AddEntry(CreateBitmap(20, 20, (_, _) => Colors.Blue), 30, savedPath);

            Assert.False(svc.RenameEntry(entry.Id, "   ", out _));
            Assert.False(svc.RenameEntry(entry.Id, "bad*name", out _));
            Assert.False(svc.RenameEntry(entry.Id, "CON", out _));
            Assert.False(svc.RenameEntry(entry.Id, "taken", out string? clashErr));
            Assert.NotNull(clashErr);

            Assert.True(svc.RenameEntry(entry.Id, "Мой отчёт", out string? err));
            Assert.Null(err);

            var updated = svc.GetEntries()[0];
            Assert.Equal("Мой отчёт", updated.DisplayName);
            string expectedPath = Path.Combine(savesDir, "Мой отчёт.png");
            Assert.Equal(expectedPath, updated.SavedFilePath);
            Assert.True(File.Exists(expectedPath));
            Assert.False(File.Exists(savedPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task OcrService_FormatsLinesAndRunsWithoutCrash()
    {
        string[] lines = { "  Привет  мир ", "", "вторая   строка" };
        Assert.Equal($"Привет  мир{Environment.NewLine}вторая   строка", OcrService.FormatRecognizedText(lines, stripLineBreaks: false));
        Assert.Equal("Привет мир вторая строка", OcrService.FormatRecognizedText(lines, stripLineBreaks: true));

        var bmp = CreateBitmap(64, 32, (_, _) => Colors.White);
        OcrRecognitionResult res = await OcrService.RecognizeAsync(bmp, stripLineBreaks: true);
        Assert.NotNull(res);
    }

    [Fact]
    public void ScrollingCaptureService_StitchFrames_HandlesOverlapIdenticalAndStickyHeaderFooter()
    {
        // Build a tall virtual document of 300 rows with distinct stripe colors every 4 px
        static Color DocPixel(int x, int y)
        {
            int band = y / 4;
            return Color.FromRgb((byte)((band * 37) % 256), (byte)((band * 73 + x * 3) % 256), (byte)((band * 19 + 40) % 256));
        }

        // Case 1: Identical frames -> AddedPixels == 0
        var frameA = CreateBitmap(80, 120, (x, y) => DocPixel(x, y));
        var (sameCombined, sameAdded) = ScrollingCaptureService.StitchFrames(frameA, frameA);
        Assert.Equal(0, sameAdded);
        Assert.Equal(120, sameCombined.PixelHeight);

        // Case 2: Shifted down by 40 px with sticky 16px top header and fixed 12px bottom footer
        const int headerH = 16;
        const int contentH = 92; // 120 - 16 - 12 (bottom 12px is fixed footer)
        const int shift = 40;

        static Color HeaderPixel(int x, int y) => Color.FromRgb(46, 52, (byte)(64 + y));
        static Color FooterPixel(int x, int y) => Color.FromRgb(30, 30, (byte)(46 + (y % 4)));

        BitmapSource MakeViewport(int scrollOffset) => CreateBitmap(80, 120, (x, y) =>
        {
            if (y < headerH) return HeaderPixel(x, y);
            if (y >= headerH + contentH) return FooterPixel(x, y);
            return DocPixel(x, scrollOffset + (y - headerH));
        });

        var v1 = MakeViewport(0);
        var v2 = MakeViewport(shift);
        var (stitched, added) = ScrollingCaptureService.StitchFrames(v1, v2, v1);

        Assert.Equal(shift, added);
        Assert.Equal(120 + shift, stitched.PixelHeight);
    }

    [Fact]
    public void AppSettings_V110Fields_DefaultCloneAndRoundTrip()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.HasLastRegion);
        Assert.Equal(0, defaults.CaptureDelaySeconds);
        Assert.False(defaults.OcrStripLineBreaks);
        Assert.Equal(System.Windows.Input.Key.R, defaults.RepeatRegionHotkey.Key);
        Assert.Equal(System.Windows.Input.Key.S, defaults.ScrollingCaptureHotkey.Key);
        Assert.True(defaults.DelayedCaptureHotkey.IsEmpty);

        defaults.Theme = AppTheme.Everforest;
        defaults.ImageFormat = SaveImageFormat.WebP;
        defaults.LastRegionX = 100;
        defaults.LastRegionY = 200;
        defaults.LastRegionWidth = 300;
        defaults.LastRegionHeight = 150;
        defaults.CaptureDelaySeconds = 5;
        defaults.OcrStripLineBreaks = true;

        var clone = defaults.Clone();
        Assert.True(clone.HasLastRegion);
        Assert.Equal(AppTheme.Everforest, clone.Theme);
        Assert.Equal(SaveImageFormat.WebP, clone.ImageFormat);
        Assert.Equal(5, clone.CaptureDelaySeconds);
        Assert.True(clone.OcrStripLineBreaks);

        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapV110Set_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var svc = new SettingsService(Path.Combine(tempDir, "settings.json"));
            svc.Save(defaults);
            var loaded = svc.Load();
            Assert.Equal(AppTheme.Everforest, loaded.Theme);
            Assert.Equal(SaveImageFormat.WebP, loaded.ImageFormat);
            Assert.Equal(300, loaded.LastRegionWidth);
            Assert.Equal(5, loaded.CaptureDelaySeconds);
            Assert.True(loaded.OcrStripLineBreaks);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
