using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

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
        Rect work = SystemParameters.WorkArea;
        Left = work.Right - ActualWidth - 10;
        Top = work.Bottom - ActualHeight - 10;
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

        try
        {
            for (int remaining = total; remaining >= 1; remaining--)
            {
                SecondsText.Text = remaining.ToString();
                await Task.Delay(1000, ct);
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
