using System;
using System.Collections.Generic;
using System.Windows.Interop;
using ScreenSnap.Models;
using ScreenSnap.Native;

namespace ScreenSnap.Services;

public sealed record HotkeyRegistrationFailure(string ActionName, HotkeyBinding Binding);

public sealed class GlobalHotkeyService : IDisposable
{
    private const int HistoryHotkeyId = 5;
    private const int RepeatRegionHotkeyId = 6;
    private const int DelayedCaptureHotkeyId = 8;

    private readonly HwndSource _hwndSource;
    private readonly Dictionary<int, CaptureMode> _registeredCaptureIds = new();
    private readonly HashSet<int> _registeredActionIds = new();
    private bool _disposed;

    public event EventHandler<CaptureMode>? HotkeyPressed;
    public event EventHandler? HistoryHotkeyPressed;
    public event EventHandler? RepeatRegionHotkeyPressed;
    public event EventHandler? DelayedCaptureHotkeyPressed;

    public GlobalHotkeyService()
    {
        var parameters = new HwndSourceParameters("ScreenSnapHotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = NativeConstants.HWND_MESSAGE
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public IReadOnlyList<HotkeyRegistrationFailure> RegisterFromSettings(AppSettings settings)
    {
        if (_disposed || _hwndSource.IsDisposed || _hwndSource.Handle == IntPtr.Zero)
            return Array.Empty<HotkeyRegistrationFailure>();

        UnregisterAll();

        var failures = new List<HotkeyRegistrationFailure>();
        TryRegisterCapture(1, "Снимок области", CaptureMode.Region, settings.RegionHotkey, failures);
        TryRegisterCapture(2, "Выбор окна", CaptureMode.WindowPicker, settings.WindowPickerHotkey, failures);
        TryRegisterCapture(3, "Активное окно", CaptureMode.ActiveWindow, settings.ActiveWindowHotkey, failures);
        TryRegisterCapture(4, "Весь экран", CaptureMode.FullScreen, settings.FullScreenHotkey, failures);
        TryRegisterAction(HistoryHotkeyId, "История скриншотов", settings.HistoryHotkey, failures);
        TryRegisterAction(RepeatRegionHotkeyId, "Повторить область", settings.RepeatRegionHotkey, failures);
        TryRegisterCapture(7, "Скриншот с прокруткой", CaptureMode.Scrolling, settings.ScrollingCaptureHotkey, failures);
        TryRegisterAction(DelayedCaptureHotkeyId, "Отложенный снимок", settings.DelayedCaptureHotkey, failures);
        return failures;
    }

    public void UnregisterAll()
    {
        if (_disposed || _hwndSource.IsDisposed || _hwndSource.Handle == IntPtr.Zero) return;

        foreach (int id in _registeredCaptureIds.Keys)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
        }
        _registeredCaptureIds.Clear();

        foreach (int id in _registeredActionIds)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
        }
        _registeredActionIds.Clear();
    }

    private void TryRegisterCapture(
        int id,
        string actionName,
        CaptureMode mode,
        HotkeyBinding binding,
        List<HotkeyRegistrationFailure> failures)
    {
        if (_disposed || _hwndSource.IsDisposed || _hwndSource.Handle == IntPtr.Zero)
            return;

        if (binding.IsEmpty)
            return;

        uint vk = binding.VirtualKey;
        if (vk == 0)
            return;

        bool ok = NativeMethods.RegisterHotKey(_hwndSource.Handle, id, binding.NativeModifiers, vk);
        if (ok)
        {
            _registeredCaptureIds[id] = mode;
        }
        else
        {
            failures.Add(new HotkeyRegistrationFailure(actionName, binding));
        }
    }

    private void TryRegisterAction(int id, string actionName, HotkeyBinding? binding, List<HotkeyRegistrationFailure> failures)
    {
        if (_disposed || _hwndSource.IsDisposed || _hwndSource.Handle == IntPtr.Zero)
            return;

        if (binding is null || binding.IsEmpty)
            return;

        uint vk = binding.VirtualKey;
        if (vk == 0)
            return;

        bool ok = NativeMethods.RegisterHotKey(_hwndSource.Handle, id, binding.NativeModifiers, vk);
        if (ok)
        {
            _registeredActionIds.Add(id);
        }
        else
        {
            failures.Add(new HotkeyRegistrationFailure(actionName, binding));
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeConstants.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (_registeredCaptureIds.TryGetValue(id, out CaptureMode mode))
            {
                handled = true;
                HotkeyPressed?.Invoke(this, mode);
            }
            else if (_registeredActionIds.Contains(id))
            {
                handled = true;
                switch (id)
                {
                    case HistoryHotkeyId:
                        HistoryHotkeyPressed?.Invoke(this, EventArgs.Empty);
                        break;
                    case RepeatRegionHotkeyId:
                        RepeatRegionHotkeyPressed?.Invoke(this, EventArgs.Empty);
                        break;
                    case DelayedCaptureHotkeyId:
                        DelayedCaptureHotkeyPressed?.Invoke(this, EventArgs.Empty);
                        break;
                }
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        _hwndSource.RemoveHook(WndProc);
        _hwndSource.Dispose();
    }
}
