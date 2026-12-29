using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ScreenSnap.Models;

namespace ScreenSnap.Services;

public sealed partial class SettingsService
{
    private const string RegistryRunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunValueName = "ScreenSnap";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;

    public SettingsService(string? customSettingsPath = null)
    {
        _settingsFilePath = customSettingsPath ?? GetDefaultSettingsPath();
    }

    public static string GetDefaultSettingsPath()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "ScreenSnap", "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                string json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    NormalizeSettings(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted file
        }

        var defaults = new AppSettings();
        NormalizeSettings(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        NormalizeSettings(settings);

        string? dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(settings, JsonOptions);
        string tempPath = _settingsFilePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsFilePath, overwrite: true);
    }

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string FormatFileName(string pattern, DateTime timestamp, SaveImageFormat format)
    {
        string template = string.IsNullOrWhiteSpace(pattern)
            ? "Screenshot_yyyy-MM-dd_HH-mm-ss"
            : pattern.Trim();

        // Replace tokens inside explicit {braces} first, then standalone date-token runs outside braces
        string ExpandTokens(string s) => SingleTokenRegex().Replace(s, match => match.Value switch
        {
            "yyyy" => timestamp.ToString("yyyy", CultureInfo.InvariantCulture),
            "yy" => timestamp.ToString("yy", CultureInfo.InvariantCulture),
            "MM" => timestamp.ToString("MM", CultureInfo.InvariantCulture),
            "dd" => timestamp.ToString("dd", CultureInfo.InvariantCulture),
            "HH" => timestamp.ToString("HH", CultureInfo.InvariantCulture),
            "mm" => timestamp.ToString("mm", CultureInfo.InvariantCulture),
            "ss" => timestamp.ToString("ss", CultureInfo.InvariantCulture),
            "fff" => timestamp.ToString("fff", CultureInfo.InvariantCulture),
            _ => match.Value
        });

        string formatted = BraceOrTokenRunRegex().Replace(template, match =>
        {
            if (match.Groups["brace"].Success)
                return ExpandTokens(match.Groups["brace"].Value);
            return ExpandTokens(match.Value);
        });

        char[] invalidChars = Path.GetInvalidFileNameChars();
        string sanitized = new(formatted.Where(c => !invalidChars.Contains(c)).ToArray());
        sanitized = sanitized.Trim().TrimEnd('.', ' ');

        if (string.IsNullOrWhiteSpace(sanitized))
        {
            sanitized = $"Screenshot_{timestamp.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}";
        }

        string ext = GetExtension(format);
        bool hasMatchingExt = format switch
        {
            SaveImageFormat.Jpeg => sanitized.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                                    || sanitized.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase),
            _ => sanitized.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
        };

        string stem = hasMatchingExt ? Path.GetFileNameWithoutExtension(sanitized) : sanitized;
        stem = stem.TrimEnd('.', ' ');
        string baseSegment = stem.Split('.')[0].TrimEnd(' ');
        if (string.IsNullOrWhiteSpace(stem) || string.IsNullOrWhiteSpace(baseSegment))
        {
            sanitized = $"Screenshot_{timestamp.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}{ext}";
        }
        else
        {
            if (ReservedDeviceNames.Contains(baseSegment))
            {
                sanitized = "_" + sanitized;
            }
            if (!hasMatchingExt)
            {
                sanitized = sanitized.TrimEnd('.', ' ') + ext;
            }
        }

        return sanitized;
    }

    public static string GetExtension(SaveImageFormat format) => format switch
    {
        SaveImageFormat.Jpeg => ".jpg",
        SaveImageFormat.Bmp => ".bmp",
        SaveImageFormat.WebP => ".webp",
        _ => ".png"
    };

    public static string GetUniqueFilePath(AppSettings settings, DateTime? timestamp = null)
    {
        string dir = string.IsNullOrWhiteSpace(settings.SaveDirectory)
            ? AppSettings.GetDefaultSaveDirectory()
            : settings.SaveDirectory;

        Directory.CreateDirectory(dir);

        string fileName = FormatFileName(settings.FileNamePattern, timestamp ?? DateTime.Now, settings.ImageFormat);
        string fullPath = Path.Combine(dir, fileName);
        if (!File.Exists(fullPath))
            return fullPath;

        string nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        int counter = 1;
        while (true)
        {
            string candidate = Path.Combine(dir, $"{nameWithoutExt}_{counter}{ext}");
            if (!File.Exists(candidate))
                return candidate;
            counter++;
        }
    }

    public static void ApplyRunAtStartup(bool enable)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryRunPath, writable: true);
            if (key is null) return;

            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(AppRunValueName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(AppRunValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission errors gracefully
        }
    }

    public static bool IsRunAtStartupEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RegistryRunPath, writable: false);
            return key?.GetValue(AppRunValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    private static void NormalizeSettings(AppSettings settings)
    {
        settings.RegionHotkey ??= new HotkeyBinding(System.Windows.Input.Key.Snapshot);
        settings.WindowPickerHotkey ??= new HotkeyBinding(System.Windows.Input.Key.W, ctrl: true, shift: true);
        settings.ActiveWindowHotkey ??= new HotkeyBinding(System.Windows.Input.Key.Snapshot, alt: true);
        settings.FullScreenHotkey ??= new HotkeyBinding(System.Windows.Input.Key.Snapshot, ctrl: true);
        settings.HistoryHotkey ??= new HotkeyBinding(System.Windows.Input.Key.H, ctrl: true, shift: true);
        settings.RepeatRegionHotkey ??= new HotkeyBinding(System.Windows.Input.Key.R, ctrl: true, shift: true);
        settings.ScrollingCaptureHotkey ??= new HotkeyBinding(System.Windows.Input.Key.S, ctrl: true, shift: true);
        settings.DelayedCaptureHotkey ??= new HotkeyBinding(System.Windows.Input.Key.None);
        settings.CaptureDelaySeconds = settings.CaptureDelaySeconds is 0 or 3 or 5 or 10
            ? settings.CaptureDelaySeconds
            : 0;

        if (string.IsNullOrWhiteSpace(settings.SaveDirectory))
            settings.SaveDirectory = AppSettings.GetDefaultSaveDirectory();

        if (string.IsNullOrWhiteSpace(settings.FileNamePattern))
            settings.FileNamePattern = "Screenshot_yyyy-MM-dd_HH-mm-ss";

        settings.JpegQuality = Math.Clamp(settings.JpegQuality, 50, 100);
        settings.HistoryMaxItems = settings.HistoryMaxItems <= 0
            ? ScreenshotHistoryService.DefaultMaxItems
            : Math.Clamp(settings.HistoryMaxItems, 1, ScreenshotHistoryService.MaxAllowedItems);
    }

    [GeneratedRegex(@"\{(?<brace>[^}]+)\}|(?<![A-Za-z])(?:yyyy|yy|MM|dd|HH|mm|ss|fff)+(?![A-Za-z])", RegexOptions.Compiled)]
    private static partial Regex BraceOrTokenRunRegex();

    [GeneratedRegex(@"yyyy|yy|MM|dd|HH|mm|ss|fff", RegexOptions.Compiled)]
    private static partial Regex SingleTokenRegex();
}
