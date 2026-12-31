using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;
using CaptureMode = ScreenSnap.Models.CaptureMode;

namespace ScreenSnap.Windows;

public partial class TrayPopupWindow : Window
{
    private const int MaxRecentThumbnails = 3;

    private readonly AppSettings _settings;
    private readonly ScreenshotHistoryService _historyService;
    private readonly Action<CaptureMode> _onCaptureRequested;
    private readonly Action _onHistoryRequested;
    private readonly Action _onOpenFolderRequested;
    private readonly Action _onToggleTheme;
    private readonly Action _onSettingsRequested;
    private readonly Action _onExitRequested;
    private readonly Action<BitmapSource> _onEditRequested;
    private readonly Action<string, string, ToastKind, string?> _onNotify;
    private readonly ReleaseUpdateInfo? _availableUpdate;
    private readonly Action<ReleaseUpdateInfo>? _onUpdateRequested;
    private readonly bool _isUpdateReady;
    private readonly Action? _onRepeatRegionRequested;
    private readonly Action<int>? _onDelayChanged;
    private bool _isClosing;

    public bool AutoPositionNearCursor { get; set; } = true;
    public bool ClosedByDeactivation { get; private set; }

    public TrayPopupWindow(
        AppSettings settings,
        ScreenshotHistoryService historyService,
        Action<CaptureMode> onCaptureRequested,
        Action onHistoryRequested,
        Action onOpenFolderRequested,
        Action onToggleTheme,
        Action onSettingsRequested,
        Action onExitRequested,
        Action<BitmapSource> onEditRequested,
        Action<string, string, ToastKind, string?> onNotify,
        ReleaseUpdateInfo? availableUpdate = null,
        Action<ReleaseUpdateInfo>? onUpdateRequested = null,
        bool isUpdateReady = false,
        Action? onRepeatRegionRequested = null,
        Action<int>? onDelayChanged = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(historyService);
        ArgumentNullException.ThrowIfNull(onCaptureRequested);
        ArgumentNullException.ThrowIfNull(onHistoryRequested);
        ArgumentNullException.ThrowIfNull(onOpenFolderRequested);
        ArgumentNullException.ThrowIfNull(onToggleTheme);
        ArgumentNullException.ThrowIfNull(onSettingsRequested);
        ArgumentNullException.ThrowIfNull(onExitRequested);
        ArgumentNullException.ThrowIfNull(onEditRequested);
        ArgumentNullException.ThrowIfNull(onNotify);

        InitializeComponent();

        _settings = settings;
        _historyService = historyService;
        _onCaptureRequested = onCaptureRequested;
        _onHistoryRequested = onHistoryRequested;
        _onOpenFolderRequested = onOpenFolderRequested;
        _onToggleTheme = onToggleTheme;
        _onSettingsRequested = onSettingsRequested;
        _onExitRequested = onExitRequested;
        _onEditRequested = onEditRequested;
        _onNotify = onNotify;
        _availableUpdate = availableUpdate;
        _onUpdateRequested = onUpdateRequested;
        _isUpdateReady = isUpdateReady;
        _onRepeatRegionRequested = onRepeatRegionRequested;
        _onDelayChanged = onDelayChanged;

        ApplyHotkeyLabels();
        ApplyExtraModeControls();
        UpdateThemeIcon(ThemeService.IsDark);
        ApplyUpdateBanner();
        PopulateRecentThumbnails();

        ThemeService.ThemeChanged += OnThemeChanged;
        Loaded += OnLoaded;
        Deactivated += OnWindowDeactivated;
        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closed += OnWindowClosed;
    }

