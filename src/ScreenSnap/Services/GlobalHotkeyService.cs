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

    private readonly HwndSource _hwndSource;
    private readonly Dictionary<int, CaptureMode> _registeredCaptureIds = new();
    private bool _historyHotkeyRegistered;
    private bool _disposed;

    public event EventHandler<CaptureMode>? HotkeyPressed;
    public event EventHandler? HistoryHotkeyPressed;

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
        TryRegisterHistory(settings.HistoryHotkey, failures);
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

        if (_historyHotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, HistoryHotkeyId);
            _historyHotkeyRegistered = false;
        }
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

    private void TryRegisterHistory(HotkeyBinding binding, List<HotkeyRegistrationFailure> failures)
    {
        if (_disposed || _hwndSource.IsDisposed || _hwndSource.Handle == IntPtr.Zero)
            return;

        if (binding is null || binding.IsEmpty)
            return;

        uint vk = binding.VirtualKey;
        if (vk == 0)
            return;

        bool ok = NativeMethods.RegisterHotKey(_hwndSource.Handle, HistoryHotkeyId, binding.NativeModifiers, vk);
        if (ok)
        {
            _historyHotkeyRegistered = true;
        }
        else
        {
            failures.Add(new HotkeyRegistrationFailure("История скриншотов", binding));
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
            else if (id == HistoryHotkeyId && _historyHotkeyRegistered)
            {
                handled = true;
                HistoryHotkeyPressed?.Invoke(this, EventArgs.Empty);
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
