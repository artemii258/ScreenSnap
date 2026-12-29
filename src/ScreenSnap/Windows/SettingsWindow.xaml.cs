using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;

namespace ScreenSnap.Windows;

public partial class SettingsWindow : Window
{
    private readonly Func<Task<UpdateCheckResult>>? _onCheckUpdatesAsync;
    private readonly Action<ReleaseUpdateInfo>? _onUpdateFound;
    private bool _loading;

    public AppSettings ResultSettings { get; private set; }

    public SettingsWindow(
        AppSettings currentSettings,
        Func<Task<UpdateCheckResult>>? onCheckUpdatesAsync = null,
        Action<ReleaseUpdateInfo>? onUpdateFound = null,
        string? initialUpdateStatus = null)
    {
        InitializeComponent();
        ResultSettings = currentSettings.Clone();
        _onCheckUpdatesAsync = onCheckUpdatesAsync;
        _onUpdateFound = onUpdateFound;

        SourceInitialized += (_, _) => NativeMethods.ApplyWindowChromeTheme(this, ThemeService.IsDark);

        _loading = true;
        LoadIntoUi(ResultSettings);
        if (!string.IsNullOrWhiteSpace(initialUpdateStatus))
        {
            SetUpdateStatus(initialUpdateStatus);
        }
        _loading = false;

        RegionHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
        WindowPickerHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
        ActiveWindowHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
        FullScreenHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
        HistoryHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
        RepeatRegionHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
        ScrollingCaptureHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
        DelayedCaptureHotkeyBox.BindingChanged += (_, _) => ValidateHotkeyConflicts();
    }

    private void LoadIntoUi(AppSettings s)
    {
        RegionHotkeyBox.Binding = s.RegionHotkey.Clone();
        WindowPickerHotkeyBox.Binding = s.WindowPickerHotkey.Clone();
        ActiveWindowHotkeyBox.Binding = s.ActiveWindowHotkey.Clone();
        FullScreenHotkeyBox.Binding = s.FullScreenHotkey.Clone();
        HistoryHotkeyBox.Binding = s.HistoryHotkey.Clone();
        RepeatRegionHotkeyBox.Binding = s.RepeatRegionHotkey.Clone();
        ScrollingCaptureHotkeyBox.Binding = s.ScrollingCaptureHotkey.Clone();
        DelayedCaptureHotkeyBox.Binding = s.DelayedCaptureHotkey.Clone();

        SaveDirTextBox.Text = s.SaveDirectory;
        FilePatternTextBox.Text = s.FileNamePattern;
        SelectComboByTag(FormatComboBox, s.ImageFormat.ToString());
        JpegQualitySlider.Value = Math.Clamp(s.JpegQuality, 50, 100);
        UpdateJpegQualityUi();

        SelectComboByTag(ThemeCombo, s.Theme.ToString());
        SelectComboByTag(AfterRegionCombo, s.AfterRegionCapture.ToString());
        SelectComboByTag(AfterInstantCombo, s.AfterInstantCapture.ToString());

        AllMonitorsCheck.IsChecked = s.FullScreenCapturesAllMonitors;
        CopyOnSaveCheck.IsChecked = s.CopyToClipboardAfterSave;
        ShowNotificationsCheck.IsChecked = s.ShowNotifications;
        RunAtStartupCheck.IsChecked = s.RunAtStartup || SettingsService.IsRunAtStartupEnabled();

        EnableHistoryCheck.IsChecked = s.EnableHistory;
        SelectOrInsertHistoryLimit(s.HistoryMaxItems);
        HistoryLimitCombo.IsEnabled = s.EnableHistory;

        AutoCheckUpdatesCheck.IsChecked = s.AutoCheckUpdates;
        AutoInstallUpdatesCheck.IsChecked = s.AutoInstallUpdates;
        VersionText.Text = $"v{UpdateService.FormatVersion(UpdateService.GetCurrentAppVersion())}";

        UpdateFilePreview();
        ValidateHotkeyConflicts();
    }

