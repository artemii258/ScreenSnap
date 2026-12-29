using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ScreenSnap.Models;

namespace ScreenSnap.Services;

public sealed class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _regionItem;
    private readonly ToolStripMenuItem _repeatRegionItem;
    private readonly ToolStripMenuItem _scrollingItem;
    private readonly ToolStripMenuItem _windowItem;
    private readonly ToolStripMenuItem _activeWindowItem;
    private readonly ToolStripMenuItem _fullScreenItem;
    private readonly ToolStripMenuItem _delayMenu;
    private readonly Dictionary<int, ToolStripMenuItem> _delayItems = new();
    private readonly ToolStripMenuItem _historyItem;
    private readonly ToolStripMenuItem _themeMenu;
    private readonly Dictionary<AppTheme, ToolStripMenuItem> _themeItems = new();
    private readonly ToolStripMenuItem _checkUpdatesItem;
    private readonly Icon _trayIcon;
    private Icon? _badgedIcon;
    private bool _hasUpdateBadge;
    private readonly Font _defaultFont;
    private readonly Font _boldFont;
    private bool _disposed;

    public event EventHandler<CaptureMode>? CaptureRequested;
    public event EventHandler? RepeatRegionRequested;
    public event EventHandler<int>? DelaySelected;
    public event EventHandler<AppTheme>? ThemeSelected;
    public event EventHandler? TrayPopupRequested;
    public event EventHandler? HistoryRequested;
    public event EventHandler? OpenFolderRequested;
    public event EventHandler? CheckUpdatesRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService(AppSettings settings)
    {
        _trayIcon = CreateAppIcon();

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };

        _regionItem = CreateMenuItem("Снимок области", () => CaptureRequested?.Invoke(this, CaptureMode.Region));
        _repeatRegionItem = CreateMenuItem("Повторить область", () => RepeatRegionRequested?.Invoke(this, EventArgs.Empty));
        _scrollingItem = CreateMenuItem("Скриншот с прокруткой", () => CaptureRequested?.Invoke(this, CaptureMode.Scrolling));
        _windowItem = CreateMenuItem("Выбор окна", () => CaptureRequested?.Invoke(this, CaptureMode.WindowPicker));
        _activeWindowItem = CreateMenuItem("Активное окно", () => CaptureRequested?.Invoke(this, CaptureMode.ActiveWindow));
        _fullScreenItem = CreateMenuItem("Весь экран", () => CaptureRequested?.Invoke(this, CaptureMode.FullScreen));

        _delayMenu = new ToolStripMenuItem("Таймер")
        {
            DropDown = new ToolStripDropDownMenu { ShowImageMargin = false }
        };
        foreach (var (sec, label) in new[] { (0, "Выключен"), (3, "3 секунды"), (5, "5 секунд"), (10, "10 секунд") })
        {
            int capturedSec = sec;
            var item = CreateMenuItem(label, () => DelaySelected?.Invoke(this, capturedSec));
            _delayItems[sec] = item;
            _delayMenu.DropDownItems.Add(item);
        }

        _themeMenu = new ToolStripMenuItem("Тема")
        {
            DropDown = new ToolStripDropDownMenu { ShowImageMargin = false }
        };
        var systemItem = CreateMenuItem("Как в системе", () => ThemeSelected?.Invoke(this, AppTheme.System));
        _themeItems[AppTheme.System] = systemItem;
        _themeMenu.DropDownItems.Add(systemItem);
        foreach (ThemeDescriptor desc in ThemeService.ConcreteThemes)
        {
            AppTheme theme = desc.Theme;
            var item = CreateMenuItem(desc.DisplayName, () => ThemeSelected?.Invoke(this, theme));
            _themeItems[theme] = item;
            _themeMenu.DropDownItems.Add(item);
        }

        _historyItem = CreateMenuItem("История…", () => HistoryRequested?.Invoke(this, EventArgs.Empty));
        var openFolderItem = CreateMenuItem("Открыть папку скриншотов", () => OpenFolderRequested?.Invoke(this, EventArgs.Empty));
        _checkUpdatesItem = CreateMenuItem("Проверить обновления", () => CheckUpdatesRequested?.Invoke(this, EventArgs.Empty));
        _defaultFont = _checkUpdatesItem.Font;
        _boldFont = new Font(_defaultFont, FontStyle.Bold);
        var settingsItem = CreateMenuItem("Настройки…", () => SettingsRequested?.Invoke(this, EventArgs.Empty));
        var exitItem = CreateMenuItem("Выход", () => ExitRequested?.Invoke(this, EventArgs.Empty));

        _menu.Items.AddRange(new ToolStripItem[]
        {
            _regionItem,
            _repeatRegionItem,
            _scrollingItem,
            _windowItem,
            _activeWindowItem,
            _fullScreenItem,
            _delayMenu,
            new ToolStripSeparator(),
            _historyItem,
            openFolderItem,
            _themeMenu,
            _checkUpdatesItem,
            settingsItem,
            new ToolStripSeparator(),
            exitItem
        });

        UpdateShortcutLabels(settings);
        ApplyTheme(settings.Theme, ThemeService.IsDark);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "ScreenSnap — ЛКМ открыть панель",
            ContextMenuStrip = _menu,
            Visible = true
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                TrayPopupRequested?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    private static Color ToDrawingColor(System.Windows.Media.Color c) => Color.FromArgb(c.A, c.R, c.G, c.B);

    public void ApplyTheme(AppTheme selectedSetting, bool isDark)
    {
        if (_disposed) return;

        Color bg = ToDrawingColor(ThemeService.GetColor("BgSurfaceColor",
            isDark ? System.Windows.Media.Color.FromRgb(24, 24, 37) : System.Windows.Media.Color.FromRgb(239, 241, 245)));
        Color hover = ToDrawingColor(ThemeService.GetColor("BgHoverColor",
            isDark ? System.Windows.Media.Color.FromRgb(69, 71, 90) : System.Windows.Media.Color.FromRgb(212, 218, 232)));
        Color pressed = ToDrawingColor(ThemeService.GetColor("BgPressedColor",
            isDark ? System.Windows.Media.Color.FromRgb(88, 91, 112) : System.Windows.Media.Color.FromRgb(196, 202, 218)));
        Color border = ToDrawingColor(ThemeService.GetColor("BorderStrongColor",
            isDark ? System.Windows.Media.Color.FromRgb(88, 91, 112) : System.Windows.Media.Color.FromRgb(172, 176, 190)));
        Color separator = ToDrawingColor(ThemeService.GetColor("BorderSubtleColor",
            isDark ? System.Windows.Media.Color.FromRgb(49, 50, 68) : System.Windows.Media.Color.FromRgb(204, 208, 218)));
        Color fg = ToDrawingColor(ThemeService.GetColor("TextPrimaryColor",
            isDark ? System.Windows.Media.Color.FromRgb(205, 214, 244) : System.Windows.Media.Color.FromRgb(76, 79, 105)));
        Color muted = ToDrawingColor(ThemeService.GetColor("TextSecondaryColor",
            isDark ? System.Windows.Media.Color.FromRgb(166, 173, 200) : System.Windows.Media.Color.FromRgb(108, 111, 133)));

        var palette = new MenuPalette(bg, hover, pressed, border, separator, fg, muted);
        var renderer = new ThemedMenuRenderer(palette);
        _menu.Renderer = renderer;
        if (_themeMenu.DropDown is ToolStripDropDownMenu themeSub)
            themeSub.Renderer = renderer;
        if (_delayMenu.DropDown is ToolStripDropDownMenu delaySub)
            delaySub.Renderer = renderer;

        foreach (ToolStripItem item in _menu.Items)
            item.ForeColor = fg;
        foreach (ToolStripItem item in _themeMenu.DropDownItems)
            item.ForeColor = fg;
        foreach (ToolStripItem item in _delayMenu.DropDownItems)
            item.ForeColor = fg;

        foreach (var (theme, item) in _themeItems)
        {
            item.Checked = theme == selectedSetting;
        }

        if (_badgedIcon is not null)
        {
            Icon? old = _badgedIcon;
            _badgedIcon = CreateBadgedIcon(_trayIcon);
            if (_hasUpdateBadge)
            {
                _notifyIcon.Icon = _badgedIcon;
            }
            old.Dispose();
        }
    }

    public void UpdateShortcutLabels(AppSettings settings)
    {
        _regionItem.ShortcutKeyDisplayString = settings.RegionHotkey.IsEmpty ? "" : settings.RegionHotkey.DisplayText;
        _repeatRegionItem.ShortcutKeyDisplayString = settings.RepeatRegionHotkey.IsEmpty ? "" : settings.RepeatRegionHotkey.DisplayText;
        _repeatRegionItem.Enabled = settings.HasLastRegion;
        _scrollingItem.ShortcutKeyDisplayString = settings.ScrollingCaptureHotkey.IsEmpty ? "" : settings.ScrollingCaptureHotkey.DisplayText;
        _windowItem.ShortcutKeyDisplayString = settings.WindowPickerHotkey.IsEmpty ? "" : settings.WindowPickerHotkey.DisplayText;
        _activeWindowItem.ShortcutKeyDisplayString = settings.ActiveWindowHotkey.IsEmpty ? "" : settings.ActiveWindowHotkey.DisplayText;
        _fullScreenItem.ShortcutKeyDisplayString = settings.FullScreenHotkey.IsEmpty ? "" : settings.FullScreenHotkey.DisplayText;
        _historyItem.ShortcutKeyDisplayString = settings.HistoryHotkey.IsEmpty ? "" : settings.HistoryHotkey.DisplayText;

        foreach (var (sec, item) in _delayItems)
        {
            item.Checked = sec == settings.CaptureDelaySeconds;
        }
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed) return;
        _notifyIcon.ShowBalloonTip(3500, title, message, icon);
    }

    public void SetUpdateAvailable(Version? version, bool isReady = false)
    {
        if (_disposed) return;

        if (version is null)
        {
            _hasUpdateBadge = false;
            _notifyIcon.Icon = _trayIcon;
            _notifyIcon.Text = "ScreenSnap — ЛКМ открыть панель";
            _checkUpdatesItem.Text = "Проверить обновления";
            _checkUpdatesItem.Font = _defaultFont;
            return;
        }

        _hasUpdateBadge = true;
        _badgedIcon ??= CreateBadgedIcon(_trayIcon);
        _notifyIcon.Icon = _badgedIcon;

        string ver = UpdateService.FormatVersion(version);
        string tooltip = $"ScreenSnap — обновление v{ver}";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        _checkUpdatesItem.Text = isReady ? $"Установить обновление v{ver}" : $"Обновить до v{ver}…";
        _checkUpdatesItem.Font = _boldFont;
    }

    private static Icon CreateBadgedIcon(Icon baseIcon)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            g.DrawIcon(baseIcon, new Rectangle(0, 0, 32, 32));

            using var outlineBrush = new SolidBrush(ToDrawingColor(ThemeService.GetColor("BgSurfaceColor",
                ThemeService.IsDark ? System.Windows.Media.Color.FromRgb(24, 24, 37) : System.Windows.Media.Color.FromRgb(239, 241, 245))));
            using var dotBrush = new SolidBrush(ToDrawingColor(ThemeService.GetColor("AccentColor",
                ThemeService.IsDark ? System.Windows.Media.Color.FromRgb(137, 180, 250) : System.Windows.Media.Color.FromRgb(30, 102, 245))));
            g.FillEllipse(outlineBrush, 19f, 0f, 13f, 13f);
            g.FillEllipse(dotBrush, 21f, 2f, 9f, 9f);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static ToolStripMenuItem CreateMenuItem(string text, Action onClick)
    {
        var item = new ToolStripMenuItem(text)
        {
            ForeColor = Color.FromArgb(240, 240, 245)
        };
        item.Click += (_, _) => onClick();
        return item;
    }

    public static Icon CreateAppIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/ScreenSnap;component/Assets/app.ico", UriKind.Absolute));
            if (streamInfo is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream, new Size(32, 32));
            }
        }
        catch
        {
            // Fall back to procedural icon when WPF resource stream is unavailable
        }

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgPath = CreateRoundedRect(new RectangleF(1, 1, 30, 30), 7);
            using var bgBrush = new LinearGradientBrush(
                new RectangleF(1, 1, 30, 30),
                Color.FromArgb(42, 44, 54),
                Color.FromArgb(22, 23, 29),
                45f);
            g.FillPath(bgBrush, bgPath);

            using var ivoryPen = new Pen(Color.FromArgb(244, 241, 235), 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var vermilionPen = new Pen(Color.FromArgb(226, 93, 68), 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLines(ivoryPen, new[] { new PointF(8, 22), new PointF(8, 8), new PointF(22, 8) });
            g.DrawLines(vermilionPen, new[] { new PointF(10, 24), new PointF(24, 24), new PointF(24, 10) });

            using var dotBrush = new SolidBrush(Color.FromArgb(244, 241, 235));
            g.FillEllipse(dotBrush, 14f, 14f, 4f, 4f);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _boldFont.Dispose();
        _badgedIcon?.Dispose();
        _trayIcon.Dispose();
    }

    private sealed record MenuPalette(
        Color Bg,
        Color Hover,
        Color Pressed,
        Color Border,
        Color Separator,
        Color Text,
        Color Arrow);

    private sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly MenuPalette _palette;

        public ThemedMenuRenderer(MenuPalette palette) : base(new ThemedColorTable(palette))
        {
            _palette = palette;
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled)
            {
                base.OnRenderMenuItemBackground(e);
                return;
            }

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using var path = CreateRoundedRect(rect, 4f);
            using var brush = new SolidBrush(_palette.Hover);
            using var pen = new Pen(_palette.Border, 1f);
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Selected == true ? _palette.Text : _palette.Arrow;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(_palette.Separator);
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }

    private sealed class ThemedColorTable : ProfessionalColorTable
    {
        private readonly MenuPalette _p;
        public ThemedColorTable(MenuPalette palette) => _p = palette;

        public override Color MenuBorder => _p.Border;
        public override Color ToolStripDropDownBackground => _p.Bg;
        public override Color MenuItemSelected => _p.Hover;
        public override Color MenuItemSelectedGradientBegin => _p.Hover;
        public override Color MenuItemSelectedGradientEnd => _p.Hover;
        public override Color MenuItemPressedGradientBegin => _p.Pressed;
        public override Color MenuItemPressedGradientMiddle => _p.Pressed;
        public override Color MenuItemPressedGradientEnd => _p.Pressed;
        public override Color MenuItemBorder => _p.Border;
        public override Color CheckBackground => _p.Hover;
        public override Color CheckSelectedBackground => _p.Pressed;
        public override Color CheckPressedBackground => _p.Pressed;
        public override Color ImageMarginGradientBegin => _p.Bg;
        public override Color ImageMarginGradientMiddle => _p.Bg;
        public override Color ImageMarginGradientEnd => _p.Bg;
    }
}
