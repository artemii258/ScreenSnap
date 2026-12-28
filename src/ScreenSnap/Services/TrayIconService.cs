using System;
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
    private readonly ToolStripMenuItem _windowItem;
    private readonly ToolStripMenuItem _activeWindowItem;
    private readonly ToolStripMenuItem _fullScreenItem;
    private readonly ToolStripMenuItem _historyItem;
    private readonly ToolStripMenuItem _themeMenu;
    private readonly ToolStripMenuItem _themeSystemItem;
    private readonly ToolStripMenuItem _themeLightItem;
    private readonly ToolStripMenuItem _themeDarkItem;
    private readonly ToolStripMenuItem _checkUpdatesItem;
    private readonly Icon _trayIcon;
    private Icon? _badgedIcon;
    private readonly Font _defaultFont;
    private readonly Font _boldFont;
    private bool _disposed;

    public event EventHandler<CaptureMode>? CaptureRequested;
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
        _windowItem = CreateMenuItem("Выбор окна", () => CaptureRequested?.Invoke(this, CaptureMode.WindowPicker));
        _activeWindowItem = CreateMenuItem("Активное окно", () => CaptureRequested?.Invoke(this, CaptureMode.ActiveWindow));
        _fullScreenItem = CreateMenuItem("Весь экран", () => CaptureRequested?.Invoke(this, CaptureMode.FullScreen));

        _themeSystemItem = CreateMenuItem("Как в системе", () => ThemeSelected?.Invoke(this, AppTheme.System));
        _themeLightItem = CreateMenuItem("Светлая (Latte)", () => ThemeSelected?.Invoke(this, AppTheme.Light));
        _themeDarkItem = CreateMenuItem("Тёмная (Mocha)", () => ThemeSelected?.Invoke(this, AppTheme.Dark));
        _themeMenu = new ToolStripMenuItem("Тема")
        {
            DropDown = new ToolStripDropDownMenu { ShowImageMargin = false }
        };
        _themeMenu.DropDownItems.AddRange(new ToolStripItem[] { _themeSystemItem, _themeLightItem, _themeDarkItem });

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
            _windowItem,
            _activeWindowItem,
            _fullScreenItem,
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

    public void ApplyTheme(AppTheme selectedSetting, bool isDark)
    {
        if (_disposed) return;

        var renderer = new CatppuccinMenuRenderer(isDark);
        _menu.Renderer = renderer;
        if (_themeMenu.DropDown is ToolStripDropDownMenu sub)
        {
            sub.Renderer = renderer;
        }

        Color fg = isDark ? Color.FromArgb(205, 214, 244) : Color.FromArgb(76, 79, 105);
        foreach (ToolStripItem item in _menu.Items)
        {
            item.ForeColor = fg;
        }
        foreach (ToolStripItem item in _themeMenu.DropDownItems)
        {
            item.ForeColor = fg;
        }

        _themeSystemItem.Checked = selectedSetting == AppTheme.System;
        _themeLightItem.Checked = selectedSetting == AppTheme.Light;
        _themeDarkItem.Checked = selectedSetting == AppTheme.Dark;
    }

    public void UpdateShortcutLabels(AppSettings settings)
    {
        _regionItem.ShortcutKeyDisplayString = settings.RegionHotkey.IsEmpty ? "" : settings.RegionHotkey.DisplayText;
        _windowItem.ShortcutKeyDisplayString = settings.WindowPickerHotkey.IsEmpty ? "" : settings.WindowPickerHotkey.DisplayText;
        _activeWindowItem.ShortcutKeyDisplayString = settings.ActiveWindowHotkey.IsEmpty ? "" : settings.ActiveWindowHotkey.DisplayText;
        _fullScreenItem.ShortcutKeyDisplayString = settings.FullScreenHotkey.IsEmpty ? "" : settings.FullScreenHotkey.DisplayText;
        _historyItem.ShortcutKeyDisplayString = settings.HistoryHotkey.IsEmpty ? "" : settings.HistoryHotkey.DisplayText;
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
            _notifyIcon.Icon = _trayIcon;
            _notifyIcon.Text = "ScreenSnap — ЛКМ открыть панель";
            _checkUpdatesItem.Text = "Проверить обновления";
            _checkUpdatesItem.Font = _defaultFont;
            return;
        }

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

            using var outlineBrush = new SolidBrush(Color.FromArgb(24, 24, 37));
            using var dotBrush = new SolidBrush(Color.FromArgb(137, 180, 250));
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

    private sealed class CatppuccinMenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly bool _isDark;
        private readonly Color _separatorColor;
        private readonly Color _hoverBg;
        private readonly Color _hoverBorder;
        private readonly Color _arrowColor;

        public CatppuccinMenuRenderer(bool isDark) : base(new CatppuccinColorTable(isDark))
        {
            _isDark = isDark;
            _separatorColor = isDark ? Color.FromArgb(49, 50, 68) : Color.FromArgb(204, 208, 218);
            _hoverBg = isDark ? Color.FromArgb(69, 71, 90) : Color.FromArgb(212, 218, 232);
            _hoverBorder = isDark ? Color.FromArgb(88, 91, 112) : Color.FromArgb(172, 176, 190);
            _arrowColor = isDark ? Color.FromArgb(166, 173, 200) : Color.FromArgb(108, 111, 133);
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
            using var brush = new SolidBrush(_hoverBg);
            using var pen = new Pen(_hoverBorder, 1f);
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Selected == true
                ? (_isDark ? Color.FromArgb(205, 214, 244) : Color.FromArgb(76, 79, 105))
                : _arrowColor;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(_separatorColor);
            e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }

    private sealed class CatppuccinColorTable : ProfessionalColorTable
    {
        private readonly bool _isDark;
        public CatppuccinColorTable(bool isDark) => _isDark = isDark;

        private Color HoverColor => _isDark ? Color.FromArgb(69, 71, 90) : Color.FromArgb(212, 218, 232);
        private Color PressedColor => _isDark ? Color.FromArgb(88, 91, 112) : Color.FromArgb(196, 202, 218);

        public override Color MenuBorder => _isDark ? Color.FromArgb(69, 71, 90) : Color.FromArgb(172, 176, 190);
        public override Color ToolStripDropDownBackground => _isDark ? Color.FromArgb(24, 24, 37) : Color.FromArgb(239, 241, 245);
        public override Color MenuItemSelected => HoverColor;
        public override Color MenuItemSelectedGradientBegin => HoverColor;
        public override Color MenuItemSelectedGradientEnd => HoverColor;
        public override Color MenuItemPressedGradientBegin => PressedColor;
        public override Color MenuItemPressedGradientMiddle => PressedColor;
        public override Color MenuItemPressedGradientEnd => PressedColor;
        public override Color MenuItemBorder => _isDark ? Color.FromArgb(88, 91, 112) : Color.FromArgb(172, 176, 190);
        public override Color CheckBackground => _isDark ? Color.FromArgb(49, 50, 68) : Color.FromArgb(220, 224, 232);
        public override Color CheckSelectedBackground => HoverColor;
        public override Color CheckPressedBackground => PressedColor;
        public override Color ImageMarginGradientBegin => ToolStripDropDownBackground;
        public override Color ImageMarginGradientMiddle => ToolStripDropDownBackground;
        public override Color ImageMarginGradientEnd => ToolStripDropDownBackground;
    }
}
