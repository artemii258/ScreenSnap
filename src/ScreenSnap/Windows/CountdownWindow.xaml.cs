using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using ScreenSnap.Native;

namespace ScreenSnap.Windows;

public partial class CountdownWindow : Window
{
    private CancellationTokenSource? _cts;
    private bool _cancelled;

    public bool AutoPosition { get; set; } = true;

    public CountdownWindow(int seconds = 3, string modeLabel = "Снимок области")
    {
        InitializeComponent();
        SecondsText.Text = Math.Max(1, seconds).ToString();
        ModeLabelText.Text = modeLabel;
        Loaded += OnLoaded;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Cancel();
            }
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AutoPosition) return;
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 140;
        if (NativeMethods.GetMonitorWorkAreaAndDpiAtCursor(out _, out RECT work, out double sx, out double sy) && sx > 0 && sy > 0)
        {
            Left = work.Right / sx - w - 10;
            Top = work.Bottom / sy - h - 10;
            return;
        }
        Rect fallback = SystemParameters.WorkArea;
        Left = fallback.Right - w - 10;
        Top = fallback.Bottom - h - 10;
    }

    public async Task<bool> RunCountdownAsync(int seconds, CancellationToken externalCt = default)
    {
        int total = Math.Max(1, seconds);
        _cancelled = false;
        _cts?.Dispose();
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        CancellationToken ct = _cts.Token;

        SecondsText.Text = total.ToString();
        Show();

        // Ignore an Escape key that was already held down before the countdown opened
        bool wasEscDown = (NativeMethods.GetAsyncKeyState(NativeConstants.VK_ESCAPE) & 0x8000) != 0;

        try
        {
            for (int remaining = total; remaining >= 1; remaining--)
            {
                SecondsText.Text = remaining.ToString();
                for (int step = 0; step < 20; step++)
                {
                    await Task.Delay(50, ct);
                    bool escDown = (NativeMethods.GetAsyncKeyState(NativeConstants.VK_ESCAPE) & 0x8000) != 0;
                    if (escDown && !wasEscDown)
                    {
                        Cancel();
                        return false;
                    }
                    wasEscDown = escDown;
                }
            }

            if (_cancelled || ct.IsCancellationRequested)
                return false;

            Hide();
            await Task.Delay(100, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            try { Close(); } catch { }
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void Cancel()
    {
        _cancelled = true;
        try { _cts?.Cancel(); } catch { }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Cancel();
}
