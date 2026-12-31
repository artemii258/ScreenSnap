using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ScreenSnap.Annotations;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;
using CaptureMode = ScreenSnap.Models.CaptureMode;

namespace ScreenSnap.Windows;

public enum OverlayAction
{
    Cancel,
    Edit,
    Copy,
    Save,
    Pin
}

public sealed record OverlayResult(
    OverlayAction Action,
    BitmapSource? Image,
    RECT PhysicalBounds);

public partial class CaptureOverlayWindow : Window
{
    private const double MinSelectionPx = 4.0;
    private const double HandleRadius = 5.5;
    private const double HandleHitRadius = 10.0;

    private BitmapSource? _capturedImage;
    private readonly RECT _virtualBounds;
    private readonly IReadOnlyList<WindowInfo> _windows;
    private readonly AppSettings _settings;

    private readonly bool _isScrollingMode;
    private bool _isWindowPickerMode;
    private bool _isDrawing;
    private bool _isAdjusting;
    private bool _hasSelection;
    private bool _completed;
    private bool _handlingLostCapture;

    private Point _dragStart;
    private Rect _selectionCanvasRect = Rect.Empty;
    private Rect _adjustStartRect = Rect.Empty;
    private ResizeHandle _activeHandle = ResizeHandle.None;
    private WindowInfo? _hoveredWindow;

    // Drawing elements on OverlayCanvas
    private readonly Image _bgImage;
    private readonly Rectangle _dimTop;
    private readonly Rectangle _dimBottom;
    private readonly Rectangle _dimLeft;
    private readonly Rectangle _dimRight;
    private readonly Rectangle _selectionBorder;
    private readonly Ellipse[] _handleDots = new Ellipse[8];

    internal Rect CurrentSelectionCanvasRect => _selectionCanvasRect;
    internal bool IsDrawing => _isDrawing;

    public event EventHandler<OverlayResult>? Completed;