    public static Point CalculatePopupPosition(
        POINT cursorPhysical,
        RECT monitorWorkPhysical,
        double scaleX,
        double scaleY,
        double popupWidthDip,
        double popupHeightDip,
        double marginDip = 8.0)
    {
        double sx = double.IsFinite(scaleX) && scaleX > 0 ? scaleX : 1.0;
        double sy = double.IsFinite(scaleY) && scaleY > 0 ? scaleY : 1.0;

        double workLeft = monitorWorkPhysical.Left / sx;
        double workTop = monitorWorkPhysical.Top / sy;
        double workRight = monitorWorkPhysical.Right / sx;
        double workBottom = monitorWorkPhysical.Bottom / sy;

        double cursorX = cursorPhysical.X / sx;
        double cursorY = cursorPhysical.Y / sy;

        double desiredLeft = cursorX - (popupWidthDip / 2.0);
        double minLeft = workLeft + marginDip;
        double maxLeft = Math.Max(minLeft, workRight - popupWidthDip - marginDip);
        double left = Math.Clamp(desiredLeft, minLeft, maxLeft);

        double workCenterY = (workTop + workBottom) / 2.0;
        double desiredTop = cursorY >= workCenterY
            ? workBottom - popupHeightDip - marginDip
            : workTop + marginDip;

        double minTop = workTop + marginDip;
        double maxTop = Math.Max(minTop, workBottom - popupHeightDip - marginDip);
        double top = Math.Clamp(desiredTop, minTop, maxTop);

        return new Point(left, top);
    }

    private void ApplyExtraModeControls()
    {
        RepeatRegionButton.IsEnabled = _settings.HasLastRegion;
        int d = _settings.CaptureDelaySeconds;
        Delay0Btn.IsChecked = d == 0;
        Delay3Btn.IsChecked = d == 3;
        Delay5Btn.IsChecked = d == 5;
        Delay10Btn.IsChecked = d == 10;
    }

