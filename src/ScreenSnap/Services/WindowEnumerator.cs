using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ScreenSnap.Native;

namespace ScreenSnap.Services;

public sealed class WindowEnumerator
{
    private static readonly HashSet<string> ExcludedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Windows.UI.Core.CoreWindow",
        "EdgeUiInputTopWndClass",
        "NativeHWNDHost",
        "Shell_SecondaryTrayWnd",
        "ForegroundStaging",
        "MultitaskingViewFrame",
        "ApplicationManager_ImmersiveShellWindow"
    };

    public IReadOnlyList<WindowInfo> GetVisibleWindows(IntPtr? excludeHandle = null)
    {
        var result = new List<WindowInfo>();
        uint currentPid = (uint)Environment.ProcessId;
        IntPtr shellWindow = NativeMethods.GetShellWindow();
        IntPtr desktopWindow = NativeMethods.GetDesktopWindow();
        RECT virtualBounds = NativeMethods.GetVirtualScreenRect();

        NativeMethods.EnumWindows((hWnd, _) =>
        {
            if (hWnd == IntPtr.Zero || hWnd == shellWindow || hWnd == desktopWindow || hWnd == excludeHandle)
                return true;

            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd))
                return true;

            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid == currentPid)
                return true;

            if (IsWindowCloaked(hWnd))
                return true;

            long exStyle = NativeMethods.GetWindowLongPtr(hWnd, NativeConstants.GWL_EXSTYLE);
            if ((exStyle & NativeConstants.WS_EX_TRANSPARENT) != 0)
                return true;

            string className = NativeMethods.GetWindowClassText(hWnd);
            if (ExcludedClassNames.Contains(className))
                return true;

            string title = NativeMethods.GetWindowTitleText(hWnd);
            if ((exStyle & NativeConstants.WS_EX_TOOLWINDOW) != 0 && string.IsNullOrWhiteSpace(title))
                return true;

            if (!TryGetAccurateWindowBounds(hWnd, out RECT bounds))
                return true;

            RECT clipped = bounds.Intersect(virtualBounds);
            if (clipped.Width < 16 || clipped.Height < 16)
                return true;

            result.Add(new WindowInfo(hWnd, title, className, clipped, pid));
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public static WindowInfo? FindWindowAtPoint(IReadOnlyList<WindowInfo> windows, int physicalX, int physicalY)
    {
        for (int i = 0; i < windows.Count; i++)
        {
            if (windows[i].Bounds.Contains(physicalX, physicalY))
                return windows[i];
        }
        return null;
    }

    public static bool TryGetActiveWindowBounds(out RECT bounds)
    {
        bounds = default;
        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || NativeMethods.IsIconic(hwnd))
            return false;

        if (!TryGetAccurateWindowBounds(hwnd, out RECT raw))
            return false;

        RECT virtualBounds = NativeMethods.GetVirtualScreenRect();
        bounds = raw.Intersect(virtualBounds);
        return !bounds.IsEmpty;
    }

    public static bool TryGetAccurateWindowBounds(IntPtr hWnd, out RECT bounds)
    {
        int hr = NativeMethods.DwmGetWindowAttribute(
            hWnd,
            NativeConstants.DWMWA_EXTENDED_FRAME_BOUNDS,
            out bounds,
            Marshal.SizeOf<RECT>());

        if (hr == 0 && !bounds.IsEmpty)
            return true;

        return NativeMethods.GetWindowRect(hWnd, out bounds) && !bounds.IsEmpty;
    }

    private static bool IsWindowCloaked(IntPtr hWnd)
    {
        int hr = NativeMethods.DwmGetWindowAttribute(
            hWnd,
            NativeConstants.DWMWA_CLOAKED,
            out int cloaked,
            sizeof(int));

        return hr == 0 && cloaked != 0;
    }
}
