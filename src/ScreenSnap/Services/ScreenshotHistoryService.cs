using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;

namespace ScreenSnap.Services;

public sealed class ScreenshotHistoryService
{
    public const int DefaultMaxItems = 30;
    public const int MaxAllowedItems = 500;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly object _sync = new();
    private readonly string _historyDirectory;
    private readonly string _indexFilePath;
    private readonly List<ScreenshotHistoryEntry> _entries;

    public event EventHandler? HistoryChanged;

    public string HistoryDirectory => _historyDirectory;

    public ScreenshotHistoryService(string? customHistoryDirectory = null)
    {
        _historyDirectory = string.IsNullOrWhiteSpace(customHistoryDirectory)
            ? GetDefaultHistoryDirectory()
            : customHistoryDirectory;
        _indexFilePath = Path.Combine(_historyDirectory, "history.json");
        _entries = LoadIndexFromDisk();
    }

    public static string GetDefaultHistoryDirectory()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "ScreenSnap", "history");
    }

    public IReadOnlyList<ScreenshotHistoryEntry> GetEntries()
    {
        lock (_sync)
        {
            return _entries.Select(e => e.Clone()).ToList();
        }
    }

    public ScreenshotHistoryEntry? RecordIfEnabled(BitmapSource image, AppSettings settings, string? savedFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.EnableHistory)
            return null;

        int limit = NormalizeLimit(settings.HistoryMaxItems);
        return AddEntry(image, limit, savedFilePath);
    }

    public ScreenshotHistoryEntry AddEntry(BitmapSource image, int maxItems = DefaultMaxItems, string? savedFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(image);

        int limit = NormalizeLimit(maxItems);
        DateTime now = DateTime.Now;
        string id = Guid.NewGuid().ToString("N");
        string timestampPart = now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        string fileName = $"{timestampPart}_{id[..8]}.png";

        Directory.CreateDirectory(_historyDirectory);
        string finalImagePath = Path.Combine(_historyDirectory, fileName);
        string tempImagePath = finalImagePath + ".tmp";

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var fs = new FileStream(tempImagePath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            encoder.Save(fs);
        }
        File.Move(tempImagePath, finalImagePath, overwrite: true);

        var entry = new ScreenshotHistoryEntry
        {
            Id = id,
            CreatedAt = now,
            ImageFileName = fileName,
            PixelWidth = image.PixelWidth,
            PixelHeight = image.PixelHeight,
            SavedFilePath = string.IsNullOrWhiteSpace(savedFilePath) ? null : savedFilePath
        };

        ScreenshotHistoryEntry result;
        lock (_sync)
        {
            _entries.Insert(0, entry);
            PruneExcessLocked(limit);
            SaveIndexLocked();
            result = entry.Clone();
        }

        HistoryChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public void EnforceLimit(int maxItems)
    {
        int limit = NormalizeLimit(maxItems);
        bool changed = false;

        lock (_sync)
        {
            if (_entries.Count > limit)
            {
                PruneExcessLocked(limit);
                SaveIndexLocked();
                changed = true;
            }
        }

        if (changed)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public BitmapSource? LoadThumbnail(ScreenshotHistoryEntry entry, int decodePixelWidth = 320)
    {
        if (entry is null || !IsSafeFileName(entry.ImageFileName))
            return null;

        int targetWidth = decodePixelWidth > 0 && (entry.PixelWidth <= 0 || entry.PixelWidth > decodePixelWidth)
            ? decodePixelWidth
            : 0;

        BitmapSource? loaded = LoadBitmapUnlocked(entry.ImageFileName, targetWidth, entry.PixelWidth);
        return loaded;
    }

    public BitmapSource? LoadFullImage(ScreenshotHistoryEntry entry)
    {
        if (entry is null || !IsSafeFileName(entry.ImageFileName))
            return null;

        return LoadBitmapUnlocked(entry.ImageFileName, decodePixelWidth: 0, knownPixelWidth: entry.PixelWidth);
    }

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public bool RenameEntry(string id, string newName, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(id))
        {
            errorMessage = "Некорректная запись.";
            return false;
        }

        const int MaxDisplayNameLength = 120;
        string trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            errorMessage = "Введите непустое название.";
            return false;
        }

        if (trimmed.Length > MaxDisplayNameLength)
        {
            errorMessage = $"Название не должно превышать {MaxDisplayNameLength} символов.";
            return false;
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        if (trimmed.IndexOfAny(invalidChars) >= 0)
        {
            errorMessage = "Название содержит недопустимые символы Windows.";
            return false;
        }

        string stem = trimmed.TrimEnd('.', ' ');
        string baseSegment = stem.Split('.')[0].TrimEnd(' ');
        if (string.IsNullOrWhiteSpace(stem) || string.IsNullOrWhiteSpace(baseSegment) || ReservedDeviceNames.Contains(baseSegment))
        {
            errorMessage = "Это имя зарезервировано системой Windows.";
            return false;
        }

        bool changed = false;
        lock (_sync)
        {
            int idx = _entries.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (idx < 0)
            {
                errorMessage = "Запись не найдена.";
                return false;
            }

            ScreenshotHistoryEntry target = _entries[idx];
            if (target.HasExistingSavedFile)
            {
                string oldPath = target.SavedFilePath!;
                string dir = Path.GetDirectoryName(oldPath) ?? string.Empty;
                string ext = Path.GetExtension(oldPath);
                string newFileName = stem.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                    ? stem
                    : stem + ext;
                string newPath = Path.Combine(dir, newFileName);

                if (newPath.Length > 240)
                {
                    errorMessage = "Полный путь к файлу слишком длинный (максимум 240 символов).";
                    return false;
                }

                if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(newPath))
                    {
                        errorMessage = $"Файл «{newFileName}» уже существует в этой папке.";
                        return false;
                    }
                    try
                    {
                        File.Move(oldPath, newPath);
                        target.SavedFilePath = newPath;
                    }
                    catch (Exception ex)
                    {
                        errorMessage = "Не удалось переименовать файл: " + ex.Message;
                        return false;
                    }
                }
                else if (!string.Equals(oldPath, newPath, StringComparison.Ordinal))
                {
                    string tempPath = oldPath + "." + Guid.NewGuid().ToString("N")[..8] + ".renaming.tmp";
                    bool movedToTemp = false;
                    try
                    {
                        File.Move(oldPath, tempPath);
                        movedToTemp = true;
                        File.Move(tempPath, newPath);
                        target.SavedFilePath = newPath;
                    }
                    catch (Exception ex)
                    {
                        if (movedToTemp && File.Exists(tempPath) && !File.Exists(oldPath))
                        {
                            try { File.Move(tempPath, oldPath); } catch { }
                        }
                        errorMessage = "Не удалось переименовать файл: " + ex.Message;
                        return false;
                    }
                }
            }

            target.DisplayName = stem;
            SaveIndexLocked();
            changed = true;
        }

        if (changed)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    public bool RemoveEntry(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        bool removed = false;
        lock (_sync)
        {
            int idx = _entries.FindIndex(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (idx >= 0)
            {
                ScreenshotHistoryEntry target = _entries[idx];
                _entries.RemoveAt(idx);
                TryDeleteImageFile(target.ImageFileName);
                SaveIndexLocked();
                removed = true;
            }
        }

        if (removed)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
        return removed;
    }

    public void ClearAll()
    {
        bool hadAny;
        lock (_sync)
        {
            hadAny = _entries.Count > 0;
            foreach (ScreenshotHistoryEntry entry in _entries)
            {
                TryDeleteImageFile(entry.ImageFileName);
            }
            _entries.Clear();

            if (Directory.Exists(_historyDirectory))
            {
                foreach (string png in Directory.GetFiles(_historyDirectory, "*.png"))
                {
                    try { File.Delete(png); hadAny = true; } catch { }
                }
                foreach (string tmp in Directory.GetFiles(_historyDirectory, "*.tmp"))
                {
                    try { File.Delete(tmp); } catch { }
                }
                SaveIndexLocked();
            }
        }

        if (hadAny)
        {
            HistoryChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private BitmapSource? LoadBitmapUnlocked(string fileName, int decodePixelWidth, int knownPixelWidth)
    {
        try
        {
            string fullPath = Path.Combine(_historyDirectory, fileName);
            if (!File.Exists(fullPath))
                return null;

            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            if (decodePixelWidth > 0 && knownPixelWidth > decodePixelWidth)
            {
                bmp.DecodePixelWidth = decodePixelWidth;
            }
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();

            if (decodePixelWidth > 0 && knownPixelWidth <= 0 && bmp.PixelWidth > decodePixelWidth)
            {
                double scale = (double)decodePixelWidth / bmp.PixelWidth;
                var scaled = new TransformedBitmap(bmp, new ScaleTransform(scale, scale));
                scaled.Freeze();
                return scaled;
            }

            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private List<ScreenshotHistoryEntry> LoadIndexFromDisk()
    {
        try
        {
            if (!File.Exists(_indexFilePath))
                return new List<ScreenshotHistoryEntry>();

            string json = File.ReadAllText(_indexFilePath);
            List<ScreenshotHistoryEntry>? raw = JsonSerializer.Deserialize<List<ScreenshotHistoryEntry>>(json, JsonOptions);
            if (raw is null)
                return new List<ScreenshotHistoryEntry>();

            var valid = new List<ScreenshotHistoryEntry>(raw.Count);
            foreach (ScreenshotHistoryEntry item in raw)
            {
                if (item is null || string.IsNullOrWhiteSpace(item.Id) || !IsSafeFileName(item.ImageFileName))
                    continue;

                string imagePath = Path.Combine(_historyDirectory, item.ImageFileName);
                if (!File.Exists(imagePath))
                    continue;

                valid.Add(item);
            }
            return valid;
        }
        catch
        {
            return new List<ScreenshotHistoryEntry>();
        }
    }

    private void SaveIndexLocked()
    {
        try
        {
            Directory.CreateDirectory(_historyDirectory);
            string json = JsonSerializer.Serialize(_entries, JsonOptions);
            string tempPath = _indexFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _indexFilePath, overwrite: true);
        }
        catch
        {
            // Ignore transient disk write failures safely
        }
    }

    private void PruneExcessLocked(int limit)
    {
        while (_entries.Count > limit)
        {
            int lastIdx = _entries.Count - 1;
            ScreenshotHistoryEntry oldest = _entries[lastIdx];
            _entries.RemoveAt(lastIdx);
            TryDeleteImageFile(oldest.ImageFileName);
        }
    }

    private void TryDeleteImageFile(string fileName)
    {
        if (!IsSafeFileName(fileName))
            return;

        try
        {
            string fullPath = Path.Combine(_historyDirectory, fileName);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch
        {
            // Ignore transient file deletion errors
        }
    }

    private static int NormalizeLimit(int maxItems) =>
        maxItems <= 0 ? DefaultMaxItems : Math.Clamp(maxItems, 1, MaxAllowedItems);

    private static bool IsSafeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        if (!string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal))
            return false;

        return fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }
}
