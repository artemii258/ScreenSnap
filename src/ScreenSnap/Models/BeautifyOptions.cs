using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace ScreenSnap.Models;

public sealed record BeautifyPreset(string Id, string Name, Color StartColor, Color EndColor)
{
    public static readonly IReadOnlyList<BeautifyPreset> Presets = new BeautifyPreset[]
    {
        new("frappe", "Frappé", Color.FromRgb(140, 170, 238), Color.FromRgb(186, 187, 241)),
        new("ocean", "Ocean", Color.FromRgb(56, 189, 248), Color.FromRgb(30, 102, 245)),
        new("sunset", "Sunset", Color.FromRgb(250, 179, 135), Color.FromRgb(243, 139, 168)),
        new("mint", "Everforest", Color.FromRgb(167, 192, 128), Color.FromRgb(131, 192, 146)),
        new("rose", "Rosé Pine", Color.FromRgb(234, 157, 52), Color.FromRgb(180, 99, 122)),
        new("slate", "Nord", Color.FromRgb(76, 86, 106), Color.FromRgb(46, 52, 64))
    };

    public static BeautifyPreset GetById(string? id) =>
        Presets.FirstOrDefault(p => p.Id == id) ?? Presets[0];
}

public sealed class BeautifyOptions
{
    public bool Enabled { get; set; }
    public int Padding { get; set; } = 32;
    public int CornerRadius { get; set; } = 14;
    public double ShadowOpacity { get; set; } = 0.35;
    public string PresetId { get; set; } = BeautifyPreset.Presets[0].Id;

    public BeautifyOptions Clone() => new()
    {
        Enabled = Enabled,
        Padding = Padding,
        CornerRadius = CornerRadius,
        ShadowOpacity = ShadowOpacity,
        PresetId = PresetId
    };
}
