using System;
using System.IO;
using System.Windows.Input;

namespace ScreenSnap.Models;

public sealed class AppSettings
{
    public HotkeyBinding RegionHotkey { get; set; } = new(Key.Snapshot);
    public HotkeyBinding WindowPickerHotkey { get; set; } = new(Key.W, ctrl: true, shift: true);
    public HotkeyBinding ActiveWindowHotkey { get; set; } = new(Key.Snapshot, alt: true);
    public HotkeyBinding FullScreenHotkey { get; set; } = new(Key.Snapshot, ctrl: true);
    public HotkeyBinding HistoryHotkey { get; set; } = new(Key.H, ctrl: true, shift: true);
    public HotkeyBinding RepeatRegionHotkey { get; set; } = new(Key.R, ctrl: true, shift: true);
    public HotkeyBinding ScrollingCaptureHotkey { get; set; } = new(Key.S, ctrl: true, shift: true);
    public HotkeyBinding DelayedCaptureHotkey { get; set; } = new(Key.None);

    public string SaveDirectory { get; set; } = GetDefaultSaveDirectory();
    public string FileNamePattern { get; set; } = "Screenshot_yyyy-MM-dd_HH-mm-ss";
    public SaveImageFormat ImageFormat { get; set; } = SaveImageFormat.Png;
    public int JpegQuality { get; set; } = 92;

    public AfterCaptureAction AfterRegionCapture { get; set; } = AfterCaptureAction.OpenEditor;
    public AfterCaptureAction AfterInstantCapture { get; set; } = AfterCaptureAction.OpenEditor;
    public AppTheme Theme { get; set; } = AppTheme.System;
    public bool FullScreenCapturesAllMonitors { get; set; } = false;
    public bool ShowNotifications { get; set; } = true;
    public bool CopyToClipboardAfterSave { get; set; } = false;
    public bool RunAtStartup { get; set; } = false;
    public bool EnableHistory { get; set; } = true;
    public int HistoryMaxItems { get; set; } = 30;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool AutoInstallUpdates { get; set; } = true;
    public DateTime LastUpdateCheckUtc { get; set; } = DateTime.MinValue;
    public string LastNotifiedUpdateVersion { get; set; } = string.Empty;
    public DateTime? LastUpdateToastUtc { get; set; }
    public DateTime? UpdateSnoozeUntilUtc { get; set; }
    public int UpdateRemindCount { get; set; }

    public int LastRegionX { get; set; }
    public int LastRegionY { get; set; }
    public int LastRegionWidth { get; set; }
    public int LastRegionHeight { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasLastRegion => LastRegionWidth >= 4 && LastRegionHeight >= 4;

    public int CaptureDelaySeconds { get; set; } = 0;
    public bool OcrStripLineBreaks { get; set; } = false;

    public static string GetDefaultSaveDirectory()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(pictures))
        {
            pictures = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }
        return Path.Combine(pictures, "ScreenSnap");
    }

    public AppSettings Clone() => new()
    {
        RegionHotkey = RegionHotkey.Clone(),
        WindowPickerHotkey = WindowPickerHotkey.Clone(),
        ActiveWindowHotkey = ActiveWindowHotkey.Clone(),
        FullScreenHotkey = FullScreenHotkey.Clone(),
        HistoryHotkey = HistoryHotkey.Clone(),
        RepeatRegionHotkey = RepeatRegionHotkey.Clone(),
        ScrollingCaptureHotkey = ScrollingCaptureHotkey.Clone(),
        DelayedCaptureHotkey = DelayedCaptureHotkey.Clone(),
        SaveDirectory = SaveDirectory,
        FileNamePattern = FileNamePattern,
        ImageFormat = ImageFormat,
        JpegQuality = JpegQuality,
        AfterRegionCapture = AfterRegionCapture,
        AfterInstantCapture = AfterInstantCapture,
        Theme = Theme,
        FullScreenCapturesAllMonitors = FullScreenCapturesAllMonitors,
        ShowNotifications = ShowNotifications,
        CopyToClipboardAfterSave = CopyToClipboardAfterSave,
        RunAtStartup = RunAtStartup,
        EnableHistory = EnableHistory,
        HistoryMaxItems = HistoryMaxItems,
        AutoCheckUpdates = AutoCheckUpdates,
        AutoInstallUpdates = AutoInstallUpdates,
        LastUpdateCheckUtc = LastUpdateCheckUtc,
        LastNotifiedUpdateVersion = LastNotifiedUpdateVersion,
        LastUpdateToastUtc = LastUpdateToastUtc,
        UpdateSnoozeUntilUtc = UpdateSnoozeUntilUtc,
        UpdateRemindCount = UpdateRemindCount,
        LastRegionX = LastRegionX,
        LastRegionY = LastRegionY,
        LastRegionWidth = LastRegionWidth,
        LastRegionHeight = LastRegionHeight,
        CaptureDelaySeconds = CaptureDelaySeconds,
        OcrStripLineBreaks = OcrStripLineBreaks
    };
}
