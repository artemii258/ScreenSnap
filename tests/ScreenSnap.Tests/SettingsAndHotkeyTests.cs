using System;
using System.IO;
using System.Windows.Input;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class SettingsAndHotkeyTests
{
    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ScreenSnapTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void HotkeyBinding_DisplayText_FormatsEmptySingleKeyAndAllModifiersInOrder()
    {
        Assert.Equal("Не назначено", new HotkeyBinding().DisplayText);
        Assert.True(new HotkeyBinding().IsEmpty);

        Assert.Equal("PrintScreen", new HotkeyBinding(Key.Snapshot).DisplayText);

        var combo = new HotkeyBinding(Key.S, ctrl: true, alt: true, shift: true, win: true);
        Assert.Equal("Ctrl + Alt + Shift + Win + S", combo.DisplayText);
    }

    [Theory]
    [InlineData(Key.D0, "0")]
    [InlineData(Key.D1, "1")]
    [InlineData(Key.D2, "2")]
    [InlineData(Key.D3, "3")]
    [InlineData(Key.D4, "4")]
    [InlineData(Key.D5, "5")]
    [InlineData(Key.D6, "6")]
    [InlineData(Key.D7, "7")]
    [InlineData(Key.D8, "8")]
    [InlineData(Key.D9, "9")]
    [InlineData(Key.OemMinus, "-")]
    [InlineData(Key.Return, "Enter")]
    [InlineData(Key.Escape, "Esc")]
    [InlineData(Key.Delete, "Del")]
    public void HotkeyBinding_FormatKeyName_MapsKnownKeys(Key key, string expected)
    {
        Assert.Equal(expected, HotkeyBinding.FormatKeyName(key));
    }

    [Fact]
    public void HotkeyBinding_NativeModifiers_IncludesNoRepeatAndSelectedFlags()
    {
        var empty = new HotkeyBinding();
        Assert.Equal(NativeConstants.MOD_NOREPEAT, empty.NativeModifiers);

        var ctrlShift = new HotkeyBinding(Key.W, ctrl: true, shift: true);
        Assert.Equal(
            NativeConstants.MOD_NOREPEAT | NativeConstants.MOD_CONTROL | NativeConstants.MOD_SHIFT,
            ctrlShift.NativeModifiers);

        var all = new HotkeyBinding(Key.A, ctrl: true, alt: true, shift: true, win: true);
        Assert.Equal(
            NativeConstants.MOD_NOREPEAT
            | NativeConstants.MOD_CONTROL
            | NativeConstants.MOD_ALT
            | NativeConstants.MOD_SHIFT
            | NativeConstants.MOD_WIN,
            all.NativeModifiers);
    }

    [Fact]
    public void HotkeyBinding_ConflictsWith_HandlesIdentityEmptyNullAndModifierDifference()
    {
        var a = new HotkeyBinding(Key.S, ctrl: true, shift: true);
        var same = new HotkeyBinding(Key.S, ctrl: true, shift: true);
        var diffModifier = new HotkeyBinding(Key.S, ctrl: true, alt: true);
        var empty1 = new HotkeyBinding();
        var empty2 = new HotkeyBinding();

        Assert.True(a.ConflictsWith(same));
        Assert.False(a.ConflictsWith(diffModifier));
        Assert.False(a.ConflictsWith(null));
        Assert.False(empty1.ConflictsWith(empty2));
        Assert.False(a.ConflictsWith(empty1));
    }

    [Theory]
    [InlineData(Key.LeftCtrl, true)]
    [InlineData(Key.RightCtrl, true)]
    [InlineData(Key.LeftAlt, true)]
    [InlineData(Key.RightAlt, true)]
    [InlineData(Key.LeftShift, true)]
    [InlineData(Key.RightShift, true)]
    [InlineData(Key.LWin, true)]
    [InlineData(Key.RWin, true)]
    [InlineData(Key.System, true)]
    [InlineData(Key.A, false)]
    [InlineData(Key.Snapshot, false)]
    [InlineData(Key.F1, false)]
    public void HotkeyBinding_IsModifierKey_ClassifiesKeysCorrectly(Key key, bool expected)
    {
        Assert.Equal(expected, HotkeyBinding.IsModifierKey(key));
    }

    [Fact]
    public void FormatFileName_HandlesDefaultBracesInvalidCharsEmptyFallbackAndExtensions()
    {
        var timestamp = new DateTime(2026, 3, 7, 9, 5, 12, 345);

        Assert.Equal(
            "Screenshot_2026-03-07_09-05-12.png",
            SettingsService.FormatFileName("Screenshot_yyyy-MM-dd_HH-mm-ss", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "2026-03-07_09-05-12-345.png",
            SettingsService.FormatFileName("{yyyy-MM-dd}_{HH-mm-ss-fff}", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Shot20260307.png",
            SettingsService.FormatFileName("Shot:yyyy*MM?dd", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Screenshot_2026-03-07_09-05-12.png",
            SettingsService.FormatFileName("   ", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Screenshot_2026-03-07_09-05-12.png",
            SettingsService.FormatFileName(":*?", timestamp, SaveImageFormat.Png));

        // Avoids doubling extension (case-insensitive)
        Assert.Equal(
            "Clip_2026.PNG",
            SettingsService.FormatFileName("Clip_yyyy.PNG", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Clip_2026.jpg",
            SettingsService.FormatFileName("Clip_yyyy.jpg", timestamp, SaveImageFormat.Jpeg));

        Assert.Equal(
            "Clip_2026.bmp",
            SettingsService.FormatFileName("Clip_yyyy.bmp", timestamp, SaveImageFormat.Bmp));

        // Switches extension by format
        Assert.Equal(
            "Clip_2026.jpg",
            SettingsService.FormatFileName("Clip_yyyy", timestamp, SaveImageFormat.Jpeg));

        Assert.Equal(
            "Clip_2026.bmp",
            SettingsService.FormatFileName("Clip_yyyy", timestamp, SaveImageFormat.Bmp));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsStringEnumsHotkeysAndClampsJpegQuality()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string settingsPath = Path.Combine(tempDir, "nested", "settings.json");
            var service = new SettingsService(settingsPath);

            var lowQualitySettings = new AppSettings
            {
                SaveDirectory = tempDir,
                FileNamePattern = "Snap_yyyyMMdd",
                ImageFormat = SaveImageFormat.Jpeg,
                JpegQuality = 10,
                AfterRegionCapture = AfterCaptureAction.SaveToFile,
                AfterInstantCapture = AfterCaptureAction.CopyToClipboard,
                RegionHotkey = new HotkeyBinding(Key.F9, ctrl: true, alt: true),
                FullScreenCapturesAllMonitors = true,
                ShowNotifications = false
            };

            service.Save(lowQualitySettings);

            string rawJson = File.ReadAllText(settingsPath);
            Assert.Contains("\"ImageFormat\": \"Jpeg\"", rawJson);
            Assert.Contains("\"AfterRegionCapture\": \"SaveToFile\"", rawJson);
            Assert.Contains("\"AfterInstantCapture\": \"CopyToClipboard\"", rawJson);

            AppSettings loadedLow = service.Load();
            Assert.Equal(50, loadedLow.JpegQuality);
            Assert.Equal(SaveImageFormat.Jpeg, loadedLow.ImageFormat);
            Assert.Equal(AfterCaptureAction.SaveToFile, loadedLow.AfterRegionCapture);
            Assert.Equal(AfterCaptureAction.CopyToClipboard, loadedLow.AfterInstantCapture);
            Assert.Equal(new HotkeyBinding(Key.F9, ctrl: true, alt: true), loadedLow.RegionHotkey);
            Assert.Equal("Snap_yyyyMMdd", loadedLow.FileNamePattern);
            Assert.True(loadedLow.FullScreenCapturesAllMonitors);
            Assert.False(loadedLow.ShowNotifications);

            loadedLow.JpegQuality = 150;
            service.Save(loadedLow);
            AppSettings loadedHigh = service.Load();
            Assert.Equal(100, loadedHigh.JpegQuality);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Load_CorruptedJson_FallsBackToDefaults()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string settingsPath = Path.Combine(tempDir, "settings.json");
            File.WriteAllText(settingsPath, "{ corrupted json !!!");

            var service = new SettingsService(settingsPath);
            AppSettings loaded = service.Load();

            Assert.Equal(SaveImageFormat.Png, loaded.ImageFormat);
            Assert.Equal(92, loaded.JpegQuality);
            Assert.Equal("Screenshot_yyyy-MM-dd_HH-mm-ss", loaded.FileNamePattern);
            Assert.Equal(new HotkeyBinding(Key.Snapshot), loaded.RegionHotkey);
            Assert.Equal(new HotkeyBinding(Key.W, ctrl: true, shift: true), loaded.WindowPickerHotkey);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void GetUniqueFilePath_AppendsIncrementalNumericSuffixOnCollisions()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            var timestamp = new DateTime(2026, 3, 7, 12, 30, 0);
            var settings = new AppSettings
            {
                SaveDirectory = tempDir,
                FileNamePattern = "Shot_yyyy-MM-dd",
                ImageFormat = SaveImageFormat.Png
            };

            string first = SettingsService.GetUniqueFilePath(settings, timestamp);
            Assert.Equal(Path.Combine(tempDir, "Shot_2026-03-07.png"), first);
            File.WriteAllBytes(first, Array.Empty<byte>());

            string second = SettingsService.GetUniqueFilePath(settings, timestamp);
            Assert.Equal(Path.Combine(tempDir, "Shot_2026-03-07_1.png"), second);
            File.WriteAllBytes(second, Array.Empty<byte>());

            string third = SettingsService.GetUniqueFilePath(settings, timestamp);
            Assert.Equal(Path.Combine(tempDir, "Shot_2026-03-07_2.png"), third);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FormatFileName_PreservesPlainWordsHandlesReservedNamesTrailingDotsAndJpegExtension()
    {
        var timestamp = new DateTime(2026, 3, 7, 9, 5, 12, 345);

        Assert.Equal(
            "Address_2026-03-07.png",
            SettingsService.FormatFileName("Address_yyyy-MM-dd", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Summary_09-05.png",
            SettingsService.FormatFileName("Summary_HH-mm", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Assets_Comment.png",
            SettingsService.FormatFileName("Assets_Comment", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Screenshot_2026-03-07_09-05-12.png",
            SettingsService.FormatFileName("...", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "_CON.png",
            SettingsService.FormatFileName("CON", timestamp, SaveImageFormat.Png));

        Assert.Equal(
            "Clip_2026.jpeg",
            SettingsService.FormatFileName("Clip_yyyy.jpeg", timestamp, SaveImageFormat.Jpeg));

        Assert.Equal(
            "Shot_2026.png",
            SettingsService.FormatFileName("Shot_yyyy.   ", timestamp, SaveImageFormat.Png));
    }
}