    private void OnRepeatRegionClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onRepeatRegionRequested?.Invoke();
    }

    private void OnScrollingCaptureClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onCaptureRequested(CaptureMode.Scrolling);
    }

    private void OnDelayPillClick(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.ToggleButton tb && int.TryParse(tb.Tag?.ToString(), out int sec))
        {
            _settings.CaptureDelaySeconds = sec;
            ApplyExtraModeControls();
            _onDelayChanged?.Invoke(sec);
        }
    }

    private void ApplyHotkeyLabels()
    {
        RegionHotkeyText.Text = FormatBinding(_settings.RegionHotkey);
        WindowPickerHotkeyText.Text = FormatBinding(_settings.WindowPickerHotkey);
        ActiveWindowHotkeyText.Text = FormatBinding(_settings.ActiveWindowHotkey);
        FullScreenHotkeyText.Text = FormatBinding(_settings.FullScreenHotkey);
    }

    private static string FormatBinding(HotkeyBinding binding) =>
        binding is null || binding.IsEmpty ? "Не назначено" : binding.DisplayText;

    private void UpdateThemeIcon(bool isDark)
    {
        string iconKey = isDark ? "IconSun" : "IconMoon";
        if (TryFindResource(iconKey) is Geometry geo)
        {
            ThemeToggleIcon.Data = geo;
        }
        ThemeToggleButton.ToolTip = isDark
            ? "Переключить на светлую тему"
            : "Переключить на тёмную тему";
    }

    private void ApplyUpdateBanner()
    {
        if (_availableUpdate is not null && _onUpdateRequested is not null)
        {
            string ver = UpdateService.FormatVersion(_availableUpdate.Version);
            if (_isUpdateReady)
            {
                UpdateBannerText.Text = $"Обновление v{ver} готово";
                UpdateBannerActionText.Text = "Установить сейчас →";
            }
            else
            {
                UpdateBannerText.Text = $"Доступно обновление v{ver}";
                UpdateBannerActionText.Text = "Обновить →";
            }
            UpdateBannerButton.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateBannerButton.Visibility = Visibility.Collapsed;
        }
    }

    private void OnUpdateBannerClick(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null || _onUpdateRequested is null)
            return;

        Dismiss();
        _onUpdateRequested(_availableUpdate);
    }

    private void PopulateRecentThumbnails()
    {
        RecentThumbnailsGrid.Children.Clear();
        IReadOnlyList<ScreenshotHistoryEntry> entries = _historyService.GetEntries();
        if (entries.Count == 0)
        {
            RecentSection.Visibility = Visibility.Collapsed;
            return;
        }

        RecentSection.Visibility = Visibility.Visible;
        foreach (ScreenshotHistoryEntry entry in entries.Take(MaxRecentThumbnails))
        {
            RecentThumbnailsGrid.Children.Add(CreateThumbnailCard(entry));
        }
    }

    private Border CreateThumbnailCard(ScreenshotHistoryEntry entry)
    {
        var card = new Border
        {
            Height = 58,
            Margin = new Thickness(3, 0, 3, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Cursor = Cursors.Hand,
            Tag = entry,
            ToolTip = $"{entry.PixelWidth} × {entry.PixelHeight} — ЛКМ: копировать, ПКМ: в редактор"
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgViewportBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");

        card.MouseEnter += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        card.MouseLeave += (_, _) => card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        card.MouseLeftButtonUp += OnThumbnailLeftClick;
        card.MouseRightButtonUp += OnThumbnailRightClick;

        var grid = new Grid();
        BitmapSource? thumb = _historyService.LoadThumbnail(entry, decodePixelWidth: 160);
        if (thumb is not null)
        {
            var img = new Image
            {
                Source = thumb,
                Stretch = Stretch.UniformToFill
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            grid.Children.Add(img);
        }

        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 1, 4, 1)
        };
        badge.SetResourceReference(Border.BackgroundProperty, "OverlayBadgeBgBrush");

        var timeText = new TextBlock
        {
            Text = entry.CreatedAt.ToString("HH:mm", CultureInfo.InvariantCulture),
            FontSize = 10,
            FontWeight = FontWeights.Medium
        };
        timeText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        badge.Child = timeText;
        grid.Children.Add(badge);

        card.Child = grid;
        return card;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (AutoPositionNearCursor)
        {
            NativeMethods.GetMonitorWorkAreaAndDpiAtCursor(
                out POINT cursor,
                out RECT workArea,
                out double scaleX,
                out double scaleY);

            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 320;
            Point pos = CalculatePopupPosition(cursor, workArea, scaleX, scaleY, w, h, marginDip: 2.0);
            Left = pos.X;
            Top = pos.Y;

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.SetForegroundWindow(hwnd);
            }
            Activate();

            Opacity = 0;
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110));
            BeginAnimation(OpacityProperty, fadeIn);
        }
    }

    private void OnThemeChanged(object? sender, bool isDark)
    {
        if (_isClosing) return;
        UpdateThemeIcon(isDark);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_isClosing || !AutoPositionNearCursor)
            return;

        ClosedByDeactivation = true;
        Dismiss();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosing = true;
        ThemeService.ThemeChanged -= OnThemeChanged;
        RecentThumbnailsGrid.Children.Clear();
    }

    private void Dismiss()
    {
        if (_isClosing) return;
        _isClosing = true;
        try
        {
            Close();
        }
        catch
        {
            // Ignore double-close edge cases
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Dismiss();

    private void OnRegionCaptureClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onCaptureRequested(CaptureMode.Region);
    }

    private void OnWindowPickerCaptureClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onCaptureRequested(CaptureMode.WindowPicker);
    }

    private void OnActiveWindowCaptureClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onCaptureRequested(CaptureMode.ActiveWindow);
    }

    private void OnFullScreenCaptureClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onCaptureRequested(CaptureMode.FullScreen);
    }

    private void OnHistoryClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onHistoryRequested();
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onOpenFolderRequested();
    }

    private void OnThemeToggleClick(object sender, RoutedEventArgs e)
    {
        // Keep popup open so the user sees the live theme transition
        _onToggleTheme();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onSettingsRequested();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Dismiss();
        _onExitRequested();
    }

    private void OnThumbnailLeftClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: ScreenshotHistoryEntry entry })
            return;

        Dismiss();
        BitmapSource? full = _historyService.LoadFullImage(entry);
        if (full is null)
        {
            _onNotify("Файл не найден", "Снимок в истории больше не доступен на диске.", ToastKind.Warning, null);
            return;
        }

        if (ImageExportService.CopyToClipboard(full))
            _onNotify("Скопировано в буфер", $"{full.PixelWidth} × {full.PixelHeight} пикс.", ToastKind.Success, null);
        else
            _onNotify("Ошибка буфера", "Не удалось скопировать изображение.", ToastKind.Warning, null);
    }

    private void OnThumbnailRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: ScreenshotHistoryEntry entry })
            return;

        Dismiss();
        BitmapSource? full = _historyService.LoadFullImage(entry);
        if (full is null)
        {
            _onNotify("Файл не найден", "Снимок в истории больше не доступен на диске.", ToastKind.Warning, null);
            return;
        }

        _onEditRequested(full);
    }
}
