using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ScreenSnap.Windows;

public enum ToastKind
{
    Info,
    Success,
    Warning
}

public partial class ToastNotificationWindow : Window
{
    private static ToastNotificationWindow? _current;

    private readonly DispatcherTimer _timer;
    private readonly string? _filePathToReveal;
    private readonly Action? _onClick;
    private bool _closing;

    public ToastNotificationWindow(
        string title,
        string message,
        ToastKind kind = ToastKind.Info,
        string? filePathToReveal = null,
        Action? onClick = null)
    {
        InitializeComponent();

        TitleText.Text = title;
        MessageText.Text = message;
        _filePathToReveal = filePathToReveal;
        _onClick = onClick;

        AccentBar.Background = kind switch
        {
            ToastKind.Success => (Brush)FindResource("SuccessBrush"),
            ToastKind.Warning => (Brush)FindResource("WarningBrush"),
            _ => (Brush)FindResource("AccentBrush")
        };

        if (_onClick is not null || !string.IsNullOrWhiteSpace(_filePathToReveal))
        {
            RootBorder.Cursor = Cursors.Hand;
            RootBorder.MouseLeftButtonUp += OnToastClick;
        }

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(
                _onClick is not null ? 6000 : string.IsNullOrWhiteSpace(filePathToReveal) ? 2600 : 3800)
        };
        _timer.Tick += (_, _) => BeginClose();

        Loaded += OnLoaded;
    }

    public static void ShowToast(
        string title,
        string message,
        ToastKind kind = ToastKind.Info,
        string? filePathToReveal = null,
        Action? onClick = null)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            if (_current is not null)
            {
                try { _current.Close(); } catch { }
                _current = null;
            }

            var toast = new ToastNotificationWindow(title, message, kind, filePathToReveal, onClick);
            _current = toast;
            toast.Closed += (_, _) =>
            {
                if (ReferenceEquals(_current, toast))
                    _current = null;
            };
            toast.Show();
        });
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth - 8;
        Top = workArea.Bottom - ActualHeight - 8;

        Opacity = 0;
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160));
        BeginAnimation(OpacityProperty, fadeIn);
        _timer.Start();
    }

    private void BeginClose()
    {
        if (_closing) return;
        _closing = true;
        _timer.Stop();

        var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(220));
        fadeOut.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fadeOut);
    }

    private void OnToastClick(object sender, MouseButtonEventArgs e)
    {
        if (_onClick is not null)
        {
            BeginClose();
            _onClick();
            return;
        }

        if (string.IsNullOrWhiteSpace(_filePathToReveal)) return;

        try
        {
            if (File.Exists(_filePathToReveal))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_filePathToReveal}\"") { UseShellExecute = true });
            }
            else if (Directory.Exists(_filePathToReveal))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_filePathToReveal}\"") { UseShellExecute = true });
            }
        }
        catch
        {
            // Ignore shell launch errors
        }
        BeginClose();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        BeginClose();
    }
}
