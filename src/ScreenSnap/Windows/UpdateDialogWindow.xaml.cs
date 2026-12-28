using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;

namespace ScreenSnap.Windows;

public partial class UpdateDialogWindow : Window
{
    private readonly ReleaseUpdateInfo _update;
    private readonly UpdateService _updateService;
    private readonly Func<string, bool> _onReadyToInstall;
    private readonly Func<Task>? _beforeDownloadAsync;
    private CancellationTokenSource? _downloadCts;
    private bool _isDownloading;

    public UpdateDialogWindow(
        ReleaseUpdateInfo update,
        UpdateService updateService,
        Action<string> onReadyToInstall)
        : this(update, updateService, path =>
        {
            onReadyToInstall(path);
            return true;
        })
    {
    }

    public UpdateDialogWindow(
        ReleaseUpdateInfo update,
        UpdateService updateService,
        Func<string, bool> onReadyToInstall,
        Func<Task>? beforeDownloadAsync = null)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(updateService);
        ArgumentNullException.ThrowIfNull(onReadyToInstall);

        InitializeComponent();

        _update = update;
        _updateService = updateService;
        _onReadyToInstall = onReadyToInstall;
        _beforeDownloadAsync = beforeDownloadAsync;

        SourceInitialized += (_, _) => NativeMethods.ApplyWindowChromeTheme(this, ThemeService.IsDark);

        string currentText = UpdateService.FormatVersion(_updateService.CurrentVersion);
        string nextText = UpdateService.FormatVersion(_update.Version);
        VersionTransitionText.Text = $"v{currentText} → v{nextText}";
        ReleaseNotesText.Text = string.IsNullOrWhiteSpace(_update.ReleaseNotes)
            ? "Новые улучшения и исправления ошибок."
            : _update.ReleaseNotes;

        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closed += (_, _) => _downloadCts?.Cancel();
    }

    private async void OnInstallClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
            return;

        _isDownloading = true;
        _downloadCts = new CancellationTokenSource();

        InstallButton.IsEnabled = false;
        LaterButton.Content = "Отмена";
        ErrorText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressStatusText.Text = "Загрузка обновления… 0%";
        DownloadProgressBar.Value = 0;

        var progress = new Progress<double>(value =>
        {
            int pct = (int)Math.Round(Math.Clamp(value, 0.0, 1.0) * 100.0);
            DownloadProgressBar.Value = pct;
            ProgressStatusText.Text = pct >= 100
                ? "Проверка целостности и запуск установки…"
                : $"Загрузка обновления… {pct}%";
        });

        try
        {
            if (_beforeDownloadAsync is not null)
            {
                await _beforeDownloadAsync();
            }

            string installerPath = await _updateService.DownloadAndVerifyInstallerAsync(
                _update,
                progress,
                customTempDir: null,
                ct: _downloadCts.Token);

            _isDownloading = false;
            bool launched = _onReadyToInstall(installerPath);
            if (launched)
            {
                Close();
            }
            else
            {
                ResetUiAfterStop();
                ErrorText.Text = "Не удалось запустить установщик обновления. Попробуйте позже.";
                ErrorText.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException)
        {
            _isDownloading = false;
            ResetUiAfterStop();
        }
        catch (Exception ex)
        {
            _isDownloading = false;
            ResetUiAfterStop();
            ErrorText.Text = "Не удалось загрузить обновление: " + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void ResetUiAfterStop()
    {
        InstallButton.IsEnabled = true;
        LaterButton.Content = "Позже";
        ProgressPanel.Visibility = Visibility.Collapsed;
    }

    private void OnLaterClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            _downloadCts?.Cancel();
            return;
        }
        Close();
    }

    private void OnOpenReleasePageClick(object sender, RoutedEventArgs e)
    {
        if (!UpdateService.IsTrustedDownloadUri(_update.ReleasePageUrl))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(_update.ReleasePageUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open failure
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_isDownloading)
        {
            e.Handled = true;
            Close();
        }
    }
}