    public CaptureOverlayWindow(
        CapturedScreen captured,
        IReadOnlyList<WindowInfo> windows,
        CaptureMode initialMode,
        AppSettings settings)
    {
        InitializeComponent();

        _capturedImage = captured.Image;
        _virtualBounds = captured.VirtualBounds;
        _windows = windows;
        _settings = settings;
        _isScrollingMode = initialMode == CaptureMode.Scrolling;
        _isWindowPickerMode = initialMode == CaptureMode.WindowPicker;

        if (_isScrollingMode)
        {
            ModeRegionRadio.Visibility = Visibility.Collapsed;
            ModeWindowRadio.Visibility = Visibility.Collapsed;
            ModeHintText.Text = "Выделите область для прокрутки · Esc — выход";
        }
        else
        {
            ModeRegionRadio.IsChecked = !_isWindowPickerMode;
            ModeWindowRadio.IsChecked = _isWindowPickerMode;
        }

        // Build lightweight visual layer inside OverlayCanvas
        _bgImage = new Image
        {
            Source = _capturedImage,
            Stretch = Stretch.Fill,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(_bgImage, BitmapScalingMode.NearestNeighbor);
        OverlayCanvas.Children.Add(_bgImage);

        var dimBrush = new SolidColorBrush(Color.FromArgb(128, 8, 12, 22));
        dimBrush.Freeze();
        _dimTop = CreateDimRect(dimBrush);
        _dimBottom = CreateDimRect(dimBrush);
        _dimLeft = CreateDimRect(dimBrush);
        _dimRight = CreateDimRect(dimBrush);
        OverlayCanvas.Children.Add(_dimTop);
        OverlayCanvas.Children.Add(_dimBottom);
        OverlayCanvas.Children.Add(_dimLeft);
        OverlayCanvas.Children.Add(_dimRight);

        _selectionBorder = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            StrokeThickness = 2.0,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        OverlayCanvas.Children.Add(_selectionBorder);

        var handleStroke = new SolidColorBrush(Color.FromRgb(56, 189, 248));
        handleStroke.Freeze();
        for (int i = 0; i < 8; i++)
        {
            var dot = new Ellipse
            {
                Width = HandleRadius * 2,
                Height = HandleRadius * 2,
                Fill = Brushes.White,
                Stroke = handleStroke,
                StrokeThickness = 1.75,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            _handleDots[i] = dot;
            OverlayCanvas.Children.Add(dot);
        }

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += (_, _) => LayoutVisuals();
        OverlayCanvas.MouseLeftButtonDown += OnCanvasMouseDown;
        OverlayCanvas.MouseMove += OnCanvasMouseMove;
        OverlayCanvas.MouseLeftButtonUp += OnCanvasMouseUp;
        OverlayCanvas.LostMouseCapture += OnCanvasLostMouseCapture;
        MouseRightButtonDown += OnRightMouseDown;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private static Rectangle CreateDimRect(Brush fill)
    {
        var rect = new Rectangle
        {
            Fill = fill,
            IsHitTestVisible = false,
            SnapsToDevicePixels = true,
            Visibility = Visibility.Collapsed
        };
        RenderOptions.SetEdgeMode(rect, EdgeMode.Aliased);
        return rect;
    }

    private HwndSource? _hwndSource;

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
        }
        ApplyExactVirtualScreenBounds();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Ignore WM_DPICHANGED while spanning mixed-DPI monitors so WPF never resizes/shifts the full-desktop overlay
        if (msg == NativeConstants.WM_DPICHANGED)
        {
            handled = true;
            return IntPtr.Zero;
        }
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        _bgImage.Source = null;
        OverlayCanvas.Children.Clear();
        _capturedImage = null;
        _hoveredWindow = null;
        if (!_completed)
        {
            Completed = null;
        }
        base.OnClosed(e);
    }

    private void OnCanvasLostMouseCapture(object sender, MouseEventArgs e)
    {
        HandleLostMouseCapture(Mouse.LeftButton == MouseButtonState.Pressed);
    }

    internal void HandleLostMouseCapture(bool isLeftButtonStillPressed)
    {
        if (_completed || _handlingLostCapture)
            return;

        _handlingLostCapture = true;
        try
        {
            if (_isDrawing)
            {
                if (isLeftButtonStillPressed && IsVisible)
                {
                    // Spurious capture drop (e.g. first-click window activation on Windows with ForegroundLockTimeout).
                    // Keep active selection intact; do NOT call CaptureMouse synchronously inside WM_CAPTURECHANGED.
                    // Capture is re-acquired cleanly on the next MouseMove while the left button is pressed.
                    return;
                }

                FinalizeDrawingSelection(Mouse.GetPosition(OverlayCanvas));
                return;
            }

            if (_isAdjusting)
            {
                if (isLeftButtonStillPressed && IsVisible)
                {
                    return;
                }

                _isAdjusting = false;
                _activeHandle = ResizeHandle.None;
                UpdateSelectionVisual();
                PositionQuickToolbar();
                QuickToolbar.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _handlingLostCapture = false;
        }
    }

    internal void BeginSelectionDragForTest(Point start)
    {
        _dragStart = start;
        _isDrawing = true;
        _hasSelection = false;
        _selectionCanvasRect = new Rect(start, new Size(0, 0));
        ModeSwitcherPanel.Visibility = Visibility.Collapsed;
        UpdateSelectionVisual();
    }

    internal void UpdateSelectionDragForTest(Point current)
    {
        if (!_isDrawing) return;
        _selectionCanvasRect = CoordinateMapper.ClampRect(
            CoordinateMapper.NormalizeRect(_dragStart, current),
            OverlayCanvas.ActualWidth,
            OverlayCanvas.ActualHeight);
        UpdateSelectionVisual();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Re-apply after WPF layout completes to prevent PerMonitorV2 auto-resizing across mixed DPI monitors
        ApplyExactVirtualScreenBounds();
        if (ShowActivated)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.ForceForegroundWindow(hwnd);
            }
            Activate();
            Focus();
            Keyboard.Focus(this);

            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                if (_completed || !IsVisible || IsActive || !ShowActivated)
                    return;

                IntPtr h = new WindowInteropHelper(this).Handle;
                if (h != IntPtr.Zero)
                {
                    NativeMethods.ForceForegroundWindow(h);
                }
                Activate();
            }));
        }

        LayoutVisuals();
        PositionModeSwitcherOnActiveMonitor();

        // Trigger initial cursor preview / window highlight only if user hasn't started dragging already
        if (!_isDrawing && !_hasSelection && NativeMethods.GetCursorPos(out POINT pt))
        {
            Point canvasPt = VirtualToCanvasPoint(pt);
            UpdateHoverPreview(canvasPt);
        }
    }

    private void ApplyExactVirtualScreenBounds()
    {
        RECT v = _virtualBounds;
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && !v.IsEmpty)
        {
            NativeMethods.SetWindowPos(
                hwnd,
                NativeConstants.HWND_TOPMOST,
                v.Left,
                v.Top,
                v.Width,
                v.Height,
                NativeConstants.SWP_SHOWWINDOW);
        }
    }

    private Rect GetMonitorCanvasRectForCanvasPoint(Point canvasPos)
    {
        double w = OverlayCanvas.ActualWidth;
        double h = OverlayCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return Rect.Empty;

        POINT phys = CoordinateMapper.CanvasPointToVirtualScreenPoint(canvasPos, w, h, _virtualBounds);
        IntPtr hMon = NativeMethods.MonitorFromPoint(phys, NativeConstants.MONITOR_DEFAULTTONEAREST);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        RECT monRect = NativeMethods.GetMonitorInfo(hMon, ref mi) && !mi.rcMonitor.IsEmpty
            ? mi.rcMonitor
            : _virtualBounds;

        Rect monCanvas = CoordinateMapper.VirtualRectToCanvasRect(monRect, _virtualBounds, w, h);
        return monCanvas.IsEmpty ? new Rect(0, 0, w, h) : monCanvas;
    }

    private void PositionModeSwitcherOnActiveMonitor()
    {
        double w = OverlayCanvas.ActualWidth;
        double h = OverlayCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;

        NativeMethods.GetCursorPos(out POINT cursor);
        Rect monCanvas = GetMonitorCanvasRectForCanvasPoint(VirtualToCanvasPoint(cursor));
        if (monCanvas.IsEmpty)
            monCanvas = new Rect(0, 0, w, h);

        ModeSwitcherPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double sw = ModeSwitcherPanel.DesiredSize.Width;

        double left = monCanvas.Left + (monCanvas.Width - sw) / 2.0;
        double top = monCanvas.Top + 18.0;
        ModeSwitcherPanel.Margin = new Thickness(
            Math.Clamp(left, monCanvas.Left + 8, Math.Max(monCanvas.Left + 8, monCanvas.Right - sw - 8)),
            Math.Clamp(top, monCanvas.Top + 8, Math.Max(monCanvas.Top + 8, monCanvas.Bottom - 50)),
            0, 0);
    }

    private void LayoutVisuals()
    {
        double w = OverlayCanvas.ActualWidth;
        double h = OverlayCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;

        _bgImage.Width = w;
        _bgImage.Height = h;
        Canvas.SetLeft(_bgImage, 0);
        Canvas.SetTop(_bgImage, 0);

        UpdateSelectionVisual();
    }

    private Point VirtualToCanvasPoint(POINT pt)
    {
        RECT v = _virtualBounds;
        double w = OverlayCanvas.ActualWidth;
        double h = OverlayCanvas.ActualHeight;
        if (v.Width <= 0 || v.Height <= 0 || w <= 0 || h <= 0) return new Point(0, 0);

        return new Point(
            Math.Clamp((pt.X - v.Left) * w / v.Width, 0, w),
            Math.Clamp((pt.Y - v.Top) * h / v.Height, 0, h));
    }

    private void OnModeSwitchClick(object sender, RoutedEventArgs e)
    {
        bool windowMode = ModeWindowRadio.IsChecked == true;
        SetWindowPickerMode(windowMode);
    }

    private void SetWindowPickerMode(bool windowMode)
    {
        _isWindowPickerMode = windowMode;
        ModeRegionRadio.IsChecked = !windowMode;
        ModeWindowRadio.IsChecked = windowMode;

        // Clear any locked selection when toggling mode
        _hasSelection = false;
        _isDrawing = false;
        _isAdjusting = false;
        _selectionCanvasRect = Rect.Empty;
        QuickToolbar.Visibility = Visibility.Collapsed;
        ModeSwitcherPanel.Visibility = Visibility.Visible;
        Cursor = windowMode ? Cursors.Hand : Cursors.Cross;

        Point pos = Mouse.GetPosition(OverlayCanvas);
        UpdateHoverPreview(pos);
    }

    private void OnCanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ShowActivated && !IsActive)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.ForceForegroundWindow(hwnd);
            }
            Activate();
        }

        Point pos = e.GetPosition(OverlayCanvas);

        if (_hasSelection)
        {
            if (e.ClickCount == 2 && _selectionCanvasRect.Contains(pos))
            {
                FinishWithAction(OverlayAction.Edit);
                e.Handled = true;
                return;
            }

            ResizeHandle handle = HitTestHandle(pos, _selectionCanvasRect);
            if (handle != ResizeHandle.None)
            {
                _activeHandle = handle;
                _adjustStartRect = _selectionCanvasRect;
                _dragStart = pos;
                _isAdjusting = true;
                QuickToolbar.Visibility = Visibility.Collapsed;
                OverlayCanvas.CaptureMouse();
                e.Handled = true;
                return;
            }

            if (_selectionCanvasRect.Contains(pos))
            {
                _activeHandle = ResizeHandle.Move;
                _adjustStartRect = _selectionCanvasRect;
                _dragStart = pos;
                _isAdjusting = true;
                QuickToolbar.Visibility = Visibility.Collapsed;
                OverlayCanvas.CaptureMouse();
                e.Handled = true;
                return;
            }

            // Clicking outside current selection starts a fresh drag / picks another window
            _hasSelection = false;
            QuickToolbar.Visibility = Visibility.Collapsed;
        }

        if (_isWindowPickerMode)
        {
            if (_hoveredWindow is not null)
            {
                _selectionCanvasRect = CoordinateMapper.VirtualRectToCanvasRect(
                    _hoveredWindow.Bounds,
                    _virtualBounds,
                    OverlayCanvas.ActualWidth,
                    OverlayCanvas.ActualHeight);
                _hasSelection = true;
                UpdateSelectionVisual();
                HandleSelectionComplete();
            }
            e.Handled = true;
            return;
        }

        _dragStart = pos;
        _isDrawing = true;
        _selectionCanvasRect = new Rect(pos, new Size(0, 0));
        ModeSwitcherPanel.Visibility = Visibility.Collapsed;
        OverlayCanvas.CaptureMouse();
        UpdateSelectionVisual();
        e.Handled = true;
    }

    private void OnCanvasMouseMove(object sender, MouseEventArgs e)
    {
        Point pos = e.GetPosition(OverlayCanvas);
        double w = OverlayCanvas.ActualWidth;
        double h = OverlayCanvas.ActualHeight;

        if (_isDrawing)
        {
            if (e.LeftButton == MouseButtonState.Released)
            {
                FinalizeDrawingSelection(pos);
                return;
            }

            if (!OverlayCanvas.IsMouseCaptured)
            {
                OverlayCanvas.CaptureMouse();
            }

            _selectionCanvasRect = CoordinateMapper.ClampRect(
                CoordinateMapper.NormalizeRect(_dragStart, pos), w, h);
            UpdateSelectionVisual();
            return;
        }

        if (_isAdjusting)
        {
            if (e.LeftButton == MouseButtonState.Released)
            {
                _isAdjusting = false;
                _activeHandle = ResizeHandle.None;
                if (OverlayCanvas.IsMouseCaptured)
                {
                    OverlayCanvas.ReleaseMouseCapture();
                }
                UpdateSelectionVisual();
                PositionQuickToolbar();
                QuickToolbar.Visibility = Visibility.Visible;
                return;
            }

            if (!OverlayCanvas.IsMouseCaptured)
            {
                OverlayCanvas.CaptureMouse();
            }

            if (_activeHandle == ResizeHandle.Move)
            {
                Vector delta = pos - _dragStart;
                double x = Math.Clamp(_adjustStartRect.X + delta.X, 0, Math.Max(0, w - _adjustStartRect.Width));
                double y = Math.Clamp(_adjustStartRect.Y + delta.Y, 0, Math.Max(0, h - _adjustStartRect.Height));
                _selectionCanvasRect = new Rect(x, y, _adjustStartRect.Width, _adjustStartRect.Height);
            }
            else
            {
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                _selectionCanvasRect = CoordinateMapper.ClampRect(
                    AnnotationItem.ApplyRectResize(_adjustStartRect, _activeHandle, pos, shift), w, h);
            }
            UpdateSelectionVisual();
            return;
        }

        if (_hasSelection)
        {
            ResizeHandle handle = HitTestHandle(pos, _selectionCanvasRect);
            Cursor = handle != ResizeHandle.None
                ? CursorForHandle(handle)
                : _selectionCanvasRect.Contains(pos) ? Cursors.SizeAll : Cursors.Cross;
            return;
        }

        UpdateHoverPreview(pos);
    }

    private void OnCanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDrawing)
        {
            FinalizeDrawingSelection(e.GetPosition(OverlayCanvas));
            e.Handled = true;
            return;
        }

        if (_isAdjusting)
        {
            _isAdjusting = false;
            _activeHandle = ResizeHandle.None;
            OverlayCanvas.ReleaseMouseCapture();
            UpdateSelectionVisual();
            PositionQuickToolbar();
            QuickToolbar.Visibility = Visibility.Visible;
            e.Handled = true;
        }
    }

    private void FinalizeDrawingSelection(Point fallbackHoverPos)
    {
        _isDrawing = false;
        if (OverlayCanvas.IsMouseCaptured)
        {
            OverlayCanvas.ReleaseMouseCapture();
        }

        Int32Rect pixelRect = GetSelectionPixelRect();
        if (pixelRect.IsEmpty || pixelRect.Width < MinSelectionPx || pixelRect.Height < MinSelectionPx)
        {
            _selectionCanvasRect = Rect.Empty;
            _hasSelection = false;
            ModeSwitcherPanel.Visibility = Visibility.Visible;
            UpdateSelectionVisual();
            UpdateHoverPreview(fallbackHoverPos);
            return;
        }

        _hasSelection = true;
        UpdateSelectionVisual();
        HandleSelectionComplete();
    }

    private void HandleSelectionComplete()
    {
        if (_isScrollingMode)
        {
            FinishWithAction(OverlayAction.Edit);
            return;
        }

        switch (_settings.AfterRegionCapture)
        {
            case AfterCaptureAction.OpenEditor:
                FinishWithAction(OverlayAction.Edit);
                break;

            case AfterCaptureAction.CopyToClipboard:
                FinishWithAction(OverlayAction.Copy);
                break;

            case AfterCaptureAction.SaveToFile:
                FinishWithAction(OverlayAction.Save);
                break;

            default:
                ModeSwitcherPanel.Visibility = Visibility.Visible;
                PositionQuickToolbar();
                QuickToolbar.Visibility = Visibility.Visible;
                break;
        }
    }

    private void UpdateHoverPreview(Point canvasPos)
    {
        if (_isWindowPickerMode)
        {
            POINT phys = CoordinateMapper.CanvasPointToVirtualScreenPoint(
                canvasPos,
                OverlayCanvas.ActualWidth,
                OverlayCanvas.ActualHeight,
                _virtualBounds);

            _hoveredWindow = WindowEnumerator.FindWindowAtPoint(_windows, phys.X, phys.Y);
            if (_hoveredWindow is not null)
            {
                _selectionCanvasRect = CoordinateMapper.VirtualRectToCanvasRect(
                    _hoveredWindow.Bounds,
                    _virtualBounds,
                    OverlayCanvas.ActualWidth,
                    OverlayCanvas.ActualHeight);
            }
            else
            {
                _selectionCanvasRect = Rect.Empty;
            }
            UpdateSelectionVisual(showWindowTitle: _hoveredWindow?.Title);
            return;
        }

        // Clean region selection mode without pixel magnifier
        _selectionCanvasRect = Rect.Empty;
        UpdateSelectionVisual();
    }

    private static void PositionDimRect(Rectangle rect, double left, double top, double width, double height)
    {
        if (width <= 0 || height <= 0)
        {
            rect.Visibility = Visibility.Collapsed;
            return;
        }

        Canvas.SetLeft(rect, left);
        Canvas.SetTop(rect, top);
        rect.Width = width;
        rect.Height = height;
        rect.Visibility = Visibility.Visible;
    }

    private void UpdateSelectionVisual(string? showWindowTitle = null)
    {
        double w = OverlayCanvas.ActualWidth;
        double h = OverlayCanvas.ActualHeight;
        if (w <= 0 || h <= 0) return;

        if (_selectionCanvasRect.IsEmpty || _selectionCanvasRect.Width < 1 || _selectionCanvasRect.Height < 1)
        {
            PositionDimRect(_dimTop, 0, 0, w, h);
            _dimBottom.Visibility = Visibility.Collapsed;
            _dimLeft.Visibility = Visibility.Collapsed;
            _dimRight.Visibility = Visibility.Collapsed;
            _selectionBorder.Visibility = Visibility.Collapsed;
            SizeBadge.Visibility = Visibility.Collapsed;
            foreach (var dot in _handleDots) dot.Visibility = Visibility.Collapsed;
            return;
        }

        Rect r = CoordinateMapper.ClampRect(_selectionCanvasRect, w, h);
        PositionDimRect(_dimTop, 0, 0, w, r.Top);
        PositionDimRect(_dimBottom, 0, r.Bottom, w, Math.Max(0, h - r.Bottom));
        PositionDimRect(_dimLeft, 0, r.Top, r.Left, r.Height);
        PositionDimRect(_dimRight, r.Right, r.Top, Math.Max(0, w - r.Right), r.Height);

        Canvas.SetLeft(_selectionBorder, r.Left);
        Canvas.SetTop(_selectionBorder, r.Top);
        _selectionBorder.Width = r.Width;
        _selectionBorder.Height = r.Height;
        _selectionBorder.Visibility = Visibility.Visible;

        // Size / Window title badge
        Int32Rect pxRect = GetSelectionPixelRect();
        string badgeLabel = !string.IsNullOrWhiteSpace(showWindowTitle)
            ? $"{Truncate(showWindowTitle, 36)} · {pxRect.Width} × {pxRect.Height}"
            : $"{pxRect.Width} × {pxRect.Height}";
        SizeBadgeText.Text = badgeLabel;
        SizeBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double bw = SizeBadge.DesiredSize.Width;
        double bh = SizeBadge.DesiredSize.Height;

        Rect mon = GetMonitorCanvasRectForCanvasPoint(_selectionCanvasRect.TopLeft);
        double bx = Math.Clamp(_selectionCanvasRect.Left, mon.Left + 6, Math.Max(mon.Left + 6, mon.Right - bw - 6));
        double by = _selectionCanvasRect.Top - bh - 6;
        if (by < mon.Top + 6) by = _selectionCanvasRect.Top + 6;
        SizeBadge.Margin = new Thickness(bx, by, 0, 0);
        SizeBadge.Visibility = Visibility.Visible;

        // Show 8 resize handles only once selection is locked
        if (_hasSelection)
        {
            Point[] pts = GetHandlePoints(_selectionCanvasRect);
            for (int i = 0; i < 8; i++)
            {
                Canvas.SetLeft(_handleDots[i], pts[i].X - HandleRadius);
                Canvas.SetTop(_handleDots[i], pts[i].Y - HandleRadius);
                _handleDots[i].Visibility = Visibility.Visible;
            }
        }
        else
        {
            foreach (var dot in _handleDots) dot.Visibility = Visibility.Collapsed;
        }
    }

    private void PositionQuickToolbar()
    {
        double w = OverlayCanvas.ActualWidth;
        double h = OverlayCanvas.ActualHeight;
        if (_selectionCanvasRect.IsEmpty || w <= 0 || h <= 0) return;

        QuickToolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double tw = QuickToolbar.DesiredSize.Width;
        double th = QuickToolbar.DesiredSize.Height;

        Point anchor = new(_selectionCanvasRect.Right - 1, _selectionCanvasRect.Bottom - 1);
        Rect mon = GetMonitorCanvasRectForCanvasPoint(anchor);

        double left = _selectionCanvasRect.Right - tw;
        if (left < mon.Left + 8) left = _selectionCanvasRect.Left;
        left = Math.Clamp(left, mon.Left + 8, Math.Max(mon.Left + 8, mon.Right - tw - 8));

        double top = _selectionCanvasRect.Bottom + 10;
        if (top + th > mon.Bottom - 8)
        {
            top = _selectionCanvasRect.Top - th - 10;
        }
        if (top < mon.Top + 8)
        {
            top = Math.Clamp(_selectionCanvasRect.Bottom - th - 10, mon.Top + 8, Math.Max(mon.Top + 8, mon.Bottom - th - 8));
        }

        QuickToolbar.Margin = new Thickness(left, top, 0, 0);
    }

    private Int32Rect GetSelectionPixelRect()
    {
        if (_capturedImage is null)
            return Int32Rect.Empty;

        return CoordinateMapper.CanvasRectToPixelRect(
            _selectionCanvasRect,
            OverlayCanvas.ActualWidth,
            OverlayCanvas.ActualHeight,
            _capturedImage.PixelWidth,
            _capturedImage.PixelHeight);
    }

    private RECT GetSelectionPhysicalBounds(Int32Rect pixelRect)
    {
        RECT v = _virtualBounds;
        return new RECT(
            v.Left + pixelRect.X,
            v.Top + pixelRect.Y,
            v.Left + pixelRect.X + pixelRect.Width,
            v.Top + pixelRect.Y + pixelRect.Height);
    }

    private static Point[] GetHandlePoints(Rect r)
    {
        double cx = r.Left + r.Width / 2.0;
        double cy = r.Top + r.Height / 2.0;
        return new Point[]
        {
            r.TopLeft,
            new(cx, r.Top),
            r.TopRight,
            new(r.Right, cy),
            r.BottomRight,
            new(cx, r.Bottom),
            r.BottomLeft,
            new(r.Left, cy)
        };
    }

    private static ResizeHandle HitTestHandle(Point p, Rect r)
    {
        Point[] pts = GetHandlePoints(r);
        ResizeHandle[] handles =
        {
            ResizeHandle.TopLeft, ResizeHandle.Top, ResizeHandle.TopRight,
            ResizeHandle.Right, ResizeHandle.BottomRight, ResizeHandle.Bottom,
            ResizeHandle.BottomLeft, ResizeHandle.Left
        };

        double r2 = HandleHitRadius * HandleHitRadius;
        for (int i = 0; i < 8; i++)
        {
            double dx = p.X - pts[i].X;
            double dy = p.Y - pts[i].Y;
            if (dx * dx + dy * dy <= r2)
                return handles[i];
        }
        return ResizeHandle.None;
    }

    private static Cursor CursorForHandle(ResizeHandle handle) => handle switch
    {
        ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
        ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
        ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
        ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
        _ => Cursors.SizeAll
    };

    private static string Truncate(string s, int maxLen) =>
        s.Length <= maxLen ? s : s[..(maxLen - 1)] + "…";

    private void OnRightMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        FinishWithAction(OverlayAction.Cancel);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FinishWithAction(OverlayAction.Cancel);
            return;
        }

        if (e.Key == Key.Tab)
        {
            if (!_isScrollingMode)
            {
                e.Handled = true;
                SetWindowPickerMode(!_isWindowPickerMode);
            }
            return;
        }

        if (!_hasSelection)
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FinishWithAction(OverlayAction.Edit);
        }
        else if (ctrl && e.Key == Key.C)
        {
            e.Handled = true;
            FinishWithAction(OverlayAction.Copy);
        }
        else if (ctrl && e.Key == Key.S)
        {
            e.Handled = true;
            FinishWithAction(OverlayAction.Save);
        }
        else if (!ctrl && e.Key == Key.P)
        {
            e.Handled = true;
            FinishWithAction(OverlayAction.Pin);
        }
    }

    private void OnEditClick(object sender, RoutedEventArgs e) => FinishWithAction(OverlayAction.Edit);
    private void OnCopyClick(object sender, RoutedEventArgs e) => FinishWithAction(OverlayAction.Copy);
    private void OnSaveClick(object sender, RoutedEventArgs e) => FinishWithAction(OverlayAction.Save);
    private void OnPinClick(object sender, RoutedEventArgs e) => FinishWithAction(OverlayAction.Pin);
    private void OnCancelClick(object sender, RoutedEventArgs e) => FinishWithAction(OverlayAction.Cancel);

    private void FinishWithAction(OverlayAction action)
    {
        if (_completed) return;
        _completed = true;

        OverlayResult result;
        if (action == OverlayAction.Cancel)
        {
            result = new OverlayResult(action, null, default);
        }
        else
        {
            Int32Rect pixelRect = GetSelectionPixelRect();
            if (pixelRect.IsEmpty || _capturedImage is null)
            {
                result = new OverlayResult(OverlayAction.Cancel, null, default);
            }
            else
            {
                BitmapSource cropped = ScreenCaptureService.CropBitmap(_capturedImage, pixelRect);
                RECT phys = GetSelectionPhysicalBounds(pixelRect);
                result = new OverlayResult(action, cropped, phys);
            }
        }

        var handler = Completed;
        Completed = null;
        Close();
        handler?.Invoke(this, result);
    }
}
