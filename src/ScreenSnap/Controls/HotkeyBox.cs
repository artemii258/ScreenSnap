using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenSnap.Models;
using ScreenSnap.Services;

namespace ScreenSnap.Controls;

/// <summary>
/// Read-only textbox control that records a global hotkey combination.
/// Handles PrintScreen (often delivered on KeyUp by Windows), Backspace/Delete clear, and Escape cancel.
/// </summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty BindingProperty =
        DependencyProperty.Register(
            nameof(Binding),
            typeof(HotkeyBinding),
            typeof(HotkeyBox),
            new FrameworkPropertyMetadata(
                new HotkeyBinding(),
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnBindingPropertyChanged));

    private bool _isRecording;
    private HotkeyBinding? _backupBinding;
    private ModifierKeys _latchedModifiers;

    public event EventHandler<HotkeyBinding>? BindingChanged;

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsUndoEnabled = false;
        Cursor = Cursors.Hand;
        Text = Binding?.DisplayText ?? "Не назначено";

        GotKeyboardFocus += OnGotFocus;
        LostKeyboardFocus += OnLostFocus;
        PreviewKeyDown += OnPreviewKeyDown;
        PreviewKeyUp += OnPreviewKeyUp;
        PreviewMouseLeftButtonDown += OnPreviewMouseDown;
    }

    public HotkeyBinding Binding
    {
        get => (HotkeyBinding)GetValue(BindingProperty);
        set => SetValue(BindingProperty, value);
    }

    private static void OnBindingPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is HotkeyBox box)
        {
            var val = e.NewValue as HotkeyBinding;
            if (!box._isRecording)
            {
                box.Text = val?.DisplayText ?? "Не назначено";
            }
            box.BindingChanged?.Invoke(box, val ?? new HotkeyBinding());
        }
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocusWithin)
        {
            Focus();
            e.Handled = true;
        }
    }

    private void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _isRecording = true;
        _latchedModifiers = ModifierKeys.None;
        _backupBinding = Binding?.Clone() ?? new HotkeyBinding();
        Text = "Нажмите комбинацию…";
        Foreground = new SolidColorBrush(ThemeService.GetAccentColor());
    }

    private void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_isRecording)
        {
            _isRecording = false;
            ClearValue(ForegroundProperty);
            Text = Binding?.DisplayText ?? "Не назначено";
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isRecording) return;

        Key key = ExtractActualKey(e);
        if (key == Key.Tab)
        {
            // Let user Tab out cleanly without capturing Tab
            return;
        }

        e.Handled = true;

        if (key == Key.Escape)
        {
            var restored = _backupBinding ?? new HotkeyBinding();
            _isRecording = false;
            ClearValue(ForegroundProperty);
            Binding = restored;
            Text = restored.DisplayText;
            Keyboard.ClearFocus();
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        if (mods != ModifierKeys.None)
            _latchedModifiers |= mods;

        if ((key == Key.Back || key == Key.Delete) && mods == ModifierKeys.None)
        {
            var empty = new HotkeyBinding();
            ApplyCapturedBinding(empty);
            return;
        }

        if (HotkeyBinding.IsModifierKey(key) || key == Key.None)
            return;

        ApplyCapturedBinding(CreateBinding(key, mods));
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_isRecording) return;

        // Windows frequently sends PrintScreen only on KeyUp without a preceding KeyDown.
        // Combine current and latched modifiers so releasing Alt/Ctrl slightly before PrintScreen still works.
        Key key = ExtractActualKey(e);
        if (key == Key.Snapshot)
        {
            e.Handled = true;
            ModifierKeys effectiveMods = Keyboard.Modifiers | _latchedModifiers;
            ApplyCapturedBinding(CreateBinding(Key.Snapshot, effectiveMods));
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            _latchedModifiers = ModifierKeys.None;
        }
    }

    private void ApplyCapturedBinding(HotkeyBinding binding)
    {
        bool changed = !Equals(Binding, binding);
        _isRecording = false;
        _latchedModifiers = ModifierKeys.None;
        ClearValue(ForegroundProperty);
        Binding = binding;
        Text = binding.DisplayText;
        if (!changed)
        {
            BindingChanged?.Invoke(this, binding);
        }
        Keyboard.ClearFocus();
    }

    private static Key ExtractActualKey(KeyEventArgs e)
    {
        if (e.Key == Key.System) return e.SystemKey;
        if (e.Key == Key.ImeProcessed) return e.ImeProcessedKey;
        if (e.Key == Key.DeadCharProcessed) return e.DeadCharProcessedKey;
        return e.Key;
    }

    private static HotkeyBinding CreateBinding(Key key, ModifierKeys mods) => new(
        key,
        ctrl: mods.HasFlag(ModifierKeys.Control),
        alt: mods.HasFlag(ModifierKeys.Alt),
        shift: mods.HasFlag(ModifierKeys.Shift),
        win: mods.HasFlag(ModifierKeys.Windows));
}