    public void SetUpdateStatus(string statusText)
    {
        UpdateStatusText.Text = statusText;
        UpdateStatusText.Visibility = string.IsNullOrWhiteSpace(statusText)
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e)
    {
        if (_onCheckUpdatesAsync is null)
            return;

        CheckUpdatesButton.IsEnabled = false;
        CheckUpdatesButton.Content = "Проверка…";
        try
        {
            UpdateCheckResult result = await _onCheckUpdatesAsync();
            SetUpdateStatus(UpdateService.FormatCheckStatusText(result, UpdateService.GetCurrentAppVersion()));
            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Update is not null:
                    _onUpdateFound?.Invoke(result.Update);
                    break;
                case UpdateCheckStatus.Failed:
                    MessageBox.Show(
                        this,
                        result.ErrorMessage ?? "Не удалось проверить наличие обновлений.",
                        "Ошибка проверки обновлений",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    break;
            }
        }
        finally
        {
            CheckUpdatesButton.Content = "Проверить";
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private void SelectOrInsertHistoryLimit(int maxItems)
    {
        int normalized = maxItems <= 0 ? ScreenshotHistoryService.DefaultMaxItems : maxItems;
        string tag = normalized.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (ComboBoxItem item in HistoryLimitCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                HistoryLimitCombo.SelectedItem = item;
                return;
            }
        }

        var custom = new ComboBoxItem
        {
            Content = $"{normalized} снимков",
            Tag = tag
        };
        HistoryLimitCombo.Items.Add(custom);
        HistoryLimitCombo.SelectedItem = custom;
    }

    private int GetSelectedHistoryLimit()
    {
        if (HistoryLimitCombo.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int limit) &&
            limit > 0)
        {
            return limit;
        }
        return ScreenshotHistoryService.DefaultMaxItems;
    }

    private void OnEnableHistoryChanged(object sender, RoutedEventArgs e)
    {
        if (HistoryLimitCombo is not null)
        {
            HistoryLimitCombo.IsEnabled = EnableHistoryCheck.IsChecked == true;
        }
    }

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private SaveImageFormat GetSelectedFormat()
    {
        if (FormatComboBox.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<SaveImageFormat>(item.Tag?.ToString(), out var fmt))
        {
            return fmt;
        }
        return SaveImageFormat.Png;
    }

    private AfterCaptureAction GetSelectedAction(ComboBox combo, AfterCaptureAction fallback)
    {
        if (combo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<AfterCaptureAction>(item.Tag?.ToString(), out var action))
        {
            return action;
        }
        return fallback;
    }

    private bool ValidateHotkeyConflicts()
    {
        var entries = new (string Name, HotkeyBinding Binding)[]
        {
            ("Снимок области", RegionHotkeyBox.Binding),
            ("Выбор окна", WindowPickerHotkeyBox.Binding),
            ("Активное окно", ActiveWindowHotkeyBox.Binding),
            ("Весь экран", FullScreenHotkeyBox.Binding),
            ("История скриншотов", HistoryHotkeyBox.Binding),
            ("Повторить область", RepeatRegionHotkeyBox.Binding),
            ("Скриншот с прокруткой", ScrollingCaptureHotkeyBox.Binding),
            ("Отложенный снимок", DelayedCaptureHotkeyBox.Binding)
        };

        var conflicts = new List<string>();
        for (int i = 0; i < entries.Length; i++)
        {
            for (int j = i + 1; j < entries.Length; j++)
            {
                if (entries[i].Binding.ConflictsWith(entries[j].Binding))
                {
                    conflicts.Add($"«{entries[i].Name}» и «{entries[j].Name}» ({entries[i].Binding.DisplayText})");
                }
            }
        }

        if (conflicts.Count > 0)
        {
            ConflictWarningText.Text = "Конфликт горячих клавиш: " + string.Join("; ", conflicts);
            ConflictWarningText.Visibility = Visibility.Visible;
            SaveButton.IsEnabled = false;
            return false;
        }

        ConflictWarningText.Visibility = Visibility.Collapsed;
        SaveButton.IsEnabled = true;
        return true;
    }

    private void UpdateFilePreview()
    {
        if (FilePreviewText is null || FilePatternTextBox is null) return;
        string example = SettingsService.FormatFileName(FilePatternTextBox.Text, DateTime.Now, GetSelectedFormat());
        FilePreviewText.Text = $"Пример: {example}";
    }

    private void UpdateJpegQualityUi()
    {
        if (JpegQualityPanel is null || JpegQualityLabel is null) return;
        JpegQualityPanel.Visibility = GetSelectedFormat() == SaveImageFormat.Jpeg
            ? Visibility.Visible
            : Visibility.Collapsed;
        JpegQualityLabel.Text = $"{(int)Math.Round(JpegQualitySlider.Value)}%";
    }

