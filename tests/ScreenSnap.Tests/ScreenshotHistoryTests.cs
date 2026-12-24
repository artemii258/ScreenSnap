using System;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;
using ScreenSnap.Services;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class ScreenshotHistoryTests
{
    private static string CreateTempRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ScreenSnapHistoryTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static BitmapSource CreateSolidBitmap(int width, int height, Color color)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    [Fact]
    public void AppSettings_Defaults_EnableHistoryTrue_Max30_CtrlShiftH_AndClonePreservesValues()
    {
        var defaults = new AppSettings();
        Assert.True(defaults.EnableHistory);
        Assert.Equal(30, defaults.HistoryMaxItems);
        Assert.Equal(new HotkeyBinding(Key.H, ctrl: true, shift: true), defaults.HistoryHotkey);

        defaults.EnableHistory = false;
        defaults.HistoryMaxItems = 100;
        defaults.HistoryHotkey = new HotkeyBinding(Key.F8, ctrl: true, alt: true);

        AppSettings clone = defaults.Clone();
        Assert.False(clone.EnableHistory);
        Assert.Equal(100, clone.HistoryMaxItems);
        Assert.Equal(new HotkeyBinding(Key.F8, ctrl: true, alt: true), clone.HistoryHotkey);

        // Mutating original hotkey binding must not mutate clone
        defaults.HistoryHotkey.Key = Key.F9;
        Assert.Equal(Key.F8, clone.HistoryHotkey.Key);
    }

    [Fact]
    public void SettingsService_SaveAndLoad_RoundTripsHistorySettings_AndNormalizesInvalidValues()
    {
        string tempDir = CreateTempRoot();
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            var service = new SettingsService(settingsPath);

            var custom = new AppSettings
            {
                EnableHistory = false,
                HistoryMaxItems = 50,
                HistoryHotkey = new HotkeyBinding(Key.H, ctrl: true, alt: true)
            };
            service.Save(custom);

            AppSettings loaded = service.Load();
            Assert.False(loaded.EnableHistory);
            Assert.Equal(50, loaded.HistoryMaxItems);
            Assert.Equal(new HotkeyBinding(Key.H, ctrl: true, alt: true), loaded.HistoryHotkey);

            // Zero/negative limit and null hotkey in hand-edited JSON normalize safely
            File.WriteAllText(settingsPath, """
            {
              "EnableHistory": true,
              "HistoryMaxItems": 0,
              "HistoryHotkey": null
            }
            """);

            AppSettings normalized = service.Load();
            Assert.True(normalized.EnableHistory);
            Assert.Equal(30, normalized.HistoryMaxItems);
            Assert.Equal(new HotkeyBinding(Key.H, ctrl: true, shift: true), normalized.HistoryHotkey);

            // Excessive limit clamps to upper bound (500)
            File.WriteAllText(settingsPath, """{ "HistoryMaxItems": 9999 }""");
            Assert.Equal(500, service.Load().HistoryMaxItems);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void RecordIfEnabled_WhenHistoryDisabled_WritesNothingAndDoesNotCreateHistoryFolder()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            string historyDir = Path.Combine(tempRoot, "history");
            var service = new ScreenshotHistoryService(historyDir);
            var settings = new AppSettings
            {
                EnableHistory = false,
                HistoryMaxItems = 30
            };

            BitmapSource bmp = CreateSolidBitmap(64, 48, Color.FromRgb(239, 68, 68));
            ScreenshotHistoryEntry? recorded = service.RecordIfEnabled(bmp, settings, @"C:\fake\saved.png");

            Assert.Null(recorded);
            Assert.Empty(service.GetEntries());
            Assert.False(Directory.Exists(historyDir));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void AddEntry_PersistsPngAndIndex_OrdersNewestFirst_AndReloadsAcrossServiceInstances()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            string historyDir = Path.Combine(tempRoot, "history");
            var service = new ScreenshotHistoryService(historyDir);
            int changeEvents = 0;
            service.HistoryChanged += (_, _) => changeEvents++;

            BitmapSource firstBmp = CreateSolidBitmap(120, 80, Color.FromRgb(239, 68, 68));
            BitmapSource secondBmp = CreateSolidBitmap(200, 150, Color.FromRgb(34, 197, 94));
            string externalSavedPath = Path.Combine(tempRoot, "external_shot.png");
            File.WriteAllBytes(externalSavedPath, new byte[] { 1, 2, 3 });

            ScreenshotHistoryEntry first = service.AddEntry(firstBmp, maxItems: 30, savedFilePath: null);
            ScreenshotHistoryEntry second = service.AddEntry(secondBmp, maxItems: 30, savedFilePath: externalSavedPath);

            Assert.Equal(2, changeEvents);
            Assert.NotEqual(first.Id, second.Id);

            var entries = service.GetEntries();
            Assert.Equal(2, entries.Count);
            Assert.Equal(second.Id, entries[0].Id);
            Assert.Equal(200, entries[0].PixelWidth);
            Assert.Equal(150, entries[0].PixelHeight);
            Assert.Equal(externalSavedPath, entries[0].SavedFilePath);

            Assert.Equal(first.Id, entries[1].Id);
            Assert.Equal(120, entries[1].PixelWidth);
            Assert.Equal(80, entries[1].PixelHeight);
            Assert.Null(entries[1].SavedFilePath);

            // Reload in a brand new service instance pointing to the same folder
            var reloaded = new ScreenshotHistoryService(historyDir);
            var reloadedEntries = reloaded.GetEntries();
            Assert.Equal(2, reloadedEntries.Count);
            Assert.Equal(second.Id, reloadedEntries[0].Id);
            Assert.Equal(first.Id, reloadedEntries[1].Id);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void AddEntry_AndEnforceLimit_PruneOldestEntriesAndDeletePngFilesFromDisk()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            string historyDir = Path.Combine(tempRoot, "history");
            var service = new ScreenshotHistoryService(historyDir);

            var added = Enumerable.Range(1, 5)
                .Select(i => service.AddEntry(CreateSolidBitmap(40 + i * 10, 30, Colors.DodgerBlue), maxItems: 3))
                .ToArray();

            var afterAdd = service.GetEntries();
            Assert.Equal(3, afterAdd.Count);
            Assert.Equal(new[] { added[4].Id, added[3].Id, added[2].Id }, afterAdd.Select(e => e.Id).ToArray());
            Assert.Equal(3, Directory.GetFiles(historyDir, "*.png").Length);

            // Lowering maxItems in settings must immediately prune excess oldest entries and files
            service.EnforceLimit(2);
            var afterPrune = service.GetEntries();
            Assert.Equal(2, afterPrune.Count);
            Assert.Equal(new[] { added[4].Id, added[3].Id }, afterPrune.Select(e => e.Id).ToArray());
            Assert.Equal(2, Directory.GetFiles(historyDir, "*.png").Length);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void LoadThumbnail_AndLoadFullImage_DoNotLockFilesOnDisk_AndAvoidUpscalingSmallBitmaps()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            string historyDir = Path.Combine(tempRoot, "history");
            var service = new ScreenshotHistoryService(historyDir);

            Color expectedGreen = Color.FromRgb(34, 197, 94);
            ScreenshotHistoryEntry largeEntry = service.AddEntry(CreateSolidBitmap(800, 400, expectedGreen), maxItems: 30);
            ScreenshotHistoryEntry tinyEntry = service.AddEntry(CreateSolidBitmap(48, 32, Colors.Coral), maxItems: 30);

            BitmapSource? largeThumb = service.LoadThumbnail(largeEntry, decodePixelWidth: 320);
            Assert.NotNull(largeThumb);
            Assert.True(largeThumb!.IsFrozen);
            Assert.Equal(320, largeThumb.PixelWidth);

            BitmapSource? tinyThumb = service.LoadThumbnail(tinyEntry, decodePixelWidth: 320);
            Assert.NotNull(tinyThumb);
            Assert.True(tinyThumb!.IsFrozen);
            Assert.Equal(48, tinyThumb.PixelWidth);

            BitmapSource? fullLarge = service.LoadFullImage(largeEntry);
            Assert.NotNull(fullLarge);
            Assert.True(fullLarge!.IsFrozen);
            Assert.Equal(800, fullLarge.PixelWidth);
            Assert.Equal(400, fullLarge.PixelHeight);
            Color actualPixel = ScreenCaptureService.GetPixelColor(fullLarge, 400, 200);
            Assert.Equal(expectedGreen.R, actualPixel.R);
            Assert.Equal(expectedGreen.G, actualPixel.G);
            Assert.Equal(expectedGreen.B, actualPixel.B);

            // Immediately delete files while BitmapSource instances are still alive in memory (proves zero file lock)
            Assert.True(service.RemoveEntry(largeEntry.Id));
            Assert.False(service.RemoveEntry("non-existent-id"));
            Assert.Single(service.GetEntries());
            Assert.Single(Directory.GetFiles(historyDir, "*.png"));

            service.ClearAll();
            Assert.Empty(service.GetEntries());
            Assert.Empty(Directory.GetFiles(historyDir, "*.png"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void GetEntries_RecoversGracefullyFromCorruptedJson_MissingPngs_AndPathTraversalFileName()
    {
        string tempRoot = CreateTempRoot();
        try
        {
            string historyDir = Path.Combine(tempRoot, "history");
            Directory.CreateDirectory(historyDir);

            // Place a file outside historyDir to verify path traversal cannot match or delete it
            string outsidePng = Path.Combine(tempRoot, "outside.png");
            File.WriteAllBytes(outsidePng, new byte[] { 1, 2, 3, 4 });

            string indexPath = Path.Combine(historyDir, "history.json");
            File.WriteAllText(indexPath, "{ broken json !!!");

            var corruptedService = new ScreenshotHistoryService(historyDir);
            Assert.Empty(corruptedService.GetEntries());

            // Now write JSON referencing missing file + path traversal attempt
            File.WriteAllText(indexPath, """
            [
              {
                "Id": "missing1",
                "CreatedAt": "2026-12-23T12:00:00",
                "ImageFileName": "missing.png",
                "PixelWidth": 100,
                "PixelHeight": 100
              },
              {
                "Id": "traversal1",
                "CreatedAt": "2026-12-23T12:01:00",
                "ImageFileName": "..\\outside.png",
                "PixelWidth": 100,
                "PixelHeight": 100
              }
            ]
            """);

            var sanitizedService = new ScreenshotHistoryService(historyDir);
            Assert.Empty(sanitizedService.GetEntries());
            Assert.True(File.Exists(outsidePng));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
