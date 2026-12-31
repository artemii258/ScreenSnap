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
using Microsoft.Win32;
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
    private static readonly TimeSpan UpdateSchedulerTickInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan UpdateCheckWallClockInterval = TimeSpan.FromHours(4);
    private static readonly TimeSpan PostTaskReminderDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan IdleMemoryTrimDelay = TimeSpan.FromSeconds(4);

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
    private DispatcherTimer? _postTaskReminderTimer;
    private DispatcherTimer? _idleMemoryTrimTimer;
    private int _memoryTrimInProgress;
    private Task<UpdateCheckResult>? _activeUpdateCheckTask;
    private UpdateCheckResult? _lastUpdateCheckResult;
    private CancellationTokenSource? _bgDownloadCts;
    private Task? _bgDownloadTask;
    private ReleaseUpdateInfo? _pendingUpdate;
    private string? _preparedInstallerPath;
    private Version? _preparedUpdateVersion;
    private Version? _autoInstallBlockedVersion;
    private bool _installOnExitRequested;
    private bool _powerModeSubscribed;
    private int _openEditorCount;
    private int _openPinCount;
    private DateTime _lastTrayPopupDeactivatedUtc = DateTime.MinValue;
    private bool _isCapturing;
    private bool _isShuttingDown;
    private bool _handlingUnhandledException;
    private AppTheme _lastDarkTheme = AppTheme.Frappe;
    private AppTheme _lastLightTheme = AppTheme.Light;

    private bool IsAppIdle =>
        !_isCapturing
        && _openEditorCount == 0
        && _openPinCount == 0
        && _openSettingsWindow is null
        && _openHistoryWindow is null
        && _openUpdateWindow is null
        && _openTrayPopup is null;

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
        UpdateService.CleanupOldUpdateInstallers(minAge: TimeSpan.FromHours(1));
        if (ThemeService.ResolveIsDark(_settings.Theme) && _settings.Theme != AppTheme.System)
            _lastDarkTheme = _settings.Theme;
        else if (_settings.Theme != AppTheme.System)
            _lastLightTheme = _settings.Theme;
        ThemeService.ApplyTheme(_settings.Theme);
        ThemeService.StartSystemThemeMonitoring();

        _captureService = new ScreenCaptureService();
        _windowEnumerator = new WindowEnumerator();

        _trayService = new TrayIconService(_settings);
        _trayService.TrayPopupRequested += (_, _) => ToggleTrayPopup();
        _trayService.CaptureRequested += async (_, mode) => await StartCaptureAsync(mode, fromTrayMenu: true);
        _trayService.RepeatRegionRequested += async (_, _) => await RepeatLastRegionAsync();
        _trayService.DelaySelected += (_, sec) => SetCaptureDelay(sec);
        _trayService.ThemeSelected += (_, theme) =>
        {
            if (theme != AppTheme.System)
            {
                if (ThemeService.ResolveIsDark(theme)) _lastDarkTheme = theme;
                else _lastLightTheme = theme;
            }
            _settings.Theme = theme;
            _settingsService.Save(_settings);
            ThemeService.ApplyTheme(theme);
        };
        _trayService.HistoryRequested += (_, _) => OpenHistory();
        _trayService.OpenFolderRequested += (_, _) => OpenScreenshotsFolder();
        _trayService.CheckUpdatesRequested += async (_, _) =>
        {
            if (_pendingUpdate is not null && IsPreparedFor(_pendingUpdate.Version))
            {
                await TriggerInteractiveUpdateAsync(_pendingUpdate);
            }
            else
            {
                await CheckForUpdatesInteractiveAsync();
            }
        };
        _trayService.SettingsRequested += (_, _) => OpenSettings();
        _trayService.ExitRequested += (_, _) => ExitApplication();

        ThemeService.ThemeChanged += (_, isDark) => _trayService?.ApplyTheme(_settings.Theme, isDark);

        _hotkeyService = new GlobalHotkeyService();
        _hotkeyService.HotkeyPressed += async (_, mode) => await StartCaptureAsync(mode, fromTrayMenu: false);
        _hotkeyService.HistoryHotkeyPressed += (_, _) => OpenHistory();
        _hotkeyService.RepeatRegionHotkeyPressed += async (_, _) => await RepeatLastRegionAsync();
        _hotkeyService.DelayedCaptureHotkeyPressed += async (_, _) =>
        {
            int delay = _settings.CaptureDelaySeconds > 0 ? _settings.CaptureDelaySeconds : 3;
            await StartCaptureAsync(CaptureMode.Region, fromTrayMenu: false, delaySecondsOverride: delay);
        };

        bool startedMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        RegisterHotkeysAndWarnIfNeeded(showReadyBalloon: !startedMinimized);

        _postTaskReminderTimer = new DispatcherTimer { Interval = PostTaskReminderDelay };
        _postTaskReminderTimer.Tick += (_, _) =>
        {
            _postTaskReminderTimer?.Stop();
            if (_isShuttingDown || !IsAppIdle || _pendingUpdate is null)
                return;

            if (UpdateService.ShouldShowUpdateReminder(_settings, _pendingUpdate.Version, DateTime.UtcNow, isStartup: false))
            {
                ShowUpdateToast(_pendingUpdate, isReady: IsPreparedFor(_pendingUpdate.Version));
            }
        };

        _idleMemoryTrimTimer = new DispatcherTimer { Interval = IdleMemoryTrimDelay };
        _idleMemoryTrimTimer.Tick += (_, _) =>
        {
            _idleMemoryTrimTimer?.Stop();
            if (_isShuttingDown || !IsAppIdle)
                return;
            if (Interlocked.CompareExchange(ref _memoryTrimInProgress, 1, 0) != 0)
                return;

            _ = Task.Run(() =>
            {
                try
                {
                    NativeMethods.TrimWorkingSet();
                }
                finally
                {
                    Interlocked.Exchange(ref _memoryTrimInProgress, 0);
                }
            });
        };
        _idleMemoryTrimTimer.Start();

        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        _powerModeSubscribed = true;

        _updateCheckTimer = new DispatcherTimer { Interval = UpdateSchedulerTickInterval };
        _updateCheckTimer.Tick += async (_, _) => await CheckForUpdatesIfDueAsync(isStartup: false);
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

    private async Task StartCaptureAsync(CaptureMode mode, bool fromTrayMenu, int? delaySecondsOverride = null)
    {
        if (_isShuttingDown || _isCapturing || _openSettingsWindow is not null)
            return;

        _isCapturing = true;
        _idleMemoryTrimTimer?.Stop();
        try
        {
            int delay = delaySecondsOverride ?? _settings.CaptureDelaySeconds;
            if (delay > 0)
            {
                string modeLabel = mode switch
                {
                    CaptureMode.Scrolling => "Скриншот с прокруткой",
                    CaptureMode.WindowPicker => "Выбор окна",
                    CaptureMode.ActiveWindow => "Активное окно",
                    CaptureMode.FullScreen => "Весь экран",
                    _ => "Снимок области"
                };
                var countdown = new CountdownWindow(delay, modeLabel);
                bool completed = await countdown.RunCountdownAsync(delay);
                if (!completed || _isShuttingDown)
                {
                    _isCapturing = false;
                    OnPossiblyReturnedToIdle();
                    return;
                }
            }
            else if (fromTrayMenu)
            {
                // Give Windows time to dismiss the tray context menu before taking the snapshot
                await Task.Delay(120);
            }

            switch (mode)
            {
                case CaptureMode.Region:
                case CaptureMode.WindowPicker:
                case CaptureMode.Scrolling:
                    await StartInteractiveOverlayAsync(mode);
                    break;

                case CaptureMode.ActiveWindow:
                {
                    BitmapSource? img = _captureService.CaptureActiveWindow();
                    if (img is null)
                    {
                        ShowNotification("Окно не найдено", "Нет активного окна для захвата.", ToastKind.Warning, null);
                        _isCapturing = false;
                        OnPossiblyReturnedToIdle();
                        return;
                    }
                    _isCapturing = false;
                    RouteCapturedImage(img, _settings.AfterInstantCapture);
                    OnPossiblyReturnedToIdle();
                    break;
                }

                case CaptureMode.FullScreen:
                {
                    CapturedScreen screen = _settings.FullScreenCapturesAllMonitors
                        ? _captureService.CaptureVirtualScreen()
                        : _captureService.CaptureCurrentMonitor();
                    _isCapturing = false;
                    RouteCapturedImage(screen.Image, _settings.AfterInstantCapture);
                    OnPossiblyReturnedToIdle();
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

    private async Task RepeatLastRegionAsync()
    {
        if (_isShuttingDown || _isCapturing || _openSettingsWindow is not null)
            return;

        if (!_settings.HasLastRegion)
        {
            ShowNotification("Нет сохранённой области", "Сначала выделите область хотя бы один раз.", ToastKind.Info, null);
            return;
        }

        _isCapturing = true;
        _idleMemoryTrimTimer?.Stop();
        try
        {
            if (_settings.CaptureDelaySeconds > 0)
            {
                var countdown = new CountdownWindow(_settings.CaptureDelaySeconds, "Повтор области");
                bool completed = await countdown.RunCountdownAsync(_settings.CaptureDelaySeconds);
                if (!completed || _isShuttingDown)
                {
                    _isCapturing = false;
                    OnPossiblyReturnedToIdle();
                    return;
                }
            }
            else
            {
                await Task.Delay(120);
            }

            var bounds = new RECT(
                _settings.LastRegionX,
                _settings.LastRegionY,
                _settings.LastRegionX + _settings.LastRegionWidth,
                _settings.LastRegionY + _settings.LastRegionHeight);
            RECT clamped = CoordinateMapper.ClampRegionToBounds(bounds, NativeMethods.GetVirtualScreenRect());
            if (clamped.IsEmpty || clamped.Width < 4 || clamped.Height < 4)
            {
                _isCapturing = false;
                OnPossiblyReturnedToIdle();
                ShowNotification("Область вне экрана", "Конфигурация мониторов изменилась — выделите область заново.", ToastKind.Warning, null);
                return;
            }
            BitmapSource img = _captureService.CaptureRegion(clamped);
            _isCapturing = false;
            RouteCapturedImage(img, _settings.AfterRegionCapture);
            OnPossiblyReturnedToIdle();
        }
        catch (Exception ex)
        {
            _isCapturing = false;
            ShowNotification("Ошибка повтора области", ex.Message, ToastKind.Warning, null);
        }
    }

    private void SetCaptureDelay(int seconds)
    {
        _settings.CaptureDelaySeconds = seconds is 0 or 3 or 5 or 10 ? seconds : 0;
        _settingsService.Save(_settings);
        _trayService.UpdateShortcutLabels(_settings);
    }

    private Task StartInteractiveOverlayAsync(CaptureMode mode)
    {
        var windows = _windowEnumerator.GetVisibleWindows();
        CapturedScreen screen = _captureService.CaptureVirtualScreen();

        var overlay = new CaptureOverlayWindow(screen, windows, mode, _settings);
        bool scrollingStarted = false;
        overlay.Completed += (_, result) =>
        {
            if (mode == CaptureMode.Scrolling && result.Action != OverlayAction.Cancel && !result.PhysicalBounds.IsEmpty)
            {
                scrollingStarted = true;
                _ = RunScrollingCaptureAsync(result.PhysicalBounds);
                return;
            }

            if (mode == CaptureMode.Region && result.Action != OverlayAction.Cancel && !result.PhysicalBounds.IsEmpty)
            {
                _settings.LastRegionX = result.PhysicalBounds.Left;
                _settings.LastRegionY = result.PhysicalBounds.Top;
                _settings.LastRegionWidth = result.PhysicalBounds.Width;
                _settings.LastRegionHeight = result.PhysicalBounds.Height;
                _settingsService.Save(_settings);
                _trayService.UpdateShortcutLabels(_settings);
            }

            _isCapturing = false;
            HandleOverlayResult(result);
            OnPossiblyReturnedToIdle();
        };
        overlay.Closed += (_, _) =>
        {
            if (!scrollingStarted)
            {
                _isCapturing = false;
                OnPossiblyReturnedToIdle();
            }
        };
        overlay.Show();
        return Task.CompletedTask;
    }

    private async Task RunScrollingCaptureAsync(RECT physicalRegion)
    {
        var cts = new CancellationTokenSource();
        var control = new ScrollingCaptureControlWindow { TargetRegion = physicalRegion };
        bool cancelled = false;
        bool doneRequested = false;
        int framesCaptured = 1;
        control.DoneRequested += (_, _) => { doneRequested = true; try { cts.Cancel(); } catch { } };
        control.CancelRequested += (_, _) => { cancelled = true; try { cts.Cancel(); } catch { } };
        control.Show();

        try
        {
            await Task.Delay(140);
            var progress = new Progress<(int Frames, int TotalHeight)>(p =>
            {
                framesCaptured = Math.Max(framesCaptured, p.Frames);
                control.UpdateProgress(p.Frames, p.TotalHeight);
            });
            BitmapSource stitched = await ScrollingCaptureService.RunAsync(
                _captureService,
                physicalRegion,
                progress,
                cts.Token,
                isCursorOverControl: pt => control.ContainsPhysicalPoint(pt));
            control.Close();
            _isCapturing = false;

            if (!cancelled && !_isShuttingDown)
            {
                OpenEditor(stitched);
                if (!doneRequested && framesCaptured <= 1 && stitched.PixelHeight <= physicalRegion.Height)
                {
                    ShowNotification(
                        "Прокрутка остановлена на 1 кадре",
                        "Страница уже внизу либо окно запущено от имени администратора (ограничение Windows UIPI).",
                        ToastKind.Info,
                        null);
                }
            }
        }
        catch (Exception ex)
        {
            try { control.Close(); } catch { }
            _isCapturing = false;
            ShowNotification("Ошибка прокрутки", ex.Message, ToastKind.Warning, null);
        }
        finally
        {
            cts.Dispose();
            OnPossiblyReturnedToIdle();
        }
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
        _idleMemoryTrimTimer?.Stop();
        var editor = new EditorWindow(
            image,
            _settings,
            onPinRequested: img => OpenPinWindow(img, null, recordHistory: true),
            onNotify: ShowNotification,
            onExported: (img, savedPath) => _historyService.RecordIfEnabled(img, _settings, savedPath),
            onOcrStripPreferenceChanged: strip =>
            {
                _settings.OcrStripLineBreaks = strip;
                _settingsService.Save(_settings);
            });
        _openEditorCount++;
        editor.Closed += (_, _) =>
        {
            _openEditorCount = Math.Max(0, _openEditorCount - 1);
            OnPossiblyReturnedToIdle();
        };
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
        _openPinCount++;
        pin.Closed += (_, _) =>
        {
            _openPinCount = Math.Max(0, _openPinCount - 1);
            OnPossiblyReturnedToIdle();
        };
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

        _idleMemoryTrimTimer?.Stop();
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
            onUpdateRequested: info => _ = TriggerInteractiveUpdateAsync(info),
            isUpdateReady: _pendingUpdate is not null && IsPreparedFor(_pendingUpdate.Version),
            onRepeatRegionRequested: () => _ = RepeatLastRegionAsync(),
            onDelayChanged: SetCaptureDelay);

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
            OnPossiblyReturnedToIdle();
        };
        win.Show();
    }

    private void ToggleQuickTheme()
    {
        AppTheme next = ThemeService.IsDark ? _lastLightTheme : _lastDarkTheme;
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

        _idleMemoryTrimTimer?.Stop();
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
            OnPossiblyReturnedToIdle();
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
        _idleMemoryTrimTimer?.Stop();
        _hotkeyService.UnregisterAll();

        string? initialUpdateStatus = _lastUpdateCheckResult is not null
            ? UpdateService.FormatCheckStatusText(_lastUpdateCheckResult, UpdateService.GetCurrentAppVersion())
            : null;

        var win = new SettingsWindow(
            _settings,
            onCheckUpdatesAsync: CheckForUpdatesSharedAsync,
            onUpdateFound: info => _ = TriggerInteractiveUpdateAsync(info),
            initialUpdateStatus: initialUpdateStatus);
        _openSettingsWindow = win;
        win.Closed += (_, _) =>
        {
            _openSettingsWindow = null;
            OnPossiblyReturnedToIdle();
        };

        bool? saved = win.ShowDialog();
        if (_isShuttingDown)
            return;

        if (saved == true)
        {
            DateTime latestCheck = _settings.LastUpdateCheckUtc > win.ResultSettings.LastUpdateCheckUtc
                ? _settings.LastUpdateCheckUtc
                : win.ResultSettings.LastUpdateCheckUtc;
            string lastNotified = _settings.LastNotifiedUpdateVersion;
            DateTime? lastToast = _settings.LastUpdateToastUtc;
            DateTime? snoozeUntil = _settings.UpdateSnoozeUntilUtc;
            int remindCount = _settings.UpdateRemindCount;
            int lastRx = _settings.LastRegionX;
            int lastRy = _settings.LastRegionY;
            int lastRw = _settings.LastRegionWidth;
            int lastRh = _settings.LastRegionHeight;
            int delaySec = _settings.CaptureDelaySeconds;
            bool ocrStrip = _settings.OcrStripLineBreaks;

            _settings = win.ResultSettings;
            _settings.LastUpdateCheckUtc = latestCheck;
            _settings.LastNotifiedUpdateVersion = lastNotified;
            _settings.LastUpdateToastUtc = lastToast;
            _settings.UpdateSnoozeUntilUtc = snoozeUntil;
            _settings.UpdateRemindCount = remindCount;
            _settings.LastRegionX = lastRx;
            _settings.LastRegionY = lastRy;
            _settings.LastRegionWidth = lastRw;
            _settings.LastRegionHeight = lastRh;
            _settings.CaptureDelaySeconds = delaySec;
            _settings.OcrStripLineBreaks = ocrStrip;
            if (_settings.Theme != AppTheme.System)
            {
                if (ThemeService.ResolveIsDark(_settings.Theme)) _lastDarkTheme = _settings.Theme;
                else _lastLightTheme = _settings.Theme;
            }
            _settingsService.Save(_settings);

            _historyService.EnforceLimit(_settings.HistoryMaxItems);
            _openHistoryWindow?.UpdateSettings(_settings);
            ThemeService.ApplyTheme(_settings.Theme);
            SettingsService.ApplyRunAtStartup(_settings.RunAtStartup);
            _trayService.UpdateShortcutLabels(_settings);

            if (_settings.AutoInstallUpdates && _pendingUpdate is not null)
            {
                EnsureBackgroundDownloadStarted(_pendingUpdate);
            }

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

    private bool IsPreparedFor(Version version) =>
        _preparedUpdateVersion == UpdateService.NormalizeVersion(version)
        && !string.IsNullOrWhiteSpace(_preparedInstallerPath)
        && File.Exists(_preparedInstallerPath);

    private void UpdateTrayBadge()
    {
        if (_pendingUpdate is null)
        {
            _trayService.SetUpdateAvailable(null, isReady: false);
            return;
        }

        _trayService.SetUpdateAvailable(_pendingUpdate.Version, isReady: IsPreparedFor(_pendingUpdate.Version));
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume || _isShuttingDown)
            return;

        Dispatcher.BeginInvoke(() => _ = CheckForUpdatesIfDueAsync(isStartup: false));
    }

    private void OnPossiblyReturnedToIdle()
    {
        if (_isShuttingDown)
        {
            _postTaskReminderTimer?.Stop();
            _idleMemoryTrimTimer?.Stop();
            return;
        }

        if (!IsAppIdle)
        {
            _idleMemoryTrimTimer?.Stop();
            return;
        }

        _idleMemoryTrimTimer?.Stop();
        _idleMemoryTrimTimer?.Start();

        if (_pendingUpdate is null)
        {
            _postTaskReminderTimer?.Stop();
            return;
        }

        _ = TryStartBackgroundSilentInstallIfReadyAsync();

        if (UpdateService.ShouldShowUpdateReminder(_settings, _pendingUpdate.Version, DateTime.UtcNow, isStartup: false))
        {
            _postTaskReminderTimer?.Stop();
            _postTaskReminderTimer?.Start();
        }
    }

    private Task<UpdateCheckResult> CheckForUpdatesSharedAsync()
    {
        if (_activeUpdateCheckTask is { IsCompleted: false } active)
            return active;

        Task<UpdateCheckResult> task = RunUpdateCheckAsync();
        _activeUpdateCheckTask = task;
        _ = task.ContinueWith(_ =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_activeUpdateCheckTask, task))
                    _activeUpdateCheckTask = null;
            });
        }, TaskScheduler.Default);
        return task;
    }

    private async Task<UpdateCheckResult> RunUpdateCheckAsync()
    {
        UpdateCheckResult result = await _updateService.CheckForUpdatesAsync();
        if (_isShuttingDown)
            return result;

        _lastUpdateCheckResult = result;
        DateTime checkedAt = result.CheckedAtUtc == default ? DateTime.UtcNow : result.CheckedAtUtc;

        if (result.Status == UpdateCheckStatus.UpdateAvailable && result.Update is not null)
        {
            ReleaseUpdateInfo update = result.Update;
            if (_pendingUpdate?.Version != update.Version)
            {
                _preparedInstallerPath = null;
                _preparedUpdateVersion = null;
                _installOnExitRequested = false;
            }

            _pendingUpdate = update;
            _settings.LastUpdateCheckUtc = checkedAt;
            UpdateService.ResetReminderIfNewerVersion(_settings, update.Version);
            _settingsService.Save(_settings);
            UpdateTrayBadge();
        }
        else if (result.Status == UpdateCheckStatus.UpToDate)
        {
            _pendingUpdate = null;
            _preparedInstallerPath = null;
            _preparedUpdateVersion = null;
            _installOnExitRequested = false;
            _settings.LastUpdateCheckUtc = checkedAt;
            _settingsService.Save(_settings);
            UpdateTrayBadge();
        }

        _openSettingsWindow?.SetUpdateStatus(
            UpdateService.FormatCheckStatusText(result, UpdateService.GetCurrentAppVersion()));
        return result;
    }

    private async Task CheckForUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(6));
            await CheckForUpdatesIfDueAsync(isStartup: true);
        }
        catch
        {
            // Never surface background update check errors as crashes
        }
    }

    private async Task CheckForUpdatesIfDueAsync(bool isStartup)
    {
        if (_isShuttingDown || !_settings.AutoCheckUpdates)
            return;

        if (!isStartup && (DateTime.UtcNow - _settings.LastUpdateCheckUtc) < UpdateCheckWallClockInterval)
        {
            if (_pendingUpdate is not null)
            {
                if (_settings.AutoInstallUpdates)
                {
                    EnsureBackgroundDownloadStarted(_pendingUpdate);
                }

                await TryStartBackgroundSilentInstallIfReadyAsync();

                if (IsAppIdle && UpdateService.ShouldShowUpdateReminder(_settings, _pendingUpdate.Version, DateTime.UtcNow, isStartup: false))
                {
                    ShowUpdateToast(_pendingUpdate, isReady: IsPreparedFor(_pendingUpdate.Version));
                }
            }
            return;
        }

        try
        {
            UpdateCheckResult result = await CheckForUpdatesSharedAsync();
            if (_isShuttingDown || result.Status != UpdateCheckStatus.UpdateAvailable || result.Update is null)
                return;

            ReleaseUpdateInfo update = result.Update;
            if (_settings.AutoInstallUpdates)
            {
                EnsureBackgroundDownloadStarted(update);
            }

            if (IsAppIdle && UpdateService.ShouldShowUpdateReminder(_settings, update.Version, DateTime.UtcNow, isStartup))
            {
                ShowUpdateToast(update, isReady: IsPreparedFor(update.Version));
            }
        }
        catch
        {
            // Never surface background update check errors as crashes
        }
    }

    private void EnsureBackgroundDownloadStarted(ReleaseUpdateInfo update, bool force = false)
    {
        if (_isShuttingDown || (!force && !_settings.AutoInstallUpdates))
            return;

        if (IsPreparedFor(update.Version))
            return;

        if (_bgDownloadTask is { IsCompleted: false })
            return;

        _bgDownloadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _bgDownloadCts = cts;
        _bgDownloadTask = PreDownloadUpdateAsync(update, cts.Token);
    }

    private async Task PreDownloadUpdateAsync(ReleaseUpdateInfo update, CancellationToken ct)
    {
        try
        {
            string? path = await _updateService.TryGetVerifiedPreparedInstallerAsync(update, ct: ct);
            if (path is null)
            {
                path = await _updateService.DownloadAndVerifyInstallerAsync(
                    update,
                    progress: null,
                    customTempDir: null,
                    ct: ct);
            }

            if (ct.IsCancellationRequested || _isShuttingDown || _pendingUpdate?.Version != update.Version)
                return;

            _preparedInstallerPath = path;
            _preparedUpdateVersion = UpdateService.NormalizeVersion(update.Version);
            UpdateTrayBadge();

            await TryStartBackgroundSilentInstallIfReadyAsync();
        }
        catch (OperationCanceledException)
        {
            // Cancelled intentionally before interactive download or shutdown
        }
        catch (Exception ex)
        {
            LogUnhandledException(ex);
        }
    }

    private async Task CancelBackgroundDownloadAsync()
    {
        CancellationTokenSource? cts = _bgDownloadCts;
        Task? task = _bgDownloadTask;
        _bgDownloadCts = null;
        _bgDownloadTask = null;

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
        }

        if (task is not null)
        {
            try { await task; } catch { }
        }

        cts?.Dispose();
    }

    private async Task TryStartBackgroundSilentInstallIfReadyAsync()
    {
        if (_isShuttingDown
            || !_settings.AutoInstallUpdates
            || _installOnExitRequested
            || !IsAppIdle
            || _pendingUpdate is null)
        {
            return;
        }

        ReleaseUpdateInfo update = _pendingUpdate;
        if (_autoInstallBlockedVersion == update.Version)
            return;

        if (_settings.UpdateSnoozeUntilUtc.HasValue && DateTime.UtcNow < _settings.UpdateSnoozeUntilUtc.Value)
            return;

        if (!IsPreparedFor(update.Version))
            return;

        string? verified = await _updateService.TryGetVerifiedPreparedInstallerAsync(update);
        if (verified is null)
        {
            if (_pendingUpdate?.Version == update.Version)
            {
                _preparedInstallerPath = null;
                _preparedUpdateVersion = null;
                UpdateTrayBadge();
            }
            return;
        }

        if (_isShuttingDown
            || !_settings.AutoInstallUpdates
            || _installOnExitRequested
            || !IsAppIdle
            || _pendingUpdate?.Version != update.Version)
        {
            return;
        }

        TryLaunchSilentInstaller(verified, update.Version, relaunch: true, minimized: true);
    }

    private void ShowUpdateToast(ReleaseUpdateInfo update, bool isReady)
    {
        if (_isShuttingDown)
            return;

        UpdateService.RecordReminderShown(_settings, update.Version, DateTime.UtcNow);
        _settingsService.Save(_settings);

        UpdateToastWindow.ShowOrReplace(update, isReady, action =>
        {
            if (_isShuttingDown)
                return;

            switch (action)
            {
                case UpdateToastAction.Snooze:
                    _settings.UpdateSnoozeUntilUtc = DateTime.UtcNow.AddHours(2);
                    _settingsService.Save(_settings);
                    break;

                case UpdateToastAction.InstallOnExit:
                    _installOnExitRequested = true;
                    EnsureBackgroundDownloadStarted(update, force: true);
                    ShowNotification(
                        "Обновление запланировано",
                        "Установится тихо при выходе из ScreenSnap.",
                        ToastKind.Info,
                        null);
                    break;

                case UpdateToastAction.UpdateNow:
                    _ = TriggerInteractiveUpdateAsync(update);
                    break;
            }
        });
    }

    private async Task CheckForUpdatesInteractiveAsync()
    {
        if (_isShuttingDown)
            return;

        UpdateCheckResult result = await CheckForUpdatesSharedAsync();
        if (_isShuttingDown)
            return;

        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable when result.Update is not null:
                await TriggerInteractiveUpdateAsync(result.Update);
                break;
            case UpdateCheckStatus.UpToDate:
                ShowNotification(
                    "Обновлений нет",
                    UpdateService.FormatCheckStatusText(result, UpdateService.GetCurrentAppVersion()),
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

    private async Task TriggerInteractiveUpdateAsync(ReleaseUpdateInfo update)
    {
        if (_isShuttingDown)
            return;

        UpdateToastWindow.DismissCurrent();

        if (IsPreparedFor(update.Version))
        {
            string? verified = await _updateService.TryGetVerifiedPreparedInstallerAsync(update);
            if (_isShuttingDown)
                return;

            if (verified is not null)
            {
                if (!TryLaunchSilentInstaller(verified, update.Version, relaunch: true, minimized: false))
                {
                    ShowNotification(
                        "Не удалось запустить установщик",
                        "Запуск был отменён или заблокирован. Попробуйте позже.",
                        ToastKind.Warning,
                        null);
                }
                return;
            }

            _preparedInstallerPath = null;
            _preparedUpdateVersion = null;
            UpdateTrayBadge();
        }

        await CancelBackgroundDownloadAsync();
        if (_isShuttingDown)
            return;

        OpenUpdateDialog(update);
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

        var win = new UpdateDialogWindow(
            update,
            _updateService,
            installerPath => TryLaunchSilentInstaller(installerPath, update.Version, relaunch: true, minimized: false),
            beforeDownloadAsync: CancelBackgroundDownloadAsync);
        if (_openSettingsWindow is not null && _openSettingsWindow.IsVisible)
        {
            win.Owner = _openSettingsWindow;
        }
        _openUpdateWindow = win;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openUpdateWindow, win))
                _openUpdateWindow = null;
            OnPossiblyReturnedToIdle();
        };
        win.Show();
        win.Activate();
    }

    private bool TryLaunchSilentInstaller(string installerPath, Version updateVersion, bool relaunch, bool minimized)
    {
        if (_isShuttingDown)
            return false;

        try
        {
            ProcessStartInfo psi = UpdateService.CreateSilentUpdateProcessStartInfo(installerPath, relaunch, minimized);
            Process? started = Process.Start(psi);
            if (started is null)
            {
                _autoInstallBlockedVersion = UpdateService.NormalizeVersion(updateVersion);
                return false;
            }
        }
        catch (Exception ex)
        {
            _autoInstallBlockedVersion = UpdateService.NormalizeVersion(updateVersion);
            LogUnhandledException(ex);
            return false;
        }

        _isShuttingDown = true;
        CloseOwnedWindows();
        DisposeServicesAndMutex();
        Shutdown();
        return true;
    }

    private void CloseOwnedWindows()
    {
        UpdateToastWindow.DismissCurrent();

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
        if (_powerModeSubscribed)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _powerModeSubscribed = false;
        }

        ThemeService.StopSystemThemeMonitoring();
        _postTaskReminderTimer?.Stop();
        _postTaskReminderTimer = null;
        _idleMemoryTrimTimer?.Stop();
        _idleMemoryTrimTimer = null;
        _updateCheckTimer?.Stop();
        _updateCheckTimer = null;
        try { _bgDownloadCts?.Cancel(); } catch { }
        _bgDownloadCts?.Dispose();
        _bgDownloadCts = null;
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

        if (_pendingUpdate is not null
            && (_settings.AutoInstallUpdates || _installOnExitRequested)
            && _autoInstallBlockedVersion != _pendingUpdate.Version
            && IsPreparedFor(_pendingUpdate.Version)
            && !string.IsNullOrWhiteSpace(_preparedInstallerPath))
        {
            if (TryLaunchSilentInstaller(_preparedInstallerPath, _pendingUpdate.Version, relaunch: false, minimized: false))
                return;
        }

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
