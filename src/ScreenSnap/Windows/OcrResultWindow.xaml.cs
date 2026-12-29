using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using ScreenSnap.Native;
using ScreenSnap.Services;

namespace ScreenSnap.Windows;

public partial class OcrResultWindow : Window
{
    private readonly IReadOnlyList<string> _rawLines;
    private readonly Action<bool>? _onStripPreferenceChanged;
    private readonly Action<string, string, ToastKind, string?>? _onNotify;
    private bool _loading;

    public OcrResultWindow(
        IReadOnlyList<string> lines,
        string? languageTag,
        bool stripLineBreaks,
        Action<bool>? onStripPreferenceChanged = null,
        Action<string, string, ToastKind, string?>? onNotify = null)
    {
        InitializeComponent();
        _rawLines = lines ?? Array.Empty<string>();
        _onStripPreferenceChanged = onStripPreferenceChanged;
        _onNotify = onNotify;

        SourceInitialized += (_, _) => NativeMethods.ApplyWindowChromeTheme(this, ThemeService.IsDark);

        _loading = true;
        StripLineBreaksCheck.IsChecked = stripLineBreaks;
        LanguageBadgeText.Text = string.IsNullOrWhiteSpace(languageTag) ? "OCR" : languageTag;
        RecognizedTextBox.Text = OcrService.FormatRecognizedText(_rawLines, stripLineBreaks);
        _loading = false;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        };
    }

    private void OnStripOptionChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool strip = StripLineBreaksCheck.IsChecked == true;
        RecognizedTextBox.Text = OcrService.FormatRecognizedText(_rawLines, strip);
        _onStripPreferenceChanged?.Invoke(strip);
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(RecognizedTextBox.Text ?? string.Empty);
            _onNotify?.Invoke("Текст скопирован", "Распознанный текст помещён в буфер обмена.", ToastKind.Success, null);
            Close();
        }
        catch (Exception ex)
        {
            _onNotify?.Invoke("Ошибка буфера", ex.Message, ToastKind.Warning, null);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
