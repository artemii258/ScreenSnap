using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;

namespace ScreenSnap.Windows;

public sealed class HistoryCardItem
{
    public required ScreenshotHistoryEntry Entry { get; init; }
    public required BitmapSource? Thumbnail { get; init; }
    public required string TimeLabel { get; init; }
    public string TitleLabel => string.IsNullOrWhiteSpace(Entry.DisplayName) ? TimeLabel : Entry.DisplayName;
    public string SubtitleTimeLabel => TimeLabel;
    public Visibility SubtitleVisibility => string.IsNullOrWhiteSpace(Entry.DisplayName) ? Visibility.Collapsed : Visibility.Visible;
    public required string DimensionsLabel { get; init; }
    public required bool HasSavedFile { get; init; }

    public Visibility SavedFileVisibility => HasSavedFile ? Visibility.Visible : Visibility.Collapsed;
    public string SavedFileTooltip => HasSavedFile
        ? $"Показать в проводнике: {Entry.SavedFilePath}"
        : string.Empty;
}

public partial class HistoryWindow : Window
{
    private readonly ScreenshotHistoryService _historyService;
    private readonly Action<BitmapSource> _onEditRequested;
    private readonly Action<BitmapSource> _onPinRequested;
    private readonly Action<string, string, ToastKind, string?> _onNotify;
    private readonly Action? _onOpenSettingsRequested;
    private readonly Dictionary<string, BitmapSource?> _thumbnailCache = new(StringComparer.Ordinal);
    private System.Windows.Controls.Primitives.UniformGrid? _cardsPanel;
    private AppSettings _settings;
    private bool _isClosed;

    public HistoryWindow(
        ScreenshotHistoryService historyService,
        AppSettings settings,
        Action<BitmapSource> onEditRequested,
        Action<BitmapSource> onPinRequested,
        Action<string, string, ToastKind, string?> onNotify,
        Action? onOpenSettingsRequested = null)
    {
        ArgumentNullException.ThrowIfNull(historyService);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(onEditRequested);
        ArgumentNullException.ThrowIfNull(onPinRequested);
        ArgumentNullException.ThrowIfNull(onNotify);

        InitializeComponent();

        _historyService = historyService;
        _settings = settings;
        _onEditRequested = onEditRequested;
        _onPinRequested = onPinRequested;
        _onNotify = onNotify;
        _onOpenSettingsRequested = onOpenSettingsRequested;

        OpenSettingsBannerButton.Visibility = _onOpenSettingsRequested is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

        SourceInitialized += (_, _) => NativeMethods.ApplyWindowChromeTheme(this, ThemeService.IsDark);
        ThemeService.ThemeChanged += OnThemeChanged;
        _historyService.HistoryChanged += OnServiceHistoryChanged;

        PreviewKeyDown += OnWindowPreviewKeyDown;
        Closed += OnWindowClosed;

        RefreshEntries();
    }

