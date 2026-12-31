using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    private static async Task<(uint Width, uint Height, byte[] Pixels)?> TryDecodeWithSystemWicWebPAsync(string path)
    {
        try
        {
            StorageFile file = await StorageFile.GetFileFromPathAsync(path);
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
            global::Windows.Graphics.Imaging.BitmapDecoder decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            PixelDataProvider data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Straight,
                new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            return (decoder.PixelWidth, decoder.PixelHeight, data.DetachPixelData());
        }
        catch (System.Runtime.InteropServices.COMException ex)
            when (ex.HResult is unchecked((int)0x88982F8B) // WINCODEC_ERR_COMPONENTINITIALIZEFAILURE (Windows Server Store codec stub)
                  or unchecked((int)0x88982F50)           // WINCODEC_ERR_COMPONENTNOTFOUND
                  or unchecked((int)0x80040154))          // REGDB_E_CLASSNOTREG
        {
            return null;
        }
    }

    private static void AssertValidVp8lContainer(byte[] fileBytes, int expectedWidth, int expectedHeight)
    {
        Assert.True(fileBytes.Length >= 25, "WebP file too short");
        Assert.Equal((byte)'R', fileBytes[0]);
        Assert.Equal((byte)'I', fileBytes[1]);
        Assert.Equal((byte)'F', fileBytes[2]);
        Assert.Equal((byte)'F', fileBytes[3]);
        uint riffSize = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.AsSpan(4, 4));
        Assert.Equal((uint)(fileBytes.Length - 8), riffSize);
        Assert.Equal((byte)'W', fileBytes[8]);
        Assert.Equal((byte)'E', fileBytes[9]);
        Assert.Equal((byte)'B', fileBytes[10]);
        Assert.Equal((byte)'P', fileBytes[11]);
        Assert.Equal((byte)'V', fileBytes[12]);
        Assert.Equal((byte)'P', fileBytes[13]);
        Assert.Equal((byte)'8', fileBytes[14]);
        Assert.Equal((byte)'L', fileBytes[15]);

        uint payloadSize = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.AsSpan(16, 4));
        uint paddedPayload = payloadSize + (payloadSize & 1u);
        Assert.Equal((uint)(fileBytes.Length - 20), paddedPayload);

        // VP8L signature and 32-bit header: width-1 (14b) | height-1 (14b) | alpha (1b) | version=0 (3b)
        Assert.Equal((byte)0x2F, fileBytes[20]);
        uint headerBits = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.AsSpan(21, 4));
        int decodedW = (int)(headerBits & 0x3FFFu) + 1;
        int decodedH = (int)((headerBits >> 14) & 0x3FFFu) + 1;
        uint version = (headerBits >> 29) & 0x7u;
        Assert.Equal(expectedWidth, decodedW);
        Assert.Equal(expectedHeight, decodedH);
        Assert.Equal(0u, version);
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
                AssertValidVp8lContainer(fileBytes, src.PixelWidth, src.PixelHeight);

                var decoded = await TryDecodeWithSystemWicWebPAsync(path);
                if (decoded is null)
                    continue;

                Assert.Equal((uint)src.PixelWidth, decoded.Value.Width);
                Assert.Equal((uint)src.PixelHeight, decoded.Value.Height);

                byte[] actual = decoded.Value.Pixels;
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

    [Fact]
    public void HighlighterAnnotation_SupportsOpacityAndStraightLine_AndBlendsOverDarkText()
    {
        var baseImg = CreateBitmap(120, 60, (x, y) =>
            (x >= 20 && x < 100 && y >= 25 && y < 35) ? Color.FromRgb(20, 20, 20) : Colors.White);

        var straightHl = new FreehandAnnotation
        {
            IsHighlighter = true,
            IsStraightLine = true,
            HighlighterOpacity = 0.40,
            Color = Color.FromRgb(234, 179, 8),
            StrokeThickness = 6.0,
            Points = new List<Point> { new(10, 30), new(110, 30) }
        };

        var cloned = (FreehandAnnotation)straightHl.Clone();
        Assert.True(cloned.IsHighlighter);
        Assert.True(cloned.IsStraightLine);
        Assert.Equal(0.40, cloned.HighlighterOpacity, precision: 2);

        BitmapSource composite = ImageExportService.RenderComposite(baseImg, new AnnotationItem[] { straightHl });
        Color onWhite = ScreenCaptureService.GetPixelColor(composite, 15, 30);
        Color onText = ScreenCaptureService.GetPixelColor(composite, 60, 30);

        // Background is tinted warm yellow (R > B), dark text stays clearly darker than background
        Assert.True(onWhite.R > onWhite.B + 50, $"Expected yellow tint on white, got {onWhite}");
        Assert.True(onText.R < onWhite.R - 100, $"Expected text to stay readable/darker, text={onText}, bg={onWhite}");
    }

    [Fact]
    public void ScrollingCaptureService_StitchFrames_FourFramesWithStickyHeaderAndFooter_HasNoDuplicateHeader()
    {
        const int w = 80;
        const int frameH = 120;
        const int headerH = 16;
        const int footerH = 12;
        const int contentH = frameH - headerH - footerH; // 92
        const int shift = 40;

        static Color DocPixel(int x, int y)
        {
            int band = y / 4;
            return Color.FromRgb((byte)((band * 37 + 11) % 256), (byte)((band * 73 + x * 3) % 256), (byte)((band * 19 + 40) % 256));
        }

        static Color HeaderPixel(int x, int y) => Color.FromRgb(220, 40, (byte)(60 + y));
        static Color FooterPixel(int x, int y) => Color.FromRgb(30, 180, (byte)(46 + (y % 4)));

        BitmapSource MakeViewport(int scrollOffset) => CreateBitmap(w, frameH, (x, y) =>
        {
            if (y < headerH) return HeaderPixel(x, y);
            if (y >= headerH + contentH) return FooterPixel(x, y);
            return DocPixel(x, scrollOffset + (y - headerH));
        });

        BitmapSource v1 = MakeViewport(0);
        BitmapSource v2 = MakeViewport(shift);
        BitmapSource v3 = MakeViewport(shift * 2);
        BitmapSource v4 = MakeViewport(shift * 3);

        BitmapSource acc = v1;
        BitmapSource prev = v1;
        foreach (BitmapSource next in new[] { v2, v3, v4 })
        {
            var (combined, added) = ScrollingCaptureService.StitchFrames(acc, next, prev);
            Assert.Equal(shift, added);
            acc = combined;
            prev = next;
        }

        int expectedH = frameH + shift * 3; // 240
        Assert.Equal(expectedH, acc.PixelHeight);

        // Verify top sticky header
        for (int y = 0; y < headerH; y++)
        {
            Assert.Equal(HeaderPixel(40, y), ScreenCaptureService.GetPixelColor(acc, 40, y));
        }

        // Verify full stitched document body (0..211) with zero duplicated header
        int expectedDocRows = contentH + shift * 3; // 212
        for (int docY = 0; docY < expectedDocRows; docY++)
        {
            Color actual = ScreenCaptureService.GetPixelColor(acc, 40, headerH + docY);
            Color expected = DocPixel(40, docY);
            Assert.True(actual == expected, $"Mismatch at docY={docY}: expected {expected}, actual {actual}");
        }

        // Verify bottom sticky footer
        for (int f = 0; f < footerH; f++)
        {
            int y = expectedH - footerH + f;
            Assert.Equal(FooterPixel(40, frameH - footerH + f), ScreenCaptureService.GetPixelColor(acc, 40, y));
        }
    }

    [Fact]
    public void CoordinateMapper_ClampRegionToBounds_HandlesInBoundsPartialAndOffScreen()
    {
        var screen = new Native.RECT(0, 0, 1920, 1080);

        var inside = CoordinateMapper.ClampRegionToBounds(new Native.RECT(100, 120, 500, 420), screen);
        Assert.Equal(100, inside.Left);
        Assert.Equal(120, inside.Top);
        Assert.Equal(500, inside.Right);
        Assert.Equal(420, inside.Bottom);

        var partial = CoordinateMapper.ClampRegionToBounds(new Native.RECT(1800, 900, 2400, 1200), screen);
        Assert.Equal(1800, partial.Left);
        Assert.Equal(900, partial.Top);
        Assert.Equal(1920, partial.Right);
        Assert.Equal(1080, partial.Bottom);

        var offScreen = CoordinateMapper.ClampRegionToBounds(new Native.RECT(1920, 0, 2560, 720), screen);
        Assert.True(offScreen.IsEmpty);
    }

    [Fact]
    public void ScreenshotHistoryService_RenameEntry_HardensReservedExtensionsLengthAndCaseOnlyRename()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapRenameSec_" + Guid.NewGuid().ToString("N"));
        string savesDir = Path.Combine(tempDir, "saves");
        Directory.CreateDirectory(savesDir);
        try
        {
            string savedPath = Path.Combine(savesDir, "shot1.png");
            File.WriteAllBytes(savedPath, new byte[] { 1, 2, 3 });

            var svc = new ScreenshotHistoryService(Path.Combine(tempDir, "history"));
            var entry = svc.AddEntry(CreateBitmap(20, 20, (_, _) => Colors.Blue), 30, savedPath);

            Assert.False(svc.RenameEntry(entry.Id, "CON.png", out _));
            Assert.False(svc.RenameEntry(entry.Id, "NUL.txt", out _));
            Assert.False(svc.RenameEntry(entry.Id, "COM1.foo.png", out _));
            Assert.False(svc.RenameEntry(entry.Id, new string('a', 130), out _));

            // Case-only rename succeeds cleanly with no leftover .tmp files
            Assert.True(svc.RenameEntry(entry.Id, "Shot1", out string? err));
            Assert.Null(err);
            var updated = svc.GetEntries()[0];
            Assert.Equal("Shot1", updated.DisplayName);
            Assert.EndsWith("Shot1.png", updated.SavedFilePath, StringComparison.Ordinal);
            Assert.True(File.Exists(updated.SavedFilePath));
            Assert.Empty(Directory.GetFiles(savesDir, "*.tmp"));

            // SettingsService.FormatFileName also prefixes reserved base segments with extensions
            string formatted = SettingsService.FormatFileName("CON.foo", new DateTime(2026, 12, 29, 10, 0, 0), SaveImageFormat.Png);
            Assert.StartsWith("_", formatted, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task WebPEncoder_2DDistanceMapAndLargerImage_RoundTripsAndCompresses()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ScreenSnapWebP2D_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var cases = new (string Name, BitmapSource Bitmap, bool CheckSmallerThanRaw)[]
            {
                ("strip_1x16", CreateBitmap(1, 16, (_, y) => Color.FromRgb((byte)(y * 15), 100, (byte)(255 - y * 15))), false),
                ("diag_2d", CreateBitmap(32, 32, (x, y) =>
                {
                    int k = ((x - y) & 3) * 60;
                    return Color.FromRgb((byte)k, (byte)(255 - k), (byte)((x + y) % 8 == 0 ? 255 : 40));
                }), true),
                ("ui_240x160", CreateBitmap(240, 160, (x, y) =>
                    y < 24 ? Color.FromRgb(48, 52, 70)
                    : (x >= 16 && x < 224 && y >= 40 && y < 140 && (y % 12 < 5)
                        ? Color.FromRgb(140, 170, 238)
                        : Color.FromRgb((byte)(230 + (x % 4)), (byte)(233 + (y % 4)), 242))), true)
            };

            foreach (var (name, src, checkSmaller) in cases)
            {
                string path = Path.Combine(tempDir, $"{name}.webp");
                ImageExportService.SaveToFile(src, path, SaveImageFormat.WebP);

                byte[] fileBytes = await File.ReadAllBytesAsync(path);
                AssertValidVp8lContainer(fileBytes, src.PixelWidth, src.PixelHeight);

                byte[] expected = GetBgraBytes(src);
                if (checkSmaller)
                {
                    Assert.True(fileBytes.Length < expected.Length, $"{name}: expected compressed ({fileBytes.Length}) < raw ({expected.Length})");
                }

                var decoded = await TryDecodeWithSystemWicWebPAsync(path);
                if (decoded is null)
                    continue;

                Assert.Equal((uint)src.PixelWidth, decoded.Value.Width);
                Assert.Equal((uint)src.PixelHeight, decoded.Value.Height);

                byte[] actual = decoded.Value.Pixels;
                Assert.Equal(expected.Length, actual.Length);
                for (int i = 0; i < expected.Length; i += 4)
                {
                    Assert.True(
                        expected[i] == actual[i] && expected[i + 1] == actual[i + 1] && expected[i + 2] == actual[i + 2] && expected[i + 3] == actual[i + 3],
                        $"{name} px {i / 4}: expected BGRA({expected[i]},{expected[i + 1]},{expected[i + 2]},{expected[i + 3]}), actual BGRA({actual[i]},{actual[i + 1]},{actual[i + 2]},{actual[i + 3]})");
                }
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void BlurAnnotation_SolidMode_RendersCustomColorAndUpdatesAfterColorChange()
    {
        var baseImg = CreateBitmap(60, 40, (_, _) => Colors.White);
        var red = Color.FromRgb(239, 68, 68);
        var blue = Color.FromRgb(59, 130, 246);

        var solid = new BlurAnnotation
        {
            Bounds = new Rect(10, 10, 30, 20),
            Mode = BlurMode.Solid,
            Color = red
        };

        BitmapSource render1 = ImageExportService.RenderComposite(baseImg, new AnnotationItem[] { solid });
        Color px1 = ScreenCaptureService.GetPixelColor(render1, 20, 18);
        Assert.Equal(red.R, px1.R);
        Assert.Equal(red.G, px1.G);
        Assert.Equal(red.B, px1.B);

        // Changing color updates cached brush cleanly
        solid.Color = blue;
        BitmapSource render2 = ImageExportService.RenderComposite(baseImg, new AnnotationItem[] { solid });
        Color px2 = ScreenCaptureService.GetPixelColor(render2, 20, 18);
        Assert.Equal(blue.R, px2.R);
        Assert.Equal(blue.G, px2.G);
        Assert.Equal(blue.B, px2.B);
        Assert.Equal(Colors.White.R, ScreenCaptureService.GetPixelColor(render2, 2, 2).R);
    }

    [Fact]
    public void AnnotationCanvas_HasRulerAndClearRuler_WorkOnStaThread()
    {
        Exception? threadEx = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var canvas = new ScreenSnap.Controls.AnnotationCanvas();
                Assert.False(canvas.HasRuler);

                var field = typeof(ScreenSnap.Controls.AnnotationCanvas).GetField("_hasRuler",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert.NotNull(field);
                field!.SetValue(canvas, true);
                Assert.True(canvas.HasRuler);

                canvas.ClearRuler();
                Assert.False(canvas.HasRuler);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadEx);
    }

    [Fact]
    public void MemoryOptimization_ReleaseResourcesAndTrimWorkingSet_WorkSafely()
    {
        Native.NativeMethods.TrimWorkingSet();

        Exception? threadEx = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                var canvas = new ScreenSnap.Controls.AnnotationCanvas();
                var bmp = CreateBitmap(64, 48, (_, _) => Colors.CornflowerBlue);
                canvas.LoadImage(bmp);
                Assert.NotNull(canvas.BaseImage);

                var listField = typeof(ScreenSnap.Controls.AnnotationCanvas).GetField("_annotations",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert.NotNull(listField);
                var list = (List<AnnotationItem>)listField!.GetValue(canvas)!;
                canvas.History.Execute(new AddAnnotationCommand(list, new RectangleAnnotation
                {
                    Bounds = new Rect(4, 4, 20, 20),
                    Color = Colors.Red
                }));
                Assert.Single(canvas.Annotations);
                Assert.True(canvas.History.CanUndo);

                canvas.ReleaseResources();

                Assert.Null(canvas.BaseImage);
                Assert.Empty(canvas.Annotations);
                Assert.False(canvas.History.CanUndo);
                Assert.False(canvas.History.CanRedo);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(threadEx);
    }

    [Fact]
    public void ScreenCaptureService_CaptureRegion_DirectDibProducesOpaqueFrozenBgra32()
    {
        var capture = new ScreenCaptureService().CaptureRegion(new Native.RECT(0, 0, 16, 16));
        Assert.True(capture.IsFrozen);
        Assert.Equal(PixelFormats.Bgra32, capture.Format);
        Assert.Equal(16, capture.PixelWidth);
        Assert.Equal(16, capture.PixelHeight);

        byte[] px = new byte[4];
        capture.CopyPixels(new Int32Rect(0, 0, 1, 1), px, 4, 0);
        Assert.Equal((byte)255, px[3]);
    }
}
