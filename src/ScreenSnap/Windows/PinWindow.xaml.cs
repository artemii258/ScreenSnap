using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;

namespace ScreenSnap.Windows;

public partial class PinWindow : Window
{
    private const double FramePadding = 12.0; // 6px shadow margin each side
    private const double MinZoom = 0.25;
    private const double MaxZoom = 4.0;
    private const double MinOpacity = 0.2;

    private readonly AppSettings _settings;
    private readonly Action<BitmapSource> _editRequested;
    private readonly Action<string, string, ToastKind, string?> _notify;
    private readonly Action<BitmapSource, string?>? _onSavedToHistory;
    private readonly DispatcherTimer _hudTimer;
    private readonly RECT? _initialPhysicalBounds;

    private BitmapSource? _image;
    private double _zoom = 1.0;
    private double _baseWidth;
    private double _baseHeight;
    private double _currentOpacity = 1.0;

    public PinWindow(
        BitmapSource image,
        AppSettings settings,
        Action<BitmapSource> editRequested,
        Action<string, string, ToastKind, string?> notify,
        RECT? initialPhysicalBounds = null,
        Action<BitmapSource, string?>? onSavedToHistory = null)
    {
        InitializeComponent();

        _image = image;
        _settings = settings;
        _editRequested = editRequested;
        _notify = notify;
        _initialPhysicalBounds = initialPhysicalBounds;
        _onSavedToHistory = onSavedToHistory;

        PinnedImage.Source = _image;

        _hudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _hudTimer.Tick += (_, _) =>
        {
            _hudTimer.Stop();
            HudBadge.Visibility = Visibility.Collapsed;
        };

        ContextMenu = BuildContextMenu();

        MouseLeftButtonDown += OnMouseLeftButtonDown;
        PreviewMouseWheel += OnPreviewMouseWheel;
        PreviewKeyDown += OnPreviewKeyDown;
        SourceInitialized += OnSourceInitialized;
        Closed += (_, _) =>
        {
            _hudTimer.Stop();
            PinnedImage.Source = null;
            _image = null;
            ContextMenu = null;
        };
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (_image is null) return;
        if (_initialPhysicalBounds is RECT phys && !phys.IsEmpty)
        {
            // Query target monitor DPI BEFORE moving/sizing so mixed-DPI secondary monitors spawn at exact 1:1 physical pixels
            var (scaleX, scaleY) = NativeMethods.GetMonitorDpiScale(phys);
            _baseWidth = _image.PixelWidth / scaleX;
            _baseHeight = _image.PixelHeight / scaleY;
            Width = _baseWidth + FramePadding;
            Height = _baseHeight + FramePadding;

            int marginPxX = (int)Math.Round(6 * scaleX);
            int marginPxY = (int)Math.Round(6 * scaleY);
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(
                    hwnd,
                    NativeConstants.HWND_TOPMOST,
                    phys.Left - marginPxX,
                    phys.Top - marginPxY,
                    phys.Width + marginPxX * 2,
                    phys.Height + marginPxY * 2,
                    NativeConstants.SWP_SHOWWINDOW);
            }
        }
        else
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
            _baseWidth = _image.PixelWidth / scaleX;
            _baseHeight = _image.PixelHeight / scaleY;

            // Clamp huge screenshots down to fit nicely on screen
            Rect work = SystemParameters.WorkArea;
            double fitScale = Math.Min(1.0, Math.Min((work.Width * 0.7) / _baseWidth, (work.Height * 0.7) / _baseHeight));
            _zoom = Math.Clamp(fitScale, MinZoom, MaxZoom);