    private void OnResetHotkeysClick(object sender, RoutedEventArgs e)
    {
        RegionHotkeyBox.Binding = new HotkeyBinding(Key.Snapshot);
        WindowPickerHotkeyBox.Binding = new HotkeyBinding(Key.W, ctrl: true, shift: true);
        ActiveWindowHotkeyBox.Binding = new HotkeyBinding(Key.Snapshot, alt: true);
        FullScreenHotkeyBox.Binding = new HotkeyBinding(Key.Snapshot, ctrl: true);
        HistoryHotkeyBox.Binding = new HotkeyBinding(Key.H, ctrl: true, shift: true);
        RepeatRegionHotkeyBox.Binding = new HotkeyBinding(Key.R, ctrl: true, shift: true);
        ScrollingCaptureHotkeyBox.Binding = new HotkeyBinding(Key.S, ctrl: true, shift: true);
        DelayedCaptureHotkeyBox.Binding = new HotkeyBinding(Key.None);
        ValidateHotkeyConflicts();
    }

    private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для сохранения скриншотов",
            InitialDirectory = SaveDirTextBox.Text
        };
        if (dialog.ShowDialog(this) == true)
        {
            SaveDirTextBox.Text = dialog.FolderName;
        }
    }

    private AppTheme GetSelectedTheme()
    {
        if (ThemeCombo.SelectedItem is ComboBoxItem item &&
            Enum.TryParse<AppTheme>(item.Tag?.ToString(), out var theme))
        {
            return theme;
        }
        return AppTheme.System;
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        ThemeService.ApplyTheme(GetSelectedTheme());
    }

    private void OnFilePreviewChanged(object sender, TextChangedEventArgs e) => UpdateFilePreview();

    private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateJpegQualityUi();
        UpdateFilePreview();
    }

    private void OnJpegQualityChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateJpegQualityUi();

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!ValidateHotkeyConflicts())
            return;

        ResultSettings = new AppSettings
        {
            RegionHotkey = RegionHotkeyBox.Binding.Clone(),
            WindowPickerHotkey = WindowPickerHotkeyBox.Binding.Clone(),
            ActiveWindowHotkey = ActiveWindowHotkeyBox.Binding.Clone(),
            FullScreenHotkey = FullScreenHotkeyBox.Binding.Clone(),
            HistoryHotkey = HistoryHotkeyBox.Binding.Clone(),
            RepeatRegionHotkey = RepeatRegionHotkeyBox.Binding.Clone(),
            ScrollingCaptureHotkey = ScrollingCaptureHotkeyBox.Binding.Clone(),
            DelayedCaptureHotkey = DelayedCaptureHotkeyBox.Binding.Clone(),
            SaveDirectory = string.IsNullOrWhiteSpace(SaveDirTextBox.Text)
                ? AppSettings.GetDefaultSaveDirectory()
                : SaveDirTextBox.Text.Trim(),
            FileNamePattern = string.IsNullOrWhiteSpace(FilePatternTextBox.Text)
                ? "Screenshot_yyyy-MM-dd_HH-mm-ss"
                : FilePatternTextBox.Text.Trim(),
            ImageFormat = GetSelectedFormat(),
            JpegQuality = (int)Math.Round(JpegQualitySlider.Value),
            Theme = GetSelectedTheme(),
            AfterRegionCapture = GetSelectedAction(AfterRegionCombo, AfterCaptureAction.OpenEditor),
            AfterInstantCapture = GetSelectedAction(AfterInstantCombo, AfterCaptureAction.OpenEditor),
            FullScreenCapturesAllMonitors = AllMonitorsCheck.IsChecked == true,
            CopyToClipboardAfterSave = CopyOnSaveCheck.IsChecked == true,
            ShowNotifications = ShowNotificationsCheck.IsChecked == true,
            RunAtStartup = RunAtStartupCheck.IsChecked == true,
            EnableHistory = EnableHistoryCheck.IsChecked == true,
            HistoryMaxItems = GetSelectedHistoryLimit(),
            AutoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true,
            AutoInstallUpdates = AutoInstallUpdatesCheck.IsChecked == true,
            LastUpdateCheckUtc = ResultSettings.LastUpdateCheckUtc,
            LastNotifiedUpdateVersion = ResultSettings.LastNotifiedUpdateVersion,
            LastUpdateToastUtc = ResultSettings.LastUpdateToastUtc,
            UpdateSnoozeUntilUtc = ResultSettings.UpdateSnoozeUntilUtc,
            UpdateRemindCount = ResultSettings.UpdateRemindCount,
            LastRegionX = ResultSettings.LastRegionX,
            LastRegionY = ResultSettings.LastRegionY,
            LastRegionWidth = ResultSettings.LastRegionWidth,
            LastRegionHeight = ResultSettings.LastRegionHeight,
            CaptureDelaySeconds = ResultSettings.CaptureDelaySeconds,
            OcrStripLineBreaks = ResultSettings.OcrStripLineBreaks
        };

        DialogResult = true;
        Close();
    }
}
