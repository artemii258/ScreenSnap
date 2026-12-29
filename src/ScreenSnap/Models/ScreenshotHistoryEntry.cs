using System;
using System.IO;

namespace ScreenSnap.Models;

public sealed class ScreenshotHistoryEntry
{
    public string Id { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string ImageFileName { get; set; } = string.Empty;
    public int PixelWidth { get; set; }
    public int PixelHeight { get; set; }
    public string? SavedFilePath { get; set; }
    public string? DisplayName { get; set; }

    public bool HasExistingSavedFile =>
        !string.IsNullOrWhiteSpace(SavedFilePath) && File.Exists(SavedFilePath);

    public ScreenshotHistoryEntry Clone() => new()
    {
        Id = Id,
        CreatedAt = CreatedAt,
        ImageFileName = ImageFileName,
        PixelWidth = PixelWidth,
        PixelHeight = PixelHeight,
        SavedFilePath = SavedFilePath,
        DisplayName = DisplayName
    };
}