            Width = _baseWidth * _zoom + FramePadding;
            Height = _baseHeight * _zoom + FramePadding;
            Left = work.Left + (work.Width - Width) / 2.0;
            Top = work.Top + (work.Height - Height) / 2.0;
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_image is null) return;
        double scaleX = newDpi.DpiScaleX > 0 ? newDpi.DpiScaleX : 1.0;
        double scaleY = newDpi.DpiScaleY > 0 ? newDpi.DpiScaleY : 1.0;
        _baseWidth = _image.PixelWidth / scaleX;
        _baseHeight = _image.PixelHeight / scaleY;
        Width = Math.Max(48, _baseWidth * _zoom + FramePadding);
        Height = Math.Max(48, _baseHeight * _zoom + FramePadding);
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("DarkContextMenu")
        };

        menu.Items.Add(MakeItem("Копировать", "Ctrl+C", CopyImage));
        menu.Items.Add(MakeItem("Сохранить как…", "Ctrl+S", SaveImageAs));
        menu.Items.Add(MakeItem("Редактировать", "E", OpenInEditor));
        var topmostItem = new MenuItem
        {
            Header = "Всегда поверх",
            InputGestureText = "T",
            IsCheckable = true,
            IsChecked = Topmost,
            Style = (Style)FindResource("DarkMenuItem")
        };
        topmostItem.Click += (_, _) => ToggleTopmost(topmostItem);
        _topmostMenuItem = topmostItem;
        menu.Items.Add(topmostItem);
        var sep = new Separator { Margin = new Thickness(6, 3, 6, 3) };
        sep.SetResourceReference(Control.BackgroundProperty, "BorderSubtleBrush");
        menu.Items.Add(sep);
        menu.Items.Add(MakeItem("Сбросить масштаб и прозрачность", "0", ResetView));
        menu.Items.Add(MakeItem("Закрыть", "Esc", Close));
        return menu;
    }

    private MenuItem? _topmostMenuItem;

    internal void ToggleTopmost(MenuItem? menuItem = null)
    {
        Topmost = !Topmost;
        if (menuItem is not null) menuItem.IsChecked = Topmost;
        else if (_topmostMenuItem is not null) _topmostMenuItem.IsChecked = Topmost;
        ShowHud(Topmost ? "Всегда поверх: вкл" : "Всегда поверх: выкл");
    }

    private MenuItem MakeItem(string header, string gesture, Action action)
    {
        var item = new MenuItem
        {
            Header = header,
            InputGestureText = gesture,
            Style = (Style)FindResource("DarkMenuItem")
        };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            Close();
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // Safe ignore if button released before DragMove started
        }
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        int steps = e.Delta > 0 ? 1 : -1;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _currentOpacity = Math.Clamp(Math.Round(_currentOpacity + steps * 0.1, 2), MinOpacity, 1.0);
            Opacity = _currentOpacity;
            ShowHud($"Прозрачность: {(int)Math.Round(_currentOpacity * 100)}%");
            return;
        }

        double factor = steps > 0 ? 1.12 : 1.0 / 1.12;
        double newZoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(newZoom - _zoom) < 0.001) return;

        double oldW = Width;
        double oldH = Height;
        _zoom = newZoom;
        Width = Math.Max(48, _baseWidth * _zoom + FramePadding);
        Height = Math.Max(48, _baseHeight * _zoom + FramePadding);
        Left -= (Width - oldW) / 2.0;
        Top -= (Height - oldH) / 2.0;

        RenderOptions.SetBitmapScalingMode(PinnedImage, _zoom > 1.8 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        ShowHud($"{(int)Math.Round(_zoom * 100)}%");
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (ctrl && e.Key == Key.C)
        {
            e.Handled = true;
            CopyImage();
        }
        else if (ctrl && e.Key == Key.S)
        {
            e.Handled = true;
            SaveImageAs();
        }
        else if (!ctrl && e.Key == Key.E)
        {
            e.Handled = true;
            OpenInEditor();
        }
        else if (!ctrl && e.Key == Key.T)
        {
            e.Handled = true;
            ToggleTopmost();
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
        {
            e.Handled = true;
            ResetView();
        }
    }

    private void CopyImage()
    {
        if (_image is null) return;
        if (ImageExportService.CopyToClipboard(_image))
            _notify("Скопировано", "Закреплённый снимок помещён в буфер обмена.", ToastKind.Success, null);
        else
            _notify("Ошибка буфера", "Не удалось скопировать изображение.", ToastKind.Warning, null);
    }

    private void SaveImageAs()
    {
        if (_image is null) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.SaveDirectory))
                System.IO.Directory.CreateDirectory(_settings.SaveDirectory);
        }
        catch { }

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить скриншот",
            InitialDirectory = _settings.SaveDirectory,
            FileName = SettingsService.FormatFileName(_settings.FileNamePattern, DateTime.Now, _settings.ImageFormat),
            Filter = "PNG (*.png)|*.png|JPEG (*.jpg;*.jpeg)|*.jpg;*.jpeg|WebP (*.webp)|*.webp|BMP (*.bmp)|*.bmp",
            FilterIndex = _settings.ImageFormat switch
            {
                SaveImageFormat.Jpeg => 2,
                SaveImageFormat.WebP => 3,
                SaveImageFormat.Bmp => 4,
                _ => 1
            }
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                var format = ImageExportService.DetectFormatFromPath(dialog.FileName, _settings.ImageFormat);
                ImageExportService.SaveToFile(_image, dialog.FileName, format, _settings.JpegQuality);
                if (_settings.CopyToClipboardAfterSave)
                {
                    ImageExportService.CopyToClipboard(_image);
                }
                _onSavedToHistory?.Invoke(_image, dialog.FileName);
                _notify("Сохранено", System.IO.Path.GetFileName(dialog.FileName), ToastKind.Success, dialog.FileName);
            }
            catch (Exception ex)
            {
                _notify("Ошибка сохранения", ex.Message, ToastKind.Warning, null);
            }
        }
    }

    private void OpenInEditor()
    {
        if (_image is null) return;
        _editRequested(_image);
        Close();
    }

    private void ResetView()
    {
        double oldW = Width;
        double oldH = Height;
        _zoom = 1.0;
        _currentOpacity = 1.0;
        Opacity = 1.0;
        Width = _baseWidth + FramePadding;
        Height = _baseHeight + FramePadding;
        Left -= (Width - oldW) / 2.0;
        Top -= (Height - oldH) / 2.0;
        RenderOptions.SetBitmapScalingMode(PinnedImage, BitmapScalingMode.HighQuality);
        ShowHud("100% · 100%");
    }

    private void ShowHud(string text)
    {
        HudText.Text = text;
        HudBadge.Visibility = Visibility.Visible;
        _hudTimer.Stop();
        _hudTimer.Start();
    }
}
