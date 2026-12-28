using System;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ScreenSnap.Models;
using ScreenSnap.Services;

namespace ScreenSnap.Windows;

public enum UpdateToastAction
{
    Snooze,
    InstallOnExit,
    UpdateNow
}

public partial class UpdateToastWindow : Window
{
    private static UpdateToastWindow? _current;

    private readonly DispatcherTimer _autoHideTimer;
    private readonly Action<UpdateToastAction> _onAction;
    private bool _closing;
    private bool _actionInvoked;

    public bool AutoPosition { get; set; } = true;

    public UpdateToastWindow(
        ReleaseUpdateInfo update,
        bool isReady,
        Action<UpdateToastAction> onAction)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(onAction);

        InitializeComponent();

        _onAction = onAction;
        string version = UpdateService.FormatVersion(update.Version);
        TitleText.Text = $"Обновление ScreenSnap v{version}";
        StatusText.Text = isReady ? "Готово к тихой установке" : "Доступна новая версия";
        NotesText.Text = UpdateService.ExtractShortReleaseNotes(update.ReleaseNotes, maxLines: 2);

        _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _autoHideTimer.Tick += (_, _) => BeginClose();

        MouseEnter += (_, _) => _autoHideTimer.Stop();
        MouseLeave += (_, _) =>
        {
            if (!_closing)
                _autoHideTimer.Start();
        };
        Loaded += OnLoaded;
    }

    public static void ShowOrReplace(
        ReleaseUpdateInfo update,
        bool isReady,
        Action<UpdateToastAction> onAction)
    {
        Application.Current.Dispatcher.Invoke(() =>
        {
            DismissCurrent();
            var toast = new UpdateToastWindow(update, isReady, onAction);
            _current = toast;
            toast.Closed += (_, _) =>
            {
                if (ReferenceEquals(_current, toast))
                    _current = null;
            };
            toast.Show();
        });
    }

    public static void DismissCurrent()
    {
        if (_current is null)
            return;

        try { _current.Close(); } catch { }
        _current = null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (AutoPosition)
        {
            Rect workArea = SystemParameters.WorkArea;
            Left = workArea.Right - ActualWidth - 8;
            Top = workArea.Bottom - ActualHeight - 8;

            Opacity = 0;
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
            BeginAnimation(OpacityProperty, fadeIn);
            _autoHideTimer.Start();
        }
    }

    private void BeginClose()
    {
        if (_closing) return;
        _closing = true;
        _autoHideTimer.Stop();

        if (!AutoPosition)
        {
            Close();
            return;
        }

        var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(220));
        fadeOut.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fadeOut);
    }

    private void InvokeActionAndClose(UpdateToastAction action)
    {
        if (_actionInvoked) return;
        _actionInvoked = true;
        BeginClose();
        _onAction(action);
    }

    private void OnSnoozeClick(object sender, RoutedEventArgs e) => InvokeActionAndClose(UpdateToastAction.Snooze);
    private void OnInstallOnExitClick(object sender, RoutedEventArgs e) => InvokeActionAndClose(UpdateToastAction.InstallOnExit);
    private void OnUpdateNowClick(object sender, RoutedEventArgs e) => InvokeActionAndClose(UpdateToastAction.UpdateNow);
    private void OnCloseClick(object sender, RoutedEventArgs e) => BeginClose();
}
