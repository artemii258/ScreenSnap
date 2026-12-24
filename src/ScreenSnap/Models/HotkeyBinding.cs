using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Windows.Input;
using ScreenSnap.Native;

namespace ScreenSnap.Models;

public sealed class HotkeyBinding : IEquatable<HotkeyBinding>
{
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }
    public bool Win { get; set; }
    public Key Key { get; set; } = Key.None;

    public HotkeyBinding()
    {
    }

    public HotkeyBinding(Key key, bool ctrl = false, bool alt = false, bool shift = false, bool win = false)
    {
        Key = key;
        Ctrl = ctrl;
        Alt = alt;
        Shift = shift;
        Win = win;
    }

    [JsonIgnore]
    public bool IsEmpty => Key == Key.None;

    [JsonIgnore]
    public uint NativeModifiers
    {
        get
        {
            uint mods = NativeConstants.MOD_NOREPEAT;
            if (Ctrl) mods |= NativeConstants.MOD_CONTROL;
            if (Alt) mods |= NativeConstants.MOD_ALT;
            if (Shift) mods |= NativeConstants.MOD_SHIFT;
            if (Win) mods |= NativeConstants.MOD_WIN;
            return mods;
        }
    }

    [JsonIgnore]
    public uint VirtualKey => Key == Key.None ? 0u : (uint)KeyInterop.VirtualKeyFromKey(Key);

    [JsonIgnore]
    public string DisplayText
    {
        get
        {
            if (IsEmpty) return "Не назначено";

            var parts = new List<string>(5);
            if (Ctrl) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Win) parts.Add("Win");
            parts.Add(FormatKeyName(Key));
            return string.Join(" + ", parts);
        }
    }

    public HotkeyBinding Clone() => new(Key, Ctrl, Alt, Shift, Win);

    public bool ConflictsWith(HotkeyBinding? other)
    {
        if (other is null || IsEmpty || other.IsEmpty) return false;
        return Equals(other);
    }

    public bool Equals(HotkeyBinding? other)
    {
        if (other is null) return false;
        return Key == other.Key
            && Ctrl == other.Ctrl
            && Alt == other.Alt
            && Shift == other.Shift
            && Win == other.Win;
    }

    public override bool Equals(object? obj) => Equals(obj as HotkeyBinding);

    public override int GetHashCode() => HashCode.Combine(Key, Ctrl, Alt, Shift, Win);

    public override string ToString() => DisplayText;

    public static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System;

    public static string FormatKeyName(Key key) => key switch
    {
        Key.Snapshot => "PrintScreen",
        Key.OemTilde => "`",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemQuestion => "/",
        Key.D0 => "0",
        Key.D1 => "1",
        Key.D2 => "2",
        Key.D3 => "3",
        Key.D4 => "4",
        Key.D5 => "5",
        Key.D6 => "6",
        Key.D7 => "7",
        Key.D8 => "8",
        Key.D9 => "9",
        Key.Return => "Enter",
        Key.Escape => "Esc",
        Key.Back => "Backspace",
        Key.Delete => "Del",
        Key.Insert => "Ins",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        _ => key.ToString()
    };
}
