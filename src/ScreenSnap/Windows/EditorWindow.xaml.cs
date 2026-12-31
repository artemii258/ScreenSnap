using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using ScreenSnap.Annotations;
using ScreenSnap.Models;
using ScreenSnap.Native;
using ScreenSnap.Services;

namespace ScreenSnap.Windows;

public partial class EditorWindow : Window
{
    private const long MaxCanvasShadowPixels = 4_000_000;

    private static readonly Color[] PresetColors =
    {
        Color.FromRgb(239, 68, 68),   // Red
        Color.FromRgb(249, 115, 22),  // Orange
        Color.FromRgb(234, 179, 8),   // Yellow
        Color.FromRgb(34, 197, 94),   // Green
        Color.FromRgb(56, 189, 248),  // Cyan
        Color.FromRgb(59, 130, 246),  // Blue
        Color.FromRgb(168, 85, 247),  // Purple
        Color.FromRgb(248, 250, 252), // White
        Color.FromRgb(15, 23, 42)     // Dark
    };

    private readonly AppSettings _settings;
    private readonly Action<BitmapSource> _onPinRequested;
    private readonly Action<string, string, ToastKind, string?> _onNotify;
    private readonly Action<BitmapSource, string?>? _onExported;
    private readonly Action<bool>? _onOcrStripPreferenceChanged;
    private readonly Button[] _swatchButtons;
    private readonly BeautifyOptions _beautifyOptions = new();
    private readonly SolidColorBrush _pickedColorSwatchBrush = new(PresetColors[0]);
    private readonly SolidColorBrush _customColorDotBrush = new(PresetColors[0]);
    private readonly System.Windows.Media.Effects.DropShadowEffect? _canvasShadowEffect;
    private Button[] _beautifyPresetButtons = Array.Empty<Button>();
    private Color _regularColor = PresetColors[0];
    private Color _highlighterColor = PresetColors[2];
    private Color _solidRedactColor = PresetColors[8];

    private double _zoom = 1.0;
    private bool _suppressStyleSync;
    private bool _isSaving;
    private bool _isPanning;
    private bool _spaceHeld;
    private Point _panStartPoint;
    private double _panStartH;
    private double _panStartV;

    public EditorWindow(
        BitmapSource image,
        AppSettings settings,
        Action<BitmapSource> onPinRequested,
        Action<string, string, ToastKind, string?> onNotify,
        Action<BitmapSource, string?>? onExported = null,
        Action<bool>? onOcrStripPreferenceChanged = null)
    {
        InitializeComponent();

        _settings = settings;
        _onPinRequested = onPinRequested;
        _onNotify = onNotify;
        _onExported = onExported;
        _onOcrStripPreferenceChanged = onOcrStripPreferenceChanged;

        PickedColorSwatch.Background = _pickedColorSwatchBrush;
        CustomColorDot.Fill = _customColorDotBrush;
        _canvasShadowEffect = CanvasShadowEffect;

        _swatchButtons = BuildColorSwatches();
        _beautifyPresetButtons = BuildBeautifyPresets();

        SourceInitialized += (_, _) => NativeMethods.ApplyWindowChromeTheme(this, ThemeService.IsDark);

        EditorCanvas.HistoryChanged += (_, _) => UpdateHistoryButtons();
        EditorCanvas.SelectionChanged += (_, item) => OnCanvasSelectionChanged(item);
        EditorCanvas.ToolChanged += (_, tool) => SyncToolButtons(tool);
        EditorCanvas.ImageChanged += (_, img) =>
        {
            UpdateDimensionsLabel(img);
            UpdateBeautifyPreview();
        };
        EditorCanvas.StepNumberChanged += (_, next) => NextStepText.Text = $"След: {next}";
        EditorCanvas.ColorHovered += (_, info) => UpdateColorPickerHud(info.Color);
        EditorCanvas.ColorPicked += (_, info) => HandleColorPicked(info.Color, info.CopyRgb);

        EditorCanvas.ActiveColor = PresetColors[0];
        EditorCanvas.StrokeThickness = 3.5;
        EditorCanvas.LoadImage(image);
        UpdateDimensionsLabel(image);
        HighlightActiveSwatch(PresetColors[0]);
        UpdateContextualPanels();

        SizeWindowToImage(image);

        PreviewKeyDown += OnWindowPreviewKeyDown;
        PreviewKeyUp += OnWindowPreviewKeyUp;
        Deactivated += (_, _) =>
        {
            _spaceHeld = false;
            if (_isPanning)
            {
                _isPanning = false;
                CanvasScrollViewer.ReleaseMouseCapture();
                Cursor = Cursors.Arrow;
            }
        };
        CanvasScrollViewer.LostMouseCapture += (_, _) =>
        {
            if (_isPanning)
            {
                _isPanning = false;
                Cursor = Cursors.Arrow;
            }
        };
        Loaded += (_, _) => FitToWindowIfLarger();
        Closed += OnWindowClosed;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        EditorCanvas.ReleaseResources();
        CanvasFrameBorder.Effect = null;
        BeautifyPreviewBorder.Background = null;
    }