    public void UpdateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_isClosed) return;
        _settings = settings;
        RefreshEntries();
    }

    private void OnThemeChanged(object? sender, bool isDark)
    {
        if (_isClosed) return;
        NativeMethods.ApplyWindowChromeTheme(this, isDark);
    }

    private void OnServiceHistoryChanged(object? sender, EventArgs e)
    {
        if (_isClosed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshEntries);
            return;
        }
        RefreshEntries();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        CardsItemsControl.Items.Clear();
        _thumbnailCache.Clear();
        _historyService.HistoryChanged -= OnServiceHistoryChanged;
        ThemeService.ThemeChanged -= OnThemeChanged;
    }

    private void OnCardsPanelLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Primitives.UniformGrid grid)
        {
            _cardsPanel = grid;
            UpdateGridColumns();
        }
    }

    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateGridColumns();
    }

    private void UpdateGridColumns()
    {
        if (_cardsPanel is null) return;
        double avail = HistoryScrollViewer.ViewportWidth > 0 ? HistoryScrollViewer.ViewportWidth : HistoryScrollViewer.ActualWidth;
        if (avail <= 0) return;
        _cardsPanel.Columns = Math.Max(1, (int)((avail + 12) / 355));
    }

    private void RefreshEntries()
    {
        if (_isClosed) return;

        IReadOnlyList<ScreenshotHistoryEntry> entries = _historyService.GetEntries();
        int maxItems = _settings.HistoryMaxItems <= 0 ? ScreenshotHistoryService.DefaultMaxItems : _settings.HistoryMaxItems;

        CountText.Text = $"{entries.Count} из {maxItems}";
        DisabledBanner.Visibility = _settings.EnableHistory ? Visibility.Collapsed : Visibility.Visible;
        ClearHistoryButton.IsEnabled = entries.Count > 0;

        // Prune deleted IDs from thumbnail cache so memory stays bounded
        var activeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (ScreenshotHistoryEntry e in entries) activeIds.Add(e.Id);
        var staleIds = new List<string>();
        foreach (string cachedId in _thumbnailCache.Keys)
        {
            if (!activeIds.Contains(cachedId)) staleIds.Add(cachedId);
        }
        foreach (string staleId in staleIds) _thumbnailCache.Remove(staleId);

        CardsItemsControl.Items.Clear();
        if (entries.Count == 0)
        {
            EmptyStatePanel.Visibility = Visibility.Visible;
            HistoryScrollViewer.Visibility = Visibility.Collapsed;
            return;
        }

        EmptyStatePanel.Visibility = Visibility.Collapsed;
        HistoryScrollViewer.Visibility = Visibility.Visible;

        DateTime today = DateTime.Today;
        foreach (ScreenshotHistoryEntry entry in entries)
        {
            if (!_thumbnailCache.TryGetValue(entry.Id, out BitmapSource? thumb))
            {
                thumb = _historyService.LoadThumbnail(entry, decodePixelWidth: 340);
                _thumbnailCache[entry.Id] = thumb;
            }

            var card = new HistoryCardItem
            {
                Entry = entry,
                Thumbnail = thumb,
                TimeLabel = FormatTimestamp(entry.CreatedAt, today),
                DimensionsLabel = $"{entry.PixelWidth} × {entry.PixelHeight}",
                HasSavedFile = entry.HasExistingSavedFile
            };
            CardsItemsControl.Items.Add(card);
        }

        UpdateGridColumns();
    }

    private static string FormatTimestamp(DateTime dt, DateTime today)
    {
        string time = dt.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (dt.Date == today)
            return $"Сегодня, {time}";
        if (dt.Date == today.AddDays(-1))
            return $"Вчера, {time}";
        return dt.ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture);
    }

    private void OnThumbnailMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement fe && fe.Tag is HistoryCardItem card)
        {
            e.Handled = true;
            OpenCardInEditor(card);
        }
    }

    private void OnCardCopyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HistoryCardItem card })
            return;

        BitmapSource? full = _historyService.LoadFullImage(card.Entry);
        if (full is null)
        {
            _onNotify("Файл не найден", "Снимок в истории больше не доступен на диске.", ToastKind.Warning, null);
            RefreshEntries();
            return;
        }

        if (ImageExportService.CopyToClipboard(full))
            _onNotify("Скопировано в буфер", $"{full.PixelWidth} × {full.PixelHeight} пикс.", ToastKind.Success, null);
        else
            _onNotify("Ошибка буфера", "Не удалось скопировать изображение.", ToastKind.Warning, null);
    }

    private void OnCardEditClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HistoryCardItem card })
        {
            OpenCardInEditor(card);
        }
    }

    private void OpenCardInEditor(HistoryCardItem card)
    {
        BitmapSource? full = _historyService.LoadFullImage(card.Entry);
        if (full is null)
        {
            _onNotify("Файл не найден", "Снимок в истории больше не доступен на диске.", ToastKind.Warning, null);
            RefreshEntries();
            return;
        }

        _onEditRequested(full);
    }

    private void OnCardPinClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HistoryCardItem card })
            return;

        BitmapSource? full = _historyService.LoadFullImage(card.Entry);
        if (full is null)
        {
            _onNotify("Файл не найден", "Снимок в истории больше не доступен на диске.", ToastKind.Warning, null);
            RefreshEntries();
            return;
        }

        _onPinRequested(full);
    }

    private void OnCardRevealFileClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HistoryCardItem card })
            return;

        string? filePath = card.Entry.SavedFilePath;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            _onNotify("Файл не найден", "Сохранённый файл был перемещён или удалён.", ToastKind.Warning, null);
            RefreshEntries();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _onNotify("Ошибка проводника", ex.Message, ToastKind.Warning, null);
        }
    }

    private void OnCardRenameClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: HistoryCardItem card })
            return;

        string initial = !string.IsNullOrWhiteSpace(card.Entry.DisplayName)
            ? card.Entry.DisplayName!
            : (card.HasSavedFile ? Path.GetFileNameWithoutExtension(card.Entry.SavedFilePath!) : string.Empty);

        string? entered = PromptForRename(initial);
        if (entered is null)
            return;

        if (!_historyService.RenameEntry(card.Entry.Id, entered, out string? error))
        {
            _onNotify("Не удалось переименовать", error ?? "Некорректное имя.", ToastKind.Warning, null);
            return;
        }

        _onNotify("Переименовано", entered.Trim(), ToastKind.Success, null);
    }

    private string? PromptForRename(string initialText)
    {
        var dialog = new Window
        {
            Title = "Переименовать снимок",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this
        };
        dialog.SetResourceReference(BackgroundProperty, "BgBaseBrush");
        dialog.SourceInitialized += (_, _) => NativeMethods.ApplyWindowChromeTheme(dialog, ThemeService.IsDark);

        var root = new System.Windows.Controls.StackPanel { Margin = new Thickness(16) };
        var label = new System.Windows.Controls.TextBlock
        {
            Text = "Новое название снимка (без расширения):",
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 8)
        };
        label.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var textBox = new System.Windows.Controls.TextBox
        {
            Text = initialText,
            MinHeight = 32,
            Style = (Style)FindResource("DarkTextBox")
        };

        var buttons = new System.Windows.Controls.StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var cancelBtn = new System.Windows.Controls.Button
        {
            Content = "Отмена",
            MinWidth = 84,
            Margin = new Thickness(0, 0, 8, 0),
            Style = (Style)FindResource("DarkButton")
        };
        var okBtn = new System.Windows.Controls.Button
        {
            Content = "Сохранить",
            MinWidth = 96,
            Style = (Style)FindResource("AccentButton")
        };

        cancelBtn.Click += (_, _) => dialog.DialogResult = false;
        okBtn.Click += (_, _) => dialog.DialogResult = true;
        dialog.PreviewKeyDown += (_, ke) =>
        {
            if (ke.Key == Key.Escape) { ke.Handled = true; dialog.DialogResult = false; }
            else if (ke.Key == Key.Enter) { ke.Handled = true; dialog.DialogResult = true; }
        };

        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);
        root.Children.Add(label);
        root.Children.Add(textBox);
        root.Children.Add(buttons);
        dialog.Content = root;
        dialog.Loaded += (_, _) => { textBox.Focus(); textBox.SelectAll(); };

        return dialog.ShowDialog() == true ? textBox.Text : null;
    }

    private void OnCardDeleteClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HistoryCardItem card })
        {
            _historyService.RemoveEntry(card.Entry.Id);
        }
    }

    private void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        MessageBoxResult answer = MessageBox.Show(
            this,
            "Удалить все снимки из истории ScreenSnap?\n(Файлы, сохранённые в вашу папку скриншотов, останутся на месте.)",
            "Очистить историю",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer == MessageBoxResult.Yes)
        {
            _historyService.ClearAll();
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string dir = string.IsNullOrWhiteSpace(_settings.SaveDirectory)
                ? AppSettings.GetDefaultSaveDirectory()
                : _settings.SaveDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _onNotify("Не удалось открыть папку", ex.Message, ToastKind.Warning, null);
        }
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        _onOpenSettingsRequested?.Invoke();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
