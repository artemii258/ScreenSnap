using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Sentry;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;
using ScreenSnap.Windows;
using Application = System.Windows.Application;

namespace ScreenSnap;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\ScreenSnap_SingleInstance_Mutex_v1";
    private const string SentryDsn = "https://330ba21fa31be68c0ee7421a4ad3306c@o4512644650762240.ingest.de.sentry.io/4512646024855632";

    private IDisposable? _sentryHandle;
    private Mutex? _singleInstanceMutex;
    private SettingsService _settingsService = null!;
    private AppSettings _settings = null!;
    private ScreenshotHistoryService _historyService = null!;
    private UpdateService _updateService = null!;
    private ScreenCaptureService _captureService = null!;
    private WindowEnumerator _windowEnumerator = null!;
    private GlobalHotkeyService _hotkeyService = null!;
    private TrayIconService _trayService = null!;
    private SettingsWindow? _openSettingsWindow;
    private HistoryWindow? _openHistoryWindow;
    private TrayPopupWindow? _openTrayPopup;
    private UpdateDialogWindow? _openUpdateWindow;
    private DispatcherTimer? _updateCheckTimer;
    private ReleaseUpdateInfo? _pendingUpdate;
    private Version? _lastNotifiedUpdateVersion;
    private bool _isCheckingUpdates;
    private DateTime _lastTrayPopupDeactivatedUtc = DateTime.MinValue;
    private bool _isCapturing;
    private bool _isShuttingDown;
    private bool _handlingUnhandledException;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        _sentryHandle = SentrySdk.Init(options =>
        {
            options.Dsn = SentryDsn;
            options.Release = $"screensnap@{typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"}";
            options.Environment = "production";
            options.IsGlobalModeEnabled = true;
            options.SendDefaultPii = false;
            options.TracesSampleRate = 0.0;
            options.AutoSessionTracking = false;
            options.AttachStacktrace = true;
            options.Debug = false;
        });

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogUnhandledException(args.Exception);
            SentrySdk.CaptureException(args.Exception);
            args.SetObserved();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            LogUnhandledException(args.Exception);
            SentrySdk.CaptureException(args.Exception);

            if (_handlingUnhandledException)
                return;

            _handlingUnhandledException = true;
            try
            {
                if (_trayService is not null)
                {
                    _trayService.ShowBalloon("ScreenSnap — ошибка", args.Exception.Message, ToolTipIcon.Error);
                }
                else
                {
                    System.Windows.MessageBox.Show(args.Exception.Message, "ScreenSnap — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch
            {
                // Never allow error reporting to recurse and terminate the process
            }
            finally
            {
                _handlingUnhandledException = false;
            }
        };

        _settingsService = new SettingsService();
        _settings = _settingsService.Load();
        _historyService = new ScreenshotHistoryService();
        _updateService = new UpdateService();
        UpdateService.CleanupOldUpdateInstallers();
        ThemeService.ApplyTheme(_settings.Theme);
        ThemeService.StartSystemThemeMonitoring();

        _captureService = new ScreenCaptureService();
        _windowEnumerator = new WindowEnumerator();

        _trayService = new TrayIconService(_settings);
        _trayService.TrayPopupRequested += (_, _) => ToggleTrayPopup();
        _trayService.CaptureRequested += async (_, mode) => await StartCaptureAsync(mode, fromTrayMenu: true);
        _trayService.ThemeSelected += (_, theme) =>
        {
            _settings.Theme = theme;
            _settingsService.Save(_settings);
            ThemeService.ApplyTheme(theme);
        };
        _trayService.HistoryRequested += (_, _) => OpenHistory();
        _trayService.OpenFolderRequested += (_, _) => OpenScreenshotsFolder();
        _trayService.CheckUpdatesRequested += async (_, _) => await CheckForUpdatesInteractiveAsync();
        _trayService.SettingsRequested += (_, _) => OpenSettings();
        _trayService.ExitRequested += (_, _) => ExitApplication();

        ThemeService.ThemeChanged += (_, isDark) => _trayService?.ApplyTheme(_settings.Theme, isDark);

        _hotkeyService = new GlobalHotkeyService();
        _hotkeyService.HotkeyPressed += async (_, mode) => await StartCaptureAsync(mode, fromTrayMenu: false);
        _hotkeyService.HistoryHotkeyPressed += (_, _) => OpenHistory();

        RegisterHotkeysAndWarnIfNeeded(showReadyBalloon: true);
        _updateCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesIfDueAsync();
        _updateCheckTimer.Start();
        _ = CheckForUpdatesOnStartupAsync();
    }

    private void RegisterHotkeysAndWarnIfNeeded(bool showReadyBalloon = false)
    {
        IReadOnlyList<HotkeyRegistrationFailure> failures = _hotkeyService.RegisterFromSettings(_settings);
        if (failures.Count == 0)
        {
            if (showReadyBalloon)
            {
                _trayService.ShowBalloon(
                    "ScreenSnap запущен",
                    $"Работает в системном трее. Нажмите {_settings.RegionHotkey.DisplayText} или ЛКМ по иконке для открытия панели.",
                    ToolTipIcon.Info);
            }
            return;
        }

        string list = string.Join(", ", failures.Select(f => f.Binding.DisplayText));
        bool mentionsPrintScreen = failures.Any(f => f.Binding.Key == System.Windows.Input.Key.Snapshot);
        string hint = mentionsPrintScreen
            ? " Если клавиша PrintScreen занята Windows («Ножницы»), переназначьте её в Настройках."
            : " Возможно, комбинация занята другой программой.";

        _trayService.ShowBalloon(
            "ScreenSnap — конфликт горячих клавиш",
            $"Не удалось зарегистрировать: {list}.{hint}",
            ToolTipIcon.Warning);
    }

    private static void LogUnhandledException(Exception ex)
    {
        try
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ScreenSnap");
            Directory.CreateDirectory(dir);
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(dir, "error.log"), line);
        }
        catch
        {
            // Ignore logging failures
        }
    }

    private async Task StartCaptureAsync(CaptureMode mode, bool fromTrayMenu)
    {
        if (_isShuttingDown || _isCapturing || _openSettingsWindow is not null)
            return;

        _isCapturing = true;
        try
        {
            if (fromTrayMenu)
            {
                // Give Windows time to dismiss the tray context menu before taking the snapshot
                await Task.Delay(120);
            }

            switch (mode)
            {
                case CaptureMode.Region:
                case CaptureMode.WindowPicker:
                    await StartInteractiveOverlayAsync(mode);
                    break;

                case CaptureMode.ActiveWindow:
                {
                    BitmapSource? img = _captureService.CaptureActiveWindow();
                    if (img is null)
                    {
                        ShowNotification("Окно не найдено", "Нет активного окна для захвата.", ToastKind.Warning, null);
                        _isCapturing = false;
                        return;
                    }
                    _isCapturing = false;
                    RouteCapturedImage(img, _settings.AfterInstantCapture);
                    break;
                }

                case CaptureMode.FullScreen:
                {
                    CapturedScreen screen = _settings.FullScreenCapturesAllMonitors
                        ? _captureService.CaptureVirtualScreen()
                        : _captureService.CaptureCurrentMonitor();
                    _isCapturing = false;
                    RouteCapturedImage(screen.Image, _settings.AfterInstantCapture);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _isCapturing = false;
            ShowNotification("Ошибка захвата", ex.Message, ToastKind.Warning, null);
        }
    }

    private Task StartInteractiveOverlayAsync(CaptureMode mode)
    {
        var windows = _windowEnumerator.GetVisibleWindows();
        CapturedScreen screen = _captureService.CaptureVirtualScreen();

        var overlay = new CaptureOverlayWindow(screen, windows, mode, _settings);
        overlay.Completed += (_, result) =>
        {
            _isCapturing = false;
            HandleOverlayResult(result);
        };
        overlay.Closed += (_, _) => _isCapturing = false;
        overlay.Show();
        return Task.CompletedTask;
    }

    private void HandleOverlayResult(OverlayResult result)
    {
        switch (result.Action)
        {
            case OverlayAction.Cancel:
                break;

            case OverlayAction.Edit:
                if (result.Image is not null)
                    OpenEditor(result.Image);
                break;

            case OverlayAction.Copy:
                if (result.Image is not null)
                    CopyImageWithNotify(result.Image);
                break;

            case OverlayAction.Save:
                if (result.Image is not null)
                    SaveImageWithNotify(result.Image);
                break;

            case OverlayAction.Pin:
                if (result.Image is not null)
                    OpenPinWindow(result.Image, result.PhysicalBounds);
                break;
        }
    }

    private void RouteCapturedImage(BitmapSource image, AfterCaptureAction action)
    {
        switch (action)
        {
            case AfterCaptureAction.CopyToClipboard:
                CopyImageWithNotify(image);
                break;

            case AfterCaptureAction.SaveToFile:
                SaveImageWithNotify(image);
                break;

            default:
                OpenEditor(image);
                break;
        }
    }

    private void OpenEditor(BitmapSource image)
    {
        var editor = new EditorWindow(
            image,
            _settings,
            onPinRequested: img => OpenPinWindow(img, null, recordHistory: true),
            onNotify: ShowNotification,
            onExported: (img, savedPath) => _historyService.RecordIfEnabled(img, _settings, savedPath));
        editor.Show();
        editor.Activate();
    }

    private void OpenPinWindow(BitmapSource image, RECT? physicalBounds, bool recordHistory = true)
    {
        if (recordHistory)
        {
            _historyService.RecordIfEnabled(image, _settings, savedFilePath: null);
        }

        var pin = new PinWindow(
            image,
            _settings,
            editRequested: OpenEditor,
            notify: ShowNotification,
            initialPhysicalBounds: physicalBounds,
            onSavedToHistory: (img, savedPath) => _historyService.RecordIfEnabled(img, _settings, savedPath));
        pin.Show();
    }

    private void ToggleTrayPopup()
    {
        if (_isShuttingDown || _isCapturing || _openSettingsWindow is not null)
            return;

        if (_openTrayPopup is not null)
        {
            _openTrayPopup.Close();
            return;
        }

        if ((DateTime.UtcNow - _lastTrayPopupDeactivatedUtc) < TimeSpan.FromMilliseconds(260))
            return;

        var win = new TrayPopupWindow(
            _settings,
            _historyService,
            onCaptureRequested: mode => _ = StartCaptureAsync(mode, fromTrayMenu: true),
            onHistoryRequested: OpenHistory,
            onOpenFolderRequested: OpenScreenshotsFolder,
            onToggleTheme: ToggleQuickTheme,
            onSettingsRequested: OpenSettings,
            onExitRequested: ExitApplication,
            onEditRequested: OpenEditor,
            onNotify: ShowNotification,
            availableUpdate: _pendingUpdate,
            onUpdateRequested: OpenUpdateDialog);

        _openTrayPopup = win;
        win.Closed += (_, _) =>
        {
            if (win.ClosedByDeactivation)
            {
                _lastTrayPopupDeactivatedUtc = DateTime.UtcNow;
            }
            if (ReferenceEquals(_openTrayPopup, win))
            {
                _openTrayPopup = null;
            }
        };
        win.Show();
    }

    private void ToggleQuickTheme()
    {
        AppTheme next = ThemeService.IsDark ? AppTheme.Light : AppTheme.Dark;
        _settings.Theme = next;
        _settingsService.Save(_settings);
        ThemeService.ApplyTheme(next);
    }

    private void OpenHistory()
    {
        if (_isShuttingDown)
            return;

        if (_openTrayPopup is not null)
        {
            try { _openTrayPopup.Close(); } catch { }
            _openTrayPopup = null;
        }

        if (_openHistoryWindow is not null)
        {
            if (_openHistoryWindow.WindowState == WindowState.Minimized)
                _openHistoryWindow.WindowState = WindowState.Normal;
            _openHistoryWindow.Activate();
            return;
        }

        var win = new HistoryWindow(
            _historyService,
            _settings,
            onEditRequested: OpenEditor,
            onPinRequested: img => OpenPinWindow(img, null, recordHistory: false),
            onNotify: ShowNotification,
            onOpenSettingsRequested: OpenSettings);

        _openHistoryWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openHistoryWindow, win))
                _openHistoryWindow = null;
        };
        win.Show();
        win.Activate();
    }

    private void OpenSettings()
    {
        if (_openSettingsWindow is not null)
        {
            _openSettingsWindow.Activate();
            return;
        }

        // Temporarily unregister hotkeys while user edits them in Settings
        _hotkeyService.UnregisterAll();

        var win = new SettingsWindow(
            _settings,
            onCheckUpdatesAsync: CheckForUpdatesAsyncAndSaveTimestamp,
            onUpdateFound: OpenUpdateDialog);
        _openSettingsWindow = win;
        win.Closed += (_, _) => _openSettingsWindow = null;

        bool? saved = win.ShowDialog();
        if (_isShuttingDown)
            return;

        if (saved == true)
        {
            DateTime latestCheck = _settings.LastUpdateCheckUtc > win.ResultSettings.LastUpdateCheckUtc
                ? _settings.LastUpdateCheckUtc
                : win.ResultSettings.LastUpdateCheckUtc;
            _settings = win.ResultSettings;
            _settings.LastUpdateCheckUtc = latestCheck;
            _settingsService.Save(_settings);
            _historyService.EnforceLimit(_settings.HistoryMaxItems);
            _openHistoryWindow?.UpdateSettings(_settings);
            ThemeService.ApplyTheme(_settings.Theme);
            SettingsService.ApplyRunAtStartup(_settings.RunAtStartup);
            _trayService.UpdateShortcutLabels(_settings);
            ShowNotification("Настройки сохранены", "Новые параметры применены.", ToastKind.Success, null);
        }
        else
        {
            // Restore original theme if user cancelled after live preview
            ThemeService.ApplyTheme(_settings.Theme);
        }

        RegisterHotkeysAndWarnIfNeeded(showReadyBalloon: false);
    }

    private void CopyImageWithNotify(BitmapSource image)
    {
        if (ImageExportService.CopyToClipboard(image))
        {
            _historyService.RecordIfEnabled(image, _settings, savedFilePath: null);
            ShowNotification("Скопировано в буфер", $"{image.PixelWidth} × {image.PixelHeight} пикс.", ToastKind.Success, null);
        }
        else
        {
            ShowNotification("Ошибка буфера", "Не удалось скопировать изображение.", ToastKind.Warning, null);
        }
    }

    private void SaveImageWithNotify(BitmapSource image)
    {
        try
        {
            string path = SettingsService.GetUniqueFilePath(_settings);
            ImageExportService.SaveToFile(image, path, _settings.ImageFormat, _settings.JpegQuality);
            if (_settings.CopyToClipboardAfterSave)
            {
                ImageExportService.CopyToClipboard(image);
            }
            _historyService.RecordIfEnabled(image, _settings, savedFilePath: path);
            ShowNotification("Скриншот сохранён", Path.GetFileName(path), ToastKind.Success, path);
        }
        catch (Exception ex)
        {
            ShowNotification("Ошибка сохранения", ex.Message, ToastKind.Warning, null);
        }
    }

    private void OpenScreenshotsFolder()
    {
        try
        {
            string dir = _settings.SaveDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowNotification("Не удалось открыть папку", ex.Message, ToastKind.Warning, null);
        }
    }

    private void ShowNotification(string title, string message, ToastKind kind, string? filePathToReveal)
    {
        if (_isShuttingDown)
            return;
        if (_settings is not null && !_settings.ShowNotifications && kind != ToastKind.Warning)
            return;

        ToastNotificationWindow.ShowToast(title, message, kind, filePathToReveal);
    }

    private async Task<UpdateCheckResult> CheckForUpdatesAsyncAndSaveTimestamp()
    {
        UpdateCheckResult result = await _updateService.CheckForUpdatesAsync();
        if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Update is not null)
        {
            _pendingUpdate = result.Update;
            _settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settingsService.Save(_settings);
        }
        else if (result.Status == UpdateCheckStatus.UpToDate)
        {
            _pendingUpdate = null;
            _settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settingsService.Save(_settings);
        }
        return result;
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            await CheckForUpdatesIfDueAsync();
        }
        catch
        {
            // Never surface background update check errors as crashes
        }
    }

    private async Task CheckForUpdatesIfDueAsync()
    {
        if (_isShuttingDown || !_settings.AutoCheckUpdates || _isCheckingUpdates)
            return;

        if ((DateTime.UtcNow - _settings.LastUpdateCheckUtc) < TimeSpan.FromHours(12))
            return;

        _isCheckingUpdates = true;
        try
        {
            UpdateCheckResult result = await CheckForUpdatesAsyncAndSaveTimestamp();
            if (_isShuttingDown || result.Status != UpdateCheckStatus.UpdateAvailable || result.Update is null)
                return;

            ReleaseUpdateInfo update = result.Update;
            if (_lastNotifiedUpdateVersion != update.Version)
            {
                _lastNotifiedUpdateVersion = update.Version;
                string ver = UpdateService.FormatVersion(update.Version);
                ToastNotificationWindow.ShowToast(
                    $"Доступно обновление v{ver}",
                    "Нажмите, чтобы просмотреть изменения и установить",
                    ToastKind.Info,
                    filePathToReveal: null,
                    onClick: () => OpenUpdateDialog(update));
            }
        }
        catch
        {
            // Never surface background update check errors as crashes
        }
        finally
        {
            _isCheckingUpdates = false;
        }
    }

    private async Task CheckForUpdatesInteractiveAsync()
    {
        if (_isShuttingDown)
            return;

        UpdateCheckResult result = await CheckForUpdatesAsyncAndSaveTimestamp();
        if (_isShuttingDown)
            return;

        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable when result.Update is not null:
                OpenUpdateDialog(result.Update);
                break;
            case UpdateCheckStatus.UpToDate:
                ShowNotification(
                    "Обновлений нет",
                    $"Установлена последняя версия v{UpdateService.FormatVersion(UpdateService.GetCurrentAppVersion())}.",
                    ToastKind.Success,
                    null);
                break;
            case UpdateCheckStatus.Failed:
                ShowNotification(
                    "Ошибка проверки обновлений",
                    result.ErrorMessage ?? "Не удалось связаться с GitHub.",
                    ToastKind.Warning,
                    null);
                break;
        }
    }

    private void OpenUpdateDialog(ReleaseUpdateInfo update)
    {
        if (_isShuttingDown)
            return;

        if (_openUpdateWindow is not null)
        {
            _openUpdateWindow.Activate();
            return;
        }

        var win = new UpdateDialogWindow(update, _updateService, InstallUpdateAndExit);
        if (_openSettingsWindow is not null && _openSettingsWindow.IsVisible)
        {
            win.Owner = _openSettingsWindow;
        }
        _openUpdateWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openUpdateWindow, win))
                _openUpdateWindow = null;
        };
        win.Show();
        win.Activate();
    }

    private void InstallUpdateAndExit(string installerPath)
    {
        if (_isShuttingDown)
            return;

        _isShuttingDown = true;
        CloseOwnedWindows();
        DisposeServicesAndMutex();

        try
        {
            Process.Start(UpdateService.CreateSilentUpdateProcessStartInfo(installerPath));
        }
        catch (Exception ex)
        {
            LogUnhandledException(ex);
            System.Windows.MessageBox.Show(
                "Не удалось запустить установщик обновления: " + ex.Message,
                "ScreenSnap — обновление",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        Shutdown();
    }

    private void CloseOwnedWindows()
    {
        if (_openSettingsWindow is not null)
        {
            try { _openSettingsWindow.Close(); } catch { }
            _openSettingsWindow = null;
        }

        if (_openTrayPopup is not null)
        {
            try { _openTrayPopup.Close(); } catch { }
            _openTrayPopup = null;
        }

        if (_openHistoryWindow is not null)
        {
            try { _openHistoryWindow.Close(); } catch { }
            _openHistoryWindow = null;
        }

        if (_openUpdateWindow is not null)
        {
            try { _openUpdateWindow.Close(); } catch { }
            _openUpdateWindow = null;
        }
    }

    private void DisposeServicesAndMutex()
    {
        ThemeService.StopSystemThemeMonitoring();
        _updateCheckTimer?.Stop();
        _updateCheckTimer = null;
        _hotkeyService?.Dispose();
        _trayService?.Dispose();
        _sentryHandle?.Dispose();
        _sentryHandle = null;
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private void ExitApplication()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        CloseOwnedWindows();
        DisposeServicesAndMutex();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DisposeServicesAndMutex();
        base.OnExit(e);
    }
}