    private Button[] BuildColorSwatches()
    {
        var buttons = new Button[PresetColors.Length];
        for (int i = 0; i < PresetColors.Length; i++)
        {
            Color color = PresetColors[i];
            var dot = new Ellipse
            {
                Width = 18,
                Height = 18,
                Fill = new SolidColorBrush(color),
                Stroke = color == PresetColors[7] ? new SolidColorBrush(Color.FromRgb(100, 116, 139)) : Brushes.Transparent,
                StrokeThickness = 1
            };

            var btn = new Button
            {
                Width = 26,
                Height = 26,
                Margin = new Thickness(1, 0, 1, 0),
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand,
                Tag = color,
                Content = dot,
                ToolTip = $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            };

            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(13));
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
            var contentFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            contentFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            contentFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(contentFactory);
            template.VisualTree = borderFactory;
            btn.Template = template;

            btn.Click += (_, _) => SetActiveColor(color);
            ColorSwatchesPanel.Children.Add(btn);
            buttons[i] = btn;
        }
        return buttons;
    }

    private void HighlightActiveSwatch(Color color)
    {
        foreach (var btn in _swatchButtons)
        {
            var c = (Color)btn.Tag;
            if (c == color)
                btn.SetResourceReference(BorderBrushProperty, "AccentBrush");
            else
                btn.BorderBrush = Brushes.Transparent;
        }
        _customColorDotBrush.Color = color;
    }

    private void SizeWindowToImage(BitmapSource image)
    {
        Rect work = SystemParameters.WorkArea;
        if (work.Width * 0.9 < MinWidth) MinWidth = Math.Max(420, work.Width * 0.9);
        if (work.Height * 0.9 < MinHeight) MinHeight = Math.Max(320, work.Height * 0.9);

        double maxW = Math.Max(MinWidth, work.Width * 0.9);
        double maxH = Math.Max(MinHeight, work.Height * 0.9);
        Width = Math.Clamp(image.PixelWidth + 130, MinWidth, maxW);
        Height = Math.Clamp(image.PixelHeight + 300, MinHeight, maxH);
    }

    private void FitToWindowIfLarger()
    {
        if (EditorCanvas.BaseImage is null) return;
        double availW = CanvasScrollViewer.ActualWidth - 70;
        double availH = CanvasScrollViewer.ActualHeight - 70;
        if (availW <= 100 || availH <= 100) return;

        double imgW = EditorCanvas.BaseImage.PixelWidth;
        double imgH = EditorCanvas.BaseImage.PixelHeight;
        double fit = Math.Min(1.0, Math.Min(availW / imgW, availH / imgH));
        if (fit >= 0.96) fit = 1.0;
        SetZoom(Math.Clamp(fit, 0.25, 1.0));
    }

    private void SetZoom(double newZoom)
    {
        _zoom = Math.Clamp(newZoom, 0.25, 5.0);
        ZoomTransform.ScaleX = _zoom;
        ZoomTransform.ScaleY = _zoom;
        ZoomPercentText.Text = $"{(int)Math.Round(_zoom * 100)}%";
        RenderOptions.SetBitmapScalingMode(
            EditorCanvas,
            _zoom > 2.0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        UpdateBeautifyPreview();
    }

    private void UpdateDimensionsLabel(BitmapSource img)
    {
        DimensionsText.Text = $"{img.PixelWidth} × {img.PixelHeight} пикс.";
    }

    private Button[] BuildBeautifyPresets()
    {
        var list = new Button[BeautifyPreset.Presets.Count];
        for (int i = 0; i < BeautifyPreset.Presets.Count; i++)
        {
            BeautifyPreset preset = BeautifyPreset.Presets[i];
            var dot = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = BeautifyProcessor.CreatePresetBrush(preset.Id),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1)
            };
            var btn = new Button
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(1, 0, 1, 0),
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand,
                Tag = preset.Id,
                Content = dot,
                ToolTip = preset.Name
            };
            var template = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(BorderThicknessProperty));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cp);
            template.VisualTree = borderFactory;
            btn.Template = template;
            btn.Click += (_, _) =>
            {
                _beautifyOptions.PresetId = preset.Id;
                HighlightActiveBeautifyPreset();
                UpdateBeautifyPreview();
            };
            BeautifyPresetsPanel.Children.Add(btn);
            list[i] = btn;
        }
        HighlightActiveBeautifyPreset();
        return list;
    }

    private void HighlightActiveBeautifyPreset()
    {
        foreach (Button btn in _beautifyPresetButtons)
        {
            if (string.Equals(btn.Tag as string, _beautifyOptions.PresetId, StringComparison.Ordinal))
                btn.SetResourceReference(BorderBrushProperty, "AccentBrush");
            else
                btn.BorderBrush = Brushes.Transparent;
        }
    }

    internal void SetBeautifyForPreview(bool enabled, string? presetId = null)
    {
        _beautifyOptions.Enabled = enabled;
        if (presetId is not null) _beautifyOptions.PresetId = presetId;
        BeautifyToggleBtn.IsChecked = enabled;
        BeautifyOptionsPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        HighlightActiveBeautifyPreset();
        UpdateBeautifyPreview();
    }

    private void UpdateBeautifyPreview()
    {
        if (BeautifyPreviewBorder is null || CanvasFrameBorder is null)
            return;

        bool allowShadow = _canvasShadowEffect is not null
            && (EditorCanvas.BaseImage is null
                || (long)EditorCanvas.BaseImage.PixelWidth * EditorCanvas.BaseImage.PixelHeight <= MaxCanvasShadowPixels);
        CanvasFrameBorder.Effect = allowShadow ? _canvasShadowEffect : null;

        if (!_beautifyOptions.Enabled)
        {
            BeautifyPreviewBorder.Background = Brushes.Transparent;
            BeautifyPreviewBorder.Padding = new Thickness(0);
            BeautifyPreviewBorder.CornerRadius = new CornerRadius(0);
            CanvasFrameBorder.CornerRadius = new CornerRadius(0);
            EditorCanvas.Clip = null;
            if (allowShadow)
            {
                _canvasShadowEffect!.Opacity = 0.32;
                _canvasShadowEffect.BlurRadius = 22;
            }
            return;
        }

        double pad = Math.Clamp(_beautifyOptions.Padding, 0, 96);
        double rad = Math.Clamp(_beautifyOptions.CornerRadius, 0, 32);
        BeautifyPreviewBorder.Background = BeautifyProcessor.CreatePresetBrush(_beautifyOptions.PresetId);
        BeautifyPreviewBorder.Padding = new Thickness(pad * _zoom);
        BeautifyPreviewBorder.CornerRadius = new CornerRadius(Math.Min(18, rad * 0.65));
        CanvasFrameBorder.CornerRadius = new CornerRadius(rad);
        if (EditorCanvas.BaseImage is not null && rad > 0 && EditorCanvas.ActiveTool != EditorTool.Crop)
        {
            var clip = new RectangleGeometry(new Rect(0, 0, EditorCanvas.BaseImage.PixelWidth, EditorCanvas.BaseImage.PixelHeight), rad, rad);
            clip.Freeze();
            EditorCanvas.Clip = clip;
        }
        else
        {
            EditorCanvas.Clip = null;
        }
        if (allowShadow)
        {
            _canvasShadowEffect!.Opacity = _beautifyOptions.ShadowOpacity;
            _canvasShadowEffect.BlurRadius = Math.Clamp(pad * 0.9, 12, 44);
        }
    }

    private void UpdateColorPickerHud(Color color)
    {
        _pickedColorSwatchBrush.Color = color;
        PickedColorHexText.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        PickedColorRgbText.Text = $"rgb({color.R}, {color.G}, {color.B})";
    }

    private void HandleColorPicked(Color color, bool copyRgb)
    {
        UpdateColorPickerHud(color);
        string text = copyRgb ? $"rgb({color.R}, {color.G}, {color.B})" : $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        try
        {
            Clipboard.SetText(text);
            _regularColor = color;
            EditorCanvas.ActiveColor = color;
            HighlightActiveSwatch(color);
            _onNotify("Цвет скопирован", text, ToastKind.Success, null);
        }
        catch (Exception ex)
        {
            _onNotify("Ошибка буфера", ex.Message, ToastKind.Warning, null);
        }
    }

    private void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = EditorCanvas.History.CanUndo;
        RedoButton.IsEnabled = EditorCanvas.History.CanRedo;
        bool hasSel = EditorCanvas.SelectedAnnotation is not null;
        DeleteButton.IsEnabled = hasSel;
        DuplicateButton.IsEnabled = hasSel;
        BringFrontButton.IsEnabled = hasSel;
        SendBackButton.IsEnabled = hasSel;

        if (EditorCanvas.SelectedAnnotation is not null)
        {
            SyncStyleControlsFromSelection(EditorCanvas.SelectedAnnotation);
        }
    }

    private void SyncToolButtons(EditorTool tool)
    {
        RadioButton? btn = tool switch
        {
            EditorTool.Select => ToolSelectBtn,
            EditorTool.Arrow => ToolArrowBtn,
            EditorTool.Line => ToolLineBtn,
            EditorTool.Rectangle => ToolRectBtn,
            EditorTool.Ellipse => ToolEllipseBtn,
            EditorTool.Pen => ToolPenBtn,
            EditorTool.Highlighter => ToolHighlighterBtn,
            EditorTool.Text => ToolTextBtn,
            EditorTool.Blur => ToolBlurBtn,
            EditorTool.Step => ToolStepBtn,
            EditorTool.Crop => ToolCropBtn,
            EditorTool.ColorPicker => ToolColorPickerBtn,
            EditorTool.Ruler => ToolRulerBtn,
            _ => null
        };
        if (btn is not null) btn.IsChecked = true;
        if (EditorCanvas.SelectedAnnotation is null)
        {
            if (tool == EditorTool.Highlighter)
            {
                EditorCanvas.ActiveColor = _highlighterColor;
                HighlightActiveSwatch(_highlighterColor);
            }
            else if (tool == EditorTool.Blur && EditorCanvas.ActiveBlurMode == BlurMode.Solid)
            {
                EditorCanvas.ActiveColor = _solidRedactColor;
                HighlightActiveSwatch(_solidRedactColor);
            }
            else if (tool is not EditorTool.ColorPicker and not EditorTool.Ruler and not EditorTool.Crop and not EditorTool.Blur)
            {
                EditorCanvas.ActiveColor = _regularColor;
                HighlightActiveSwatch(_regularColor);
            }
        }
        UpdateContextualPanels();
        UpdateBeautifyPreview();
    }

    private void OnCanvasSelectionChanged(AnnotationItem? selected)
    {
        bool hasSel = selected is not null;
        DeleteButton.IsEnabled = hasSel;
        DuplicateButton.IsEnabled = hasSel;
        BringFrontButton.IsEnabled = hasSel;
        SendBackButton.IsEnabled = hasSel;

        if (selected is not null)
        {
            SyncStyleControlsFromSelection(selected);
        }
        else if (EditorCanvas.ActiveTool == EditorTool.Blur)
        {
            _suppressStyleSync = true;
            try
            {
                BlurMode mode = EditorCanvas.ActiveBlurMode;
                BlurModePixelateBtn.IsChecked = mode == BlurMode.Pixelate;
                BlurModeBoxBtn.IsChecked = mode == BlurMode.BoxBlur;
                BlurModeSolidBtn.IsChecked = mode == BlurMode.Solid;
                BlurStrengthSlider.IsEnabled = mode != BlurMode.Solid;
                BlurStrengthSlider.Value = Math.Clamp(EditorCanvas.BlurStrength, 4, 36);
                BlurStrengthText.Text = EditorCanvas.BlurStrength.ToString();
                if (mode == BlurMode.Solid)
                {
                    EditorCanvas.ActiveColor = _solidRedactColor;
                    HighlightActiveSwatch(_solidRedactColor);
                }
            }
            finally
            {
                _suppressStyleSync = false;
            }
        }

        UpdateContextualPanels();
    }

    private void SyncStyleControlsFromSelection(AnnotationItem selected)
    {
        _suppressStyleSync = true;
        try
        {
            if (selected is not BlurAnnotation)
            {
                EditorCanvas.ActiveColor = selected.Color;
                HighlightActiveSwatch(selected.Color);
            }

            if (selected is not TextAnnotation and not BlurAnnotation)
            {
                ThicknessSlider.Value = Math.Clamp(selected.StrokeThickness, 1, 24);
                ThicknessValueText.Text = $"{selected.StrokeThickness:0.#}";
            }

            if (selected is RectangleAnnotation r) ShapeFillToggle.IsChecked = r.IsFilled;
            else if (selected is EllipseAnnotation el) ShapeFillToggle.IsChecked = el.IsFilled;
            else if (selected is FreehandAnnotation fh && fh.IsHighlighter)
            {
                HighlighterStraightToggle.IsChecked = fh.IsStraightLine;
                int pct = (int)Math.Round(Math.Clamp(fh.HighlighterOpacity, 0.15, 0.85) * 100.0);
                HighlighterOpacitySlider.Value = Math.Clamp(pct, 15, 75);
                HighlighterOpacityText.Text = $"{(int)Math.Round(HighlighterOpacitySlider.Value)}%";
            }
            else if (selected is TextAnnotation t)
            {
                FontSizeSlider.Value = Math.Clamp(t.FontSize, 12, 72);
                FontSizeValueText.Text = $"{(int)Math.Round(t.FontSize)}";
                TextBgToggle.IsChecked = t.HasBackground;
            }
            else if (selected is BlurAnnotation b)
            {
                BlurModePixelateBtn.IsChecked = b.Mode == BlurMode.Pixelate;
                BlurModeBoxBtn.IsChecked = b.Mode == BlurMode.BoxBlur;
                BlurModeSolidBtn.IsChecked = b.Mode == BlurMode.Solid;
                BlurStrengthSlider.IsEnabled = b.Mode != BlurMode.Solid;
                BlurStrengthSlider.Value = Math.Clamp(b.Strength, 4, 36);
                BlurStrengthText.Text = b.Strength.ToString();
                if (b.Mode == BlurMode.Solid)
                {
                    EditorCanvas.ActiveColor = b.Color;
                    HighlightActiveSwatch(b.Color);
                }
            }
        }
        finally
        {
            _suppressStyleSync = false;
        }
    }

    private void UpdateContextualPanels()
    {
        EditorTool tool = EditorCanvas.ActiveTool;
        AnnotationItem? sel = EditorCanvas.SelectedAnnotation;

        bool showFill = tool is EditorTool.Rectangle or EditorTool.Ellipse
            || sel is RectangleAnnotation or EllipseAnnotation;
        bool showHighlighter = tool == EditorTool.Highlighter || sel is FreehandAnnotation { IsHighlighter: true };
        bool showText = tool == EditorTool.Text || sel is TextAnnotation;
        bool showBlur = tool == EditorTool.Blur || sel is BlurAnnotation;
        bool showStep = tool == EditorTool.Step;
        bool showCrop = tool == EditorTool.Crop;
        bool showPicker = tool == EditorTool.ColorPicker;
        bool showRuler = tool == EditorTool.Ruler;
        bool showThickness = !showCrop && !showBlur && !showText && !showPicker && !showRuler;

        FillOptionsPanel.Visibility = showFill ? Visibility.Visible : Visibility.Collapsed;
        HighlighterOptionsPanel.Visibility = showHighlighter ? Visibility.Visible : Visibility.Collapsed;
        TextOptionsPanel.Visibility = showText ? Visibility.Visible : Visibility.Collapsed;
        BlurOptionsPanel.Visibility = showBlur ? Visibility.Visible : Visibility.Collapsed;
        StepOptionsPanel.Visibility = showStep ? Visibility.Visible : Visibility.Collapsed;
        CropOptionsPanel.Visibility = showCrop ? Visibility.Visible : Visibility.Collapsed;
        ColorPickerHudPanel.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;
        BeautifyOptionsPanel.Visibility = _beautifyOptions.Enabled ? Visibility.Visible : Visibility.Collapsed;
        ThicknessPanel.Visibility = showThickness ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetActiveColor(Color color)
    {
        if (EditorCanvas.ActiveTool == EditorTool.Highlighter || EditorCanvas.SelectedAnnotation is FreehandAnnotation { IsHighlighter: true })
            _highlighterColor = color;
        else if ((EditorCanvas.ActiveTool == EditorTool.Blur && EditorCanvas.ActiveBlurMode == BlurMode.Solid)
                 || EditorCanvas.SelectedAnnotation is BlurAnnotation { Mode: BlurMode.Solid })
            _solidRedactColor = color;
        else
            _regularColor = color;

        EditorCanvas.ActiveColor = color;
        HighlightActiveSwatch(color);

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is not null)
        {
            if (EditorCanvas.SelectedAnnotation is not BlurAnnotation || EditorCanvas.SelectedAnnotation is BlurAnnotation { Mode: BlurMode.Solid })
            {
                EditorCanvas.ApplyStyleToSelection(item => item.Color = color, "Изменить цвет");
            }
        }
    }

    private void OnToolButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag && Enum.TryParse<EditorTool>(tag, out var tool))
        {
            EditorCanvas.ActiveTool = tool;
        }
    }

    private void OnCustomColorClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(EditorCanvas.ActiveColor.R, EditorCanvas.ActiveColor.G, EditorCanvas.ActiveColor.B)
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            SetActiveColor(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
        }
    }

    private void OnThicknessPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && double.TryParse(btn.Tag?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double val))
        {
            ThicknessSlider.Value = val;
        }
    }

    private void OnThicknessSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ThicknessValueText is null) return;
        double val = Math.Round(e.NewValue, 1);
        ThicknessValueText.Text = $"{val:0.#}";
        EditorCanvas.StrokeThickness = val;

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is not null && EditorCanvas.SelectedAnnotation is not BlurAnnotation and not TextAnnotation)
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                item.StrokeThickness = val;
                if (item is StepNumberAnnotation step)
                {
                    step.Radius = Math.Clamp(12.0 + val * 1.4, 14.0, 28.0);
                }
            }, "Изменить толщину", coalesce: true);
        }
    }

    private void OnShapeFillToggleClick(object sender, RoutedEventArgs e)
    {
        bool filled = ShapeFillToggle.IsChecked == true;
        EditorCanvas.ShapeFilled = filled;

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is RectangleAnnotation or EllipseAnnotation)
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                if (item is RectangleAnnotation r) r.IsFilled = filled;
                else if (item is EllipseAnnotation el) el.IsFilled = filled;
            }, "Переключить заливку");
        }
    }

    private void OnHighlighterStraightToggleClick(object sender, RoutedEventArgs e)
    {
        bool straight = HighlighterStraightToggle.IsChecked == true;
        EditorCanvas.HighlighterStraightLine = straight;

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is FreehandAnnotation { IsHighlighter: true })
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                if (item is FreehandAnnotation fh) fh.IsStraightLine = straight;
            }, "Режим маркера");
        }
    }

    private void OnHighlighterOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (HighlighterOpacityText is null) return;
        int pct = (int)Math.Round(e.NewValue);
        double opacity = Math.Clamp(pct / 100.0, 0.15, 0.85);
        HighlighterOpacityText.Text = $"{pct}%";
        EditorCanvas.HighlighterOpacity = opacity;

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is FreehandAnnotation { IsHighlighter: true })
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                if (item is FreehandAnnotation fh) fh.HighlighterOpacity = opacity;
            }, "Прозрачность маркера", coalesce: true);
        }
    }

    private void OnFontSizeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeValueText is null) return;
        double val = Math.Round(e.NewValue);
        FontSizeValueText.Text = $"{(int)val}";
        EditorCanvas.TextFontSize = val;

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is TextAnnotation)
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                if (item is TextAnnotation t) t.FontSize = val;
            }, "Изменить размер шрифта", coalesce: true);
        }
    }

    private void OnTextBgToggleClick(object sender, RoutedEventArgs e)
    {
        bool hasBg = TextBgToggle.IsChecked == true;
        EditorCanvas.TextHasBackground = hasBg;

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is TextAnnotation)
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                if (item is TextAnnotation t) t.HasBackground = hasBg;
            }, "Переключить подложку");
        }
    }

    private void OnBlurModePixelateClick(object sender, RoutedEventArgs e)
    {
        BlurModePixelateBtn.IsChecked = true;
        BlurModeBoxBtn.IsChecked = false;
        BlurModeSolidBtn.IsChecked = false;
        BlurStrengthSlider.IsEnabled = true;
        SetBlurMode(BlurMode.Pixelate);
    }

    private void OnBlurModeBoxClick(object sender, RoutedEventArgs e)
    {
        BlurModePixelateBtn.IsChecked = false;
        BlurModeBoxBtn.IsChecked = true;
        BlurModeSolidBtn.IsChecked = false;
        BlurStrengthSlider.IsEnabled = true;
        SetBlurMode(BlurMode.BoxBlur);
    }

    private void OnBlurModeSolidClick(object sender, RoutedEventArgs e)
    {
        BlurModePixelateBtn.IsChecked = false;
        BlurModeBoxBtn.IsChecked = false;
        BlurModeSolidBtn.IsChecked = true;
        BlurStrengthSlider.IsEnabled = false;
        EditorCanvas.ActiveColor = _solidRedactColor;
        HighlightActiveSwatch(_solidRedactColor);
        SetBlurMode(BlurMode.Solid);
    }

    private void OnBeautifyToggleClick(object sender, RoutedEventArgs e)
    {
        _beautifyOptions.Enabled = BeautifyToggleBtn.IsChecked == true;
        UpdateContextualPanels();
        UpdateBeautifyPreview();
    }

    private void OnBeautifySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BeautifyPaddingSlider is null || BeautifyRadiusSlider is null || BeautifyShadowSlider is null)
            return;

        _beautifyOptions.Padding = (int)Math.Round(BeautifyPaddingSlider.Value);
        _beautifyOptions.CornerRadius = (int)Math.Round(BeautifyRadiusSlider.Value);
        _beautifyOptions.ShadowOpacity = BeautifyShadowSlider.Value / 100.0;
        UpdateBeautifyPreview();
    }

    private void OnBringFrontClick(object sender, RoutedEventArgs e) => EditorCanvas.BringSelectedToFront();
    private void OnSendBackClick(object sender, RoutedEventArgs e) => EditorCanvas.SendSelectedToBack();
    private void OnDuplicateClick(object sender, RoutedEventArgs e) => EditorCanvas.DuplicateSelected();

    private async void OnOcrClick(object sender, RoutedEventArgs e)
    {
        OcrButton.IsEnabled = false;
        OcrButtonText.Text = "…";
        try
        {
            BitmapSource raw = EditorCanvas.RenderFinalImage();
            OcrRecognitionResult res = await OcrService.RecognizeAsync(raw, _settings.OcrStripLineBreaks);
            if (!res.Success)
            {
                _onNotify("Ошибка OCR", res.ErrorMessage ?? "Не удалось распознать текст.", ToastKind.Warning, null);
                return;
            }

            if (string.IsNullOrWhiteSpace(res.Text))
            {
                _onNotify("Текст не найден", "На изображении не удалось распознать текст.", ToastKind.Info, null);
                return;
            }

            try { Clipboard.SetText(res.Text); } catch { }
            _onNotify("Текст скопирован", $"{res.Lines.Count} строк ({res.LanguageTag})", ToastKind.Success, null);

            var dlg = new OcrResultWindow(
                res.Lines,
                res.LanguageTag,
                _settings.OcrStripLineBreaks,
                strip =>
                {
                    _settings.OcrStripLineBreaks = strip;
                    _onOcrStripPreferenceChanged?.Invoke(strip);
                },
                _onNotify)
            {
                Owner = this
            };
            dlg.ShowDialog();
        }
        finally
        {
            OcrButtonText.Text = "Текст";
            OcrButton.IsEnabled = true;
        }
    }

    private void SetBlurMode(BlurMode mode)
    {
        EditorCanvas.ActiveBlurMode = mode;
        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is BlurAnnotation)
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                if (item is BlurAnnotation b)
                {
                    bool switchingToSolid = mode == BlurMode.Solid && b.Mode != BlurMode.Solid;
                    b.Mode = mode;
                    if (switchingToSolid)
                        b.Color = _solidRedactColor;
                }
            }, "Режим скрытия");
        }
    }

    private void OnBlurStrengthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BlurStrengthText is null) return;
        int strength = (int)Math.Round(e.NewValue);
        BlurStrengthText.Text = strength.ToString();
        EditorCanvas.BlurStrength = strength;

        if (!_suppressStyleSync && EditorCanvas.SelectedAnnotation is BlurAnnotation)
        {
            EditorCanvas.ApplyStyleToSelection(item =>
            {
                if (item is BlurAnnotation b) b.Strength = strength;
            }, "Сила размытия", coalesce: true);
        }
    }

    private void OnResetStepsClick(object sender, RoutedEventArgs e) => EditorCanvas.ResetStepCounter();
    private void OnApplyCropClick(object sender, RoutedEventArgs e) => EditorCanvas.ApplyCrop();
    private void OnCancelCropClick(object sender, RoutedEventArgs e) => EditorCanvas.CancelCrop();
    private void OnUndoClick(object sender, RoutedEventArgs e) => EditorCanvas.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => EditorCanvas.Redo();
    private void OnDeleteClick(object sender, RoutedEventArgs e) => EditorCanvas.DeleteSelected();

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => SetZoom(_zoom / 1.2);
    private void OnZoomInClick(object sender, RoutedEventArgs e) => SetZoom(_zoom * 1.2);
    private void OnZoom100Click(object sender, RoutedEventArgs e) => SetZoom(1.0);

    private void OnZoomFitClick(object sender, RoutedEventArgs e)
    {
        if (EditorCanvas.BaseImage is null) return;
        double availW = CanvasScrollViewer.ActualWidth - 70;
        double availH = CanvasScrollViewer.ActualHeight - 70;
        if (availW <= 100 || availH <= 100) return;
        double fit = Math.Min(availW / EditorCanvas.BaseImage.PixelWidth, availH / EditorCanvas.BaseImage.PixelHeight);
        SetZoom(Math.Clamp(fit, 0.25, 5.0));
    }

    private void OnViewportPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            e.Handled = true;
            SetZoom(e.Delta > 0 ? _zoom * 1.15 : _zoom / 1.15);
        }
    }

    private void OnViewportPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Middle || (_spaceHeld && e.ChangedButton == MouseButton.Left))
        {
            _isPanning = true;
            _panStartPoint = e.GetPosition(CanvasScrollViewer);
            _panStartH = CanvasScrollViewer.HorizontalOffset;
            _panStartV = CanvasScrollViewer.VerticalOffset;
            CanvasScrollViewer.CaptureMouse();
            Cursor = Cursors.Hand;
            e.Handled = true;
        }
    }

    private void OnViewportPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        Point cur = e.GetPosition(CanvasScrollViewer);
        Vector delta = cur - _panStartPoint;
        CanvasScrollViewer.ScrollToHorizontalOffset(_panStartH - delta.X);
        CanvasScrollViewer.ScrollToVerticalOffset(_panStartV - delta.Y);
        e.Handled = true;
    }

    private void OnViewportPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        CanvasScrollViewer.ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
        e.Handled = true;
    }

    private void OnCopyClick(object sender, RoutedEventArgs e) => CopyImage();
    private async void OnQuickSaveClick(object sender, RoutedEventArgs e) => await QuickSaveAsync();
    private async void OnSaveAsClick(object sender, RoutedEventArgs e) => await SaveAsAsync();
    private BitmapSource RenderExportImage() =>
        BeautifyProcessor.Apply(EditorCanvas.RenderFinalImage(), _beautifyOptions);

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        BitmapSource final = RenderExportImage();
        _onPinRequested(final);
    }

    private void CopyImage()
    {
        if (_isSaving) return;
        BitmapSource final = RenderExportImage();
        if (ImageExportService.CopyToClipboard(final))
        {
            _onExported?.Invoke(final, null);
            _onNotify("Скопировано в буфер", $"{final.PixelWidth} × {final.PixelHeight} пикс.", ToastKind.Success, null);
            Close();
        }
        else
        {
            _onNotify("Ошибка буфера", "Не удалось скопировать изображение.", ToastKind.Warning, null);
        }
    }

    private async Task QuickSaveAsync()
    {
        if (_isSaving) return;
        _isSaving = true;
        QuickSaveButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
        try
        {
            BitmapSource final = RenderExportImage();
            if (!final.IsFrozen && final.CanFreeze) final.Freeze();
            string path = SettingsService.GetUniqueFilePath(_settings);
            SaveImageFormat format = _settings.ImageFormat;
            int quality = _settings.JpegQuality;
            await Task.Run(() => ImageExportService.SaveToFile(final, path, format, quality));
            if (_settings.CopyToClipboardAfterSave)
            {
                ImageExportService.CopyToClipboard(final);
            }
            _onExported?.Invoke(final, path);
            _onNotify("Скриншот сохранён", System.IO.Path.GetFileName(path), ToastKind.Success, path);
            Close();
        }
        catch (Exception ex)
        {
            _onNotify("Ошибка сохранения", ex.Message, ToastKind.Warning, null);
        }
        finally
        {
            _isSaving = false;
            QuickSaveButton.IsEnabled = true;
            CopyButton.IsEnabled = true;
        }
    }

    private async Task SaveAsAsync()
    {
        if (_isSaving) return;
        try
        {
            if (!string.IsNullOrWhiteSpace(_settings.SaveDirectory))
                Directory.CreateDirectory(_settings.SaveDirectory);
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
            _isSaving = true;
            QuickSaveButton.IsEnabled = false;
            CopyButton.IsEnabled = false;
            try
            {
                BitmapSource final = RenderExportImage();
                if (!final.IsFrozen && final.CanFreeze) final.Freeze();
                string fileName = dialog.FileName;
                SaveImageFormat format = ImageExportService.DetectFormatFromPath(fileName, _settings.ImageFormat);
                int quality = _settings.JpegQuality;
                await Task.Run(() => ImageExportService.SaveToFile(final, fileName, format, quality));
                if (_settings.CopyToClipboardAfterSave)
                {
                    ImageExportService.CopyToClipboard(final);
                }
                _onExported?.Invoke(final, fileName);
                _onNotify("Сохранено", System.IO.Path.GetFileName(fileName), ToastKind.Success, fileName);
                Close();
            }
            catch (Exception ex)
            {
                _onNotify("Ошибка сохранения", ex.Message, ToastKind.Warning, null);
            }
            finally
            {
                _isSaving = false;
                QuickSaveButton.IsEnabled = true;
                CopyButton.IsEnabled = true;
            }
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Never intercept typing while inline TextBox is active
        if (EditorCanvas.IsEditingText)
            return;

        if (e.Key == Key.Space)
        {
            _spaceHeld = true;
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control);
        bool shift = mods.HasFlag(ModifierKeys.Shift);

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.Z when shift:
                    e.Handled = true;
                    EditorCanvas.Redo();
                    return;
                case Key.Z:
                    e.Handled = true;
                    EditorCanvas.Undo();
                    return;
                case Key.Y:
                    e.Handled = true;
                    EditorCanvas.Redo();
                    return;
                case Key.C:
                    e.Handled = true;
                    CopyImage();
                    return;
                case Key.S when shift:
                    e.Handled = true;
                    _ = SaveAsAsync();
                    return;
                case Key.S:
                    e.Handled = true;
                    _ = QuickSaveAsync();
                    return;
                case Key.P:
                    e.Handled = true;
                    _onPinRequested(RenderExportImage());
                    return;
                case Key.D:
                    e.Handled = true;
                    EditorCanvas.DuplicateSelected();
                    return;
                case Key.OemCloseBrackets:
                    e.Handled = true;
                    EditorCanvas.BringSelectedToFront();
                    return;
                case Key.OemOpenBrackets:
                    e.Handled = true;
                    EditorCanvas.SendSelectedToBack();
                    return;
                case Key.D0 or Key.NumPad0:
                    e.Handled = true;
                    OnZoomFitClick(sender, e);
                    return;
                case Key.D1 or Key.NumPad1:
                    e.Handled = true;
                    SetZoom(1.0);
                    return;
                case Key.OemPlus or Key.Add:
                    e.Handled = true;
                    SetZoom(_zoom * 1.2);
                    return;
                case Key.OemMinus or Key.Subtract:
                    e.Handled = true;
                    SetZoom(_zoom / 1.2);
                    return;
            }
            return;
        }

        switch (e.Key)
        {
            case Key.Delete or Key.Back:
                if (EditorCanvas.SelectedAnnotation is not null)
                {
                    e.Handled = true;
                    EditorCanvas.DeleteSelected();
                }
                break;
            case Key.Enter when EditorCanvas.ActiveTool == EditorTool.Crop:
                e.Handled = true;
                EditorCanvas.ApplyCrop();
                break;
            case Key.Escape:
                e.Handled = true;
                if (EditorCanvas.ActiveTool == EditorTool.Crop)
                    EditorCanvas.CancelCrop();
                else if (EditorCanvas.HasRuler)
                    EditorCanvas.ClearRuler();
                else if (EditorCanvas.SelectedAnnotation is not null)
                    EditorCanvas.ClearSelection();
                else
                    Close();
                break;
            case Key.V: EditorCanvas.ActiveTool = EditorTool.Select; e.Handled = true; break;
            case Key.A: EditorCanvas.ActiveTool = EditorTool.Arrow; e.Handled = true; break;
            case Key.L: EditorCanvas.ActiveTool = EditorTool.Line; e.Handled = true; break;
            case Key.R: EditorCanvas.ActiveTool = EditorTool.Rectangle; e.Handled = true; break;
            case Key.E: EditorCanvas.ActiveTool = EditorTool.Ellipse; e.Handled = true; break;
            case Key.P: EditorCanvas.ActiveTool = EditorTool.Pen; e.Handled = true; break;
            case Key.H: EditorCanvas.ActiveTool = EditorTool.Highlighter; e.Handled = true; break;
            case Key.T: EditorCanvas.ActiveTool = EditorTool.Text; e.Handled = true; break;
            case Key.B: EditorCanvas.ActiveTool = EditorTool.Blur; e.Handled = true; break;
            case Key.N: EditorCanvas.ActiveTool = EditorTool.Step; e.Handled = true; break;
            case Key.C: EditorCanvas.ActiveTool = EditorTool.Crop; e.Handled = true; break;
            case Key.I: EditorCanvas.ActiveTool = EditorTool.ColorPicker; e.Handled = true; break;
            case Key.M: EditorCanvas.ActiveTool = EditorTool.Ruler; e.Handled = true; break;
        }
    }

    private void OnWindowPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            _spaceHeld = false;
        }
    }
}
