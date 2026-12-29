using System;
using System.Windows;
using System.Windows.Interop;
using ScreenSnap.Native;

namespace ScreenSnap.Windows;

public partial class ScrollingCaptureControlWindow : Window
{
    public event EventHandler? DoneRequested;
    public event EventHandler? CancelRequested;

    public bool AutoPosition { get; set; } = true;
    public RECT TargetRegion { get; set; }

    public ScrollingCaptureControlWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => NativeMethods.ExcludeFromCapture(this);
        Loaded += OnLoaded;
    }

    public bool ContainsPhysicalPoint(POINT pt)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        return hwnd != IntPtr.Zero
               && NativeMethods.GetWindowRect(hwnd, out RECT rect)
               && rect.Contains(pt.X, pt.Y);
    }

    public void UpdateProgress(int frames, int totalHeight)
    {
        StatusText.Text = $"Прокрутка… Кадров: {frames} · {totalHeight} пикс.";
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AutoPosition) return;
        RECT work;
        double sx;
        double sy;
        if (!TargetRegion.IsEmpty)
        {
            NativeMethods.GetMonitorWorkAreaAndDpiForRect(TargetRegion, out work, out sx, out sy);
        }
        else
        {
            NativeMethods.GetMonitorWorkAreaAndDpiAtCursor(out _, out work, out sx, out sy);
        }
        if (sx <= 0) sx = 1.0;
        if (sy <= 0) sy = 1.0;

        double w = ActualWidth > 0 ? ActualWidth : 280;
        double h = ActualHeight > 0 ? ActualHeight : 54;
        double workLeft = work.Left / sx;
        double workTop = work.Top / sy;
        double workRight = work.Right / sx;
        double workBottom = work.Bottom / sy;

        if (!TargetRegion.IsEmpty)
        {
            double regLeft = TargetRegion.Left / sx;
            double regTop = TargetRegion.Top / sy;
            double regBottom = TargetRegion.Bottom / sy;
            double left = Math.Clamp(regLeft, workLeft + 8, Math.Max(workLeft + 8, workRight - w - 8));
            double top = regBottom + 8 + h <= workBottom
                ? regBottom + 8
                : (regTop - h - 8 >= workTop ? regTop - h - 8 : workBottom - h - 10);
            Left = left;
            Top = top;
        }
        else
        {
            Left = workRight - w - 10;
            Top = workBottom - h - 10;
        }
    }

    private void OnDoneClick(object sender, RoutedEventArgs e) => DoneRequested?.Invoke(this, EventArgs.Empty);
    private void OnCancelClick(object sender, RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);
}
