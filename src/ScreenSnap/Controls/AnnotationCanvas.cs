using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Annotations;
using ScreenSnap.Models;
using ScreenSnap.Services;

namespace ScreenSnap.Controls;

/// <summary>
/// Interactive vector annotation canvas operating strictly in 1:1 image pixel coordinates.
/// </summary>
public sealed class AnnotationCanvas : Canvas
{
    private const double MinShapeSize = 3.0;
    private const double HandleDisplayRadius = 5.0;
    private const double HandleHitRadius = 9.0;

    private readonly List<AnnotationItem> _annotations = new();
    private readonly HistoryManager _history = new();

    private BitmapSource? _baseImage;
    private EditorTool _activeTool = EditorTool.Arrow;
    private AnnotationItem? _selectedAnnotation;

    // Active drag/draw state
    private AnnotationItem? _activeDrawing;
    private AnnotationItem? _beforeEditSnapshot;
    private Point _dragStartPoint;
    private Point _lastPointerPoint;
    private ResizeHandle _activeHandle = ResizeHandle.None;
    private bool _isDraggingSelection;
    private bool _isDraggingCrop;
    private bool _isDrawingNewCrop;
    private bool _isMeasuringRuler;
    private bool _hasRuler;
    private bool _highlighterBaseStraightLine;
    private Point _rulerStart;
    private Point _rulerEnd;
    private Rect _cropRect = Rect.Empty;
    private Rect _cropDragStartRect = Rect.Empty;

    // Inline text editor
    private TextBox? _inlineTextBox;
    private TextAnnotation? _editingTextAnnotation;
    private TextAnnotation? _editingTextBackup;
    private int _editingTextIndex = -1;
    private bool _committingText;

    // Reusable pens/brushes for chrome
    private static readonly Brush SelectionStrokeBrush;
    private static readonly Brush HandleFillBrush = Brushes.White;
    private static readonly Brush CropDimBrush;
    private static readonly Pen SelectionBoxPen;
    private static readonly Pen HandlePen;
    private static readonly Pen CropBorderPen;
    private static readonly Pen CropGridPen;

    static AnnotationCanvas()
    {
        SelectionStrokeBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248));
        SelectionStrokeBrush.Freeze();

        CropDimBrush = new SolidColorBrush(Color.FromArgb(145, 8, 12, 20));
        CropDimBrush.Freeze();

        SelectionBoxPen = new Pen(SelectionStrokeBrush, 1.5)
        {
            DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
        };
        SelectionBoxPen.Freeze();

        HandlePen = new Pen(SelectionStrokeBrush, 1.75);
        HandlePen.Freeze();

        CropBorderPen = new Pen(SelectionStrokeBrush, 2.0);
        CropBorderPen.Freeze();

        var gridBrush = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255));
        gridBrush.Freeze();
        CropGridPen = new Pen(gridBrush, 1.0);
        CropGridPen.Freeze();
    }

    public AnnotationCanvas()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
        Focusable = true;
        _history.StateChanged += (_, _) =>
        {
            if (_selectedAnnotation is not null && !_annotations.Contains(_selectedAnnotation))
            {
                _selectedAnnotation = null;
                SelectionChanged?.Invoke(this, null);
            }
            InvalidateVisual();
            HistoryChanged?.Invoke(this, EventArgs.Empty);
            AnnotationsChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public event EventHandler<AnnotationItem?>? SelectionChanged;
    public event EventHandler<EditorTool>? ToolChanged;
    public event EventHandler<BitmapSource>? ImageChanged;
    public event EventHandler<int>? StepNumberChanged;
    public event EventHandler<bool>? CropStateChanged;
    public event EventHandler? HistoryChanged;
    public event EventHandler? AnnotationsChanged;
    public event EventHandler<(Color Color, Point Pos)>? ColorHovered;
    public event EventHandler<(Color Color, bool CopyRgb)>? ColorPicked;

    public HistoryManager History => _history;
    public IReadOnlyList<AnnotationItem> Annotations => _annotations;
    public bool IsEditingText => _inlineTextBox is not null;
    public bool IsCropping => _activeTool == EditorTool.Crop;
    public bool HasRuler => _hasRuler;
    public Rect CropRect => _cropRect;

    public Color ActiveColor { get; set; } = Color.FromRgb(239, 68, 68);
    public double StrokeThickness { get; set; } = 3.0;
    public bool ShapeFilled { get; set; }
    public double TextFontSize { get; set; } = 22.0;
    public bool TextHasBackground { get; set; } = true;
    public BlurMode ActiveBlurMode { get; set; } = BlurMode.Pixelate;
    public int BlurStrength { get; set; } = 12;
    public double HighlighterOpacity { get; set; } = 0.40;
    public bool HighlighterStraightLine { get; set; } = false;

    private int _nextStepNumber = 1;
    public int NextStepNumber
    {
        get => _nextStepNumber;
        set
        {
            _nextStepNumber = Math.Max(1, value);
            StepNumberChanged?.Invoke(this, _nextStepNumber);
        }
    }

    public BitmapSource? BaseImage
    {
        get => _baseImage;
        set
        {
            _baseImage = value;
            if (_baseImage is not null)
            {
                Width = _baseImage.PixelWidth;
                Height = _baseImage.PixelHeight;
            }
            foreach (var item in _annotations)
            {
                item.InvalidateCache();
            }
            InvalidateVisual();
            if (_baseImage is not null)
                ImageChanged?.Invoke(this, _baseImage);
        }
    }

    public AnnotationItem? SelectedAnnotation
    {
        get => _selectedAnnotation;
        private set
        {
            if (ReferenceEquals(_selectedAnnotation, value)) return;
            _selectedAnnotation = value;
            SelectionChanged?.Invoke(this, value);
            InvalidateVisual();
        }
    }

    public EditorTool ActiveTool
    {
        get => _activeTool;
        set
        {
            if (_activeTool == value) return;
            CommitInlineText();

            bool wasCropping = _activeTool == EditorTool.Crop;
            _activeTool = value;

            if (value == EditorTool.Crop && _baseImage is not null)
            {
                SelectedAnnotation = null;
                _cropRect = new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight);
                CropStateChanged?.Invoke(this, true);
            }
            else if (wasCropping)
            {
                _cropRect = Rect.Empty;
                CropStateChanged?.Invoke(this, false);
            }

            if (value != EditorTool.Select)
            {
                SelectedAnnotation = null;
            }

            if (value != EditorTool.Ruler)
            {
                _isMeasuringRuler = false;
                _hasRuler = false;
            }

            UpdateCursor(Mouse.GetPosition(this));
            InvalidateVisual();
            ToolChanged?.Invoke(this, value);
        }
    }

    public void LoadImage(BitmapSource image)
    {
        CancelInlineText();
        _annotations.Clear();
        _selectedAnnotation = null;
        _activeDrawing = null;
        _isMeasuringRuler = false;
        _hasRuler = false;
        _cropRect = Rect.Empty;
        _history.Clear();
        NextStepNumber = 1;
        BaseImage = image;
        SelectionChanged?.Invoke(this, null);
    }

    public void ReleaseResources()
    {
        CancelInlineText();
        foreach (var item in _annotations)
        {
            item.InvalidateCache();
        }
        _annotations.Clear();
        _selectedAnnotation = null;
        _activeDrawing = null;
        _beforeEditSnapshot = null;
        _isMeasuringRuler = false;
        _hasRuler = false;
        _cropRect = Rect.Empty;
        ResetStyleCoalescing();
        _history.Clear();
        _baseImage = null;
        Clip = null;
        InvalidateVisual();
    }

    public BitmapSource RenderFinalImage()
    {
        CommitInlineText();
        if (_baseImage is null)
            throw new InvalidOperationException("No image loaded in AnnotationCanvas.");

        return ImageExportService.RenderComposite(_baseImage, _annotations);
    }

    public void ApplyStyleToSelection(Action<AnnotationItem> mutator, string description = "Изменить стиль", bool coalesce = false)
    {
        if (_selectedAnnotation is null) return;
        var before = _selectedAnnotation.Clone();
        mutator(_selectedAnnotation);
        _selectedAnnotation.InvalidateCache();
        var after = _selectedAnnotation.Clone();

        if (coalesce && _lastCoalescedItem == _selectedAnnotation && _lastCoalescedDescription == description && _lastCoalescedCommand is not null && ReferenceEquals(_history.PeekUndo(), _lastCoalescedCommand))
        {
            _lastCoalescedCommand.UpdateAfter(after);
            InvalidateVisual();
            return;
        }

        var cmd = new ModifyAnnotationCommand(_selectedAnnotation, before, after, description);
        _history.PushAlreadyExecuted(cmd);

        if (coalesce)
        {
            _lastCoalescedItem = _selectedAnnotation;
            _lastCoalescedDescription = description;
            _lastCoalescedCommand = cmd;
        }
        else
        {
            ResetStyleCoalescing();
        }
        InvalidateVisual();
    }

    private AnnotationItem? _lastCoalescedItem;
    private string? _lastCoalescedDescription;
    private ModifyAnnotationCommand? _lastCoalescedCommand;

    public void ResetStyleCoalescing()
    {
        _lastCoalescedItem = null;
        _lastCoalescedDescription = null;
        _lastCoalescedCommand = null;
    }

    public void ClearSelection()
    {
        SelectedAnnotation = null;
    }

    public void DeleteSelected()
    {
        if (IsEditingText) return;
        if (_selectedAnnotation is null) return;

        var item = _selectedAnnotation;
        SelectedAnnotation = null;
        _history.Execute(new RemoveAnnotationCommand(_annotations, item));
    }

    public void DuplicateSelected()
    {
        if (IsEditingText || _selectedAnnotation is null) return;
        var clone = _selectedAnnotation.Clone();
        clone.Move(new Vector(16, 16));
        _history.Execute(new AddAnnotationCommand(_annotations, clone));
        ActiveTool = EditorTool.Select;
        SelectedAnnotation = clone;
    }

    public void BringSelectedToFront()
    {
        if (IsEditingText || _selectedAnnotation is null) return;
        int idx = _annotations.IndexOf(_selectedAnnotation);
        if (idx >= 0 && idx < _annotations.Count - 1)
        {
            _history.Execute(new ReorderAnnotationCommand(_annotations, _selectedAnnotation, _annotations.Count - 1, "На передний план"));
        }
    }

    public void SendSelectedToBack()
    {
        if (IsEditingText || _selectedAnnotation is null) return;
        int idx = _annotations.IndexOf(_selectedAnnotation);
        if (idx > 0)
        {
            _history.Execute(new ReorderAnnotationCommand(_annotations, _selectedAnnotation, 0, "На задний план"));
        }
    }

    public void ClearRuler()
    {
        _isMeasuringRuler = false;
        _hasRuler = false;
        InvalidateVisual();
    }

    public bool Undo()
    {
        if (IsEditingText)
        {
            CancelInlineText();
            return true;
        }
        return _history.Undo();
    }

    public bool Redo()
    {
        if (IsEditingText) return false;
        return _history.Redo();
    }

    public void ResetStepCounter() => NextStepNumber = 1;

    public bool ApplyCrop()
    {
        if (_baseImage is null || _cropRect.IsEmpty || _cropRect.Width < 4 || _cropRect.Height < 4)
            return false;

        int x = Math.Clamp((int)Math.Round(_cropRect.X), 0, Math.Max(0, _baseImage.PixelWidth - 1));
        int y = Math.Clamp((int)Math.Round(_cropRect.Y), 0, Math.Max(0, _baseImage.PixelHeight - 1));
        int r = Math.Clamp((int)Math.Round(_cropRect.Right), x + 1, _baseImage.PixelWidth);
        int b = Math.Clamp((int)Math.Round(_cropRect.Bottom), y + 1, _baseImage.PixelHeight);
        var cropPixelRect = new Int32Rect(x, y, r - x, b - y);

        if (cropPixelRect.Width == _baseImage.PixelWidth && cropPixelRect.Height == _baseImage.PixelHeight)
        {
            CancelCrop();
            return false;
        }

        var cmd = new CropCommand(
            () => _baseImage!,
            img => BaseImage = img,
            _annotations,
            cropPixelRect);

        _history.Execute(cmd);
        ActiveTool = EditorTool.Select;
        return true;
    }

    public void CancelCrop()
    {
        if (_activeTool == EditorTool.Crop)
        {
            ActiveTool = EditorTool.Select;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (_baseImage is null) return;

        // 1. Background screenshot 1:1
        dc.DrawImage(_baseImage, new Rect(0, 0, _baseImage.PixelWidth, _baseImage.PixelHeight));

        // 2. Committed annotations
        foreach (var item in _annotations)
        {
            item.Render(dc, _baseImage);
        }

        // 3. In-progress preview annotation
        _activeDrawing?.Render(dc, _baseImage);

        // 4. Selection highlight & resize handles
        if (_selectedAnnotation is not null && !IsEditingText && _activeTool != EditorTool.Crop)
        {
            Rect bounds = _selectedAnnotation.GetBounds();
            if (!bounds.IsEmpty)
            {
                if (_selectedAnnotation is not LineAnnotation)
                {
                    Rect frame = bounds;
                    frame.Inflate(4, 4);
                    dc.DrawRectangle(null, SelectionBoxPen, frame);
                }

                foreach (var (_, pos) in _selectedAnnotation.GetHandles())
                {
                    dc.DrawEllipse(HandleFillBrush, HandlePen, pos, HandleDisplayRadius, HandleDisplayRadius);
                }
            }
        }

        // 5. Crop overlay
        if (_activeTool == EditorTool.Crop && !_cropRect.IsEmpty)
        {
            RenderCropOverlay(dc, _cropRect, _baseImage.PixelWidth, _baseImage.PixelHeight);
        }

        // 6. Ruler measurement overlay
        if (_activeTool == EditorTool.Ruler && _hasRuler)
        {
            RenderRulerOverlay(dc, _rulerStart, _rulerEnd);
        }
    }

    private void RenderRulerOverlay(DrawingContext dc, Point start, Point end)
    {
        dc.DrawLine(SelectionBoxPen, start, end);
        dc.DrawEllipse(HandleFillBrush, HandlePen, start, 4.0, 4.0);
        dc.DrawEllipse(HandleFillBrush, HandlePen, end, 4.0, 4.0);

        double dx = Math.Abs(end.X - start.X);
        double dy = Math.Abs(end.Y - start.Y);
        double len = Math.Sqrt(dx * dx + dy * dy);
        string text = $"ΔX {dx:0} × ΔY {dy:0} · {len:0.#} px";

        var ft = new FormattedText(
            text,
            System.Globalization.CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            12.0,
            Brushes.White,
            1.0);

        Point mid = new((start.X + end.X) / 2.0, (start.Y + end.Y) / 2.0);
        double padX = 7;
        double padY = 3;
        double bw = ft.Width + padX * 2;
        double bh = ft.Height + padY * 2;
        double maxW = _baseImage?.PixelWidth ?? 1000;
        double maxH = _baseImage?.PixelHeight ?? 1000;
        double bx = Math.Clamp(mid.X - bw / 2.0, 4, Math.Max(4, maxW - bw - 4));
        double by = Math.Clamp(mid.Y - bh - 10, 4, Math.Max(4, maxH - bh - 4));

        var bg = new SolidColorBrush(Color.FromArgb(228, 24, 24, 37));
        bg.Freeze();
        dc.DrawRoundedRectangle(bg, HandlePen, new Rect(bx, by, bw, bh), 5, 5);
        dc.DrawText(ft, new Point(bx + padX, by + padY));
    }

    private void RenderCropOverlay(DrawingContext dc, Rect crop, double imgW, double imgH)
    {
        var full = new RectangleGeometry(new Rect(0, 0, imgW, imgH));
        var hole = new RectangleGeometry(crop);
        var dim = new CombinedGeometry(GeometryCombineMode.Exclude, full, hole);
        dc.DrawGeometry(CropDimBrush, null, dim);

        // Rule-of-thirds guides
        if (crop.Width > 30 && crop.Height > 30)
        {
            double x1 = crop.Left + crop.Width / 3.0;
            double x2 = crop.Left + crop.Width * 2.0 / 3.0;
            double y1 = crop.Top + crop.Height / 3.0;
            double y2 = crop.Top + crop.Height * 2.0 / 3.0;
            dc.DrawLine(CropGridPen, new Point(x1, crop.Top), new Point(x1, crop.Bottom));
            dc.DrawLine(CropGridPen, new Point(x2, crop.Top), new Point(x2, crop.Bottom));
            dc.DrawLine(CropGridPen, new Point(crop.Left, y1), new Point(crop.Right, y1));
            dc.DrawLine(CropGridPen, new Point(crop.Left, y2), new Point(crop.Right, y2));
        }

        dc.DrawRectangle(null, CropBorderPen, crop);

        // 8 crop handles
        double cx = crop.Left + crop.Width / 2.0;
        double cy = crop.Top + crop.Height / 2.0;
        Point[] handles =
        {
            crop.TopLeft, new(cx, crop.Top), crop.TopRight,
            new(crop.Right, cy), crop.BottomRight,
            new(cx, crop.Bottom), crop.BottomLeft, new(crop.Left, cy)
        };
        foreach (var pt in handles)
        {
            dc.DrawEllipse(HandleFillBrush, HandlePen, pt, HandleDisplayRadius + 1, HandleDisplayRadius + 1);
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_baseImage is null) return;

        Point pos = ClampToImage(e.GetPosition(this));

        // If user clicks outside active inline TextBox, commit it first
        if (IsEditingText)
        {
            CommitInlineText();
            e.Handled = true;
            return;
        }

        Focus();
        _dragStartPoint = pos;
        _lastPointerPoint = pos;

        if (_activeTool == EditorTool.Crop)
        {
            HandleCropMouseDown(pos, e.ClickCount);
            e.Handled = true;
            return;
        }

        if (_activeTool == EditorTool.Select)
        {
            HandleSelectMouseDown(pos, e.ClickCount);
            e.Handled = true;
            return;
        }

        if (_activeTool == EditorTool.ColorPicker)
        {
            Color picked = ScreenCaptureService.GetPixelColor(_baseImage, (int)Math.Floor(pos.X), (int)Math.Floor(pos.Y));
            bool copyRgb = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            ColorPicked?.Invoke(this, (picked, copyRgb));
            e.Handled = true;
            return;
        }

        if (_activeTool == EditorTool.Ruler)
        {
            _rulerStart = pos;
            _rulerEnd = pos;
            _hasRuler = true;
            _isMeasuringRuler = true;
            CaptureMouse();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_activeTool == EditorTool.Text)
        {
            StartInlineText(pos, existing: null);
            e.Handled = true;
            return;
        }

        if (_activeTool == EditorTool.Step)
        {
            int prevStep = NextStepNumber;
            double radius = Math.Clamp(12.0 + StrokeThickness * 1.4, 14.0, 28.0);
            var step = new StepNumberAnnotation
            {
                Center = pos,
                Number = prevStep,
                Radius = radius,
                Color = ActiveColor,
                StrokeThickness = StrokeThickness
            };
            _history.Execute(new AddStepAnnotationCommand(_annotations, step, prevStep, prevStep + 1, n => NextStepNumber = n));
            e.Handled = true;
            return;
        }

        // Start drawing a new shape / freehand / blur
        _highlighterBaseStraightLine = HighlighterStraightLine;
        _activeDrawing = CreateAnnotationForTool(_activeTool, pos);
        if (_activeDrawing is not null)
        {
            CaptureMouse();
            InvalidateVisual();
        }
        e.Handled = true;
    }

    private void HandleSelectMouseDown(Point pos, int clickCount)
    {
        if (_selectedAnnotation is not null)
        {
            ResizeHandle handle = _selectedAnnotation.HitTestHandle(pos, HandleHitRadius);
            if (handle != ResizeHandle.None)
            {
                _activeHandle = handle;
                _beforeEditSnapshot = _selectedAnnotation.Clone();
                _isDraggingSelection = true;
                CaptureMouse();
                return;
            }
        }

        AnnotationItem? hit = HitTestTopMost(pos);
        SelectedAnnotation = hit;

        if (hit is not null)
        {
            if (clickCount == 2 && hit is TextAnnotation textAnn)
            {
                StartInlineText(textAnn.Position, textAnn);
                return;
            }

            _activeHandle = ResizeHandle.Move;
            _beforeEditSnapshot = hit.Clone();
            _isDraggingSelection = true;
            CaptureMouse();
        }
    }

    private void HandleCropMouseDown(Point pos, int clickCount)
    {
        if (clickCount == 2 && _cropRect.Contains(pos))
        {
            ApplyCrop();
            return;
        }

        _activeHandle = HitTestCropHandle(pos, _cropRect);
        if (_activeHandle == ResizeHandle.None)
        {
            if (_cropRect.Contains(pos))
            {
                _activeHandle = ResizeHandle.Move;
            }
            else
            {
                _isDrawingNewCrop = true;
                _cropRect = new Rect(pos, new Size(0, 0));
            }
        }

        _cropDragStartRect = _cropRect;
        _isDraggingCrop = true;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_baseImage is null) return;

        Point pos = ClampToImage(e.GetPosition(this));
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (_isDraggingCrop)
        {
            if (_isDrawingNewCrop)
            {
                _cropRect = CoordinateMapper.ClampRect(
                    CoordinateMapper.NormalizeRect(_dragStartPoint, pos),
                    _baseImage.PixelWidth,
                    _baseImage.PixelHeight);
            }
            else if (_activeHandle == ResizeHandle.Move)
            {
                Vector delta = pos - _dragStartPoint;
                double x = Math.Clamp(_cropDragStartRect.X + delta.X, 0, _baseImage.PixelWidth - _cropDragStartRect.Width);
                double y = Math.Clamp(_cropDragStartRect.Y + delta.Y, 0, _baseImage.PixelHeight - _cropDragStartRect.Height);
                _cropRect = new Rect(x, y, _cropDragStartRect.Width, _cropDragStartRect.Height);
            }
            else
            {
                _cropRect = CoordinateMapper.ClampRect(
                    AnnotationItem.ApplyRectResize(_cropDragStartRect, _activeHandle, pos, shift),
                    _baseImage.PixelWidth,
                    _baseImage.PixelHeight);
            }
            InvalidateVisual();
            return;
        }

        if (_isDraggingSelection && _selectedAnnotation is not null)
        {
            if (_activeHandle == ResizeHandle.Move)
            {
                Vector delta = pos - _lastPointerPoint;
                _selectedAnnotation.Move(delta);
            }
            else
            {
                _selectedAnnotation.Resize(_activeHandle, pos, shift);
            }
            _lastPointerPoint = pos;
            InvalidateVisual();
            return;
        }

        if (_isMeasuringRuler)
        {
            _rulerEnd = shift ? AnnotationItem.SnapTo45Degrees(_rulerStart, pos) : pos;
            InvalidateVisual();
            return;
        }

        if (_activeDrawing is not null)
        {
            UpdateActiveDrawing(_activeDrawing, _dragStartPoint, pos, shift);
            InvalidateVisual();
            return;
        }

        if (_activeTool == EditorTool.ColorPicker)
        {
            Color hoverColor = ScreenCaptureService.GetPixelColor(_baseImage, (int)Math.Floor(pos.X), (int)Math.Floor(pos.Y));
            ColorHovered?.Invoke(this, (hoverColor, pos));
        }

        UpdateCursor(pos);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        if (_isDraggingCrop)
        {
            _isDraggingCrop = false;
            _isDrawingNewCrop = false;
            _activeHandle = ResizeHandle.None;
            ReleaseMouseCapture();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isDraggingSelection && _selectedAnnotation is not null)
        {
            _isDraggingSelection = false;
            _activeHandle = ResizeHandle.None;
            ReleaseMouseCapture();

            if (_beforeEditSnapshot is not null && !AreBoundsAndKeyEqual(_beforeEditSnapshot, _selectedAnnotation))
            {
                var after = _selectedAnnotation.Clone();
                _history.PushAlreadyExecuted(new ModifyAnnotationCommand(_selectedAnnotation, _beforeEditSnapshot, after, "Переместить/изменить фигуру"));
            }
            _beforeEditSnapshot = null;
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_isMeasuringRuler)
        {
            _isMeasuringRuler = false;
            ReleaseMouseCapture();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (_activeDrawing is not null)
        {
            var finished = _activeDrawing;
            _activeDrawing = null;
            ReleaseMouseCapture();

            if (IsValidAnnotation(finished))
            {
                _history.Execute(new AddAnnotationCommand(_annotations, finished));
            }
            InvalidateVisual();
            e.Handled = true;
        }
    }

    private AnnotationItem? CreateAnnotationForTool(EditorTool tool, Point start) => tool switch
    {
        EditorTool.Arrow => new ArrowAnnotation
        {
            Start = start,
            End = start,
            Color = ActiveColor,
            StrokeThickness = StrokeThickness
        },
        EditorTool.Line => new LineAnnotation
        {
            Start = start,
            End = start,
            Color = ActiveColor,
            StrokeThickness = StrokeThickness
        },
        EditorTool.Rectangle => new RectangleAnnotation
        {
            Bounds = new Rect(start, start),
            IsFilled = ShapeFilled,
            Color = ActiveColor,
            StrokeThickness = StrokeThickness
        },
        EditorTool.Ellipse => new EllipseAnnotation
        {
            Bounds = new Rect(start, start),
            IsFilled = ShapeFilled,
            Color = ActiveColor,
            StrokeThickness = StrokeThickness
        },
        EditorTool.Pen => new FreehandAnnotation
        {
            Points = new List<Point> { start },
            IsHighlighter = false,
            Color = ActiveColor,
            StrokeThickness = StrokeThickness
        },
        EditorTool.Highlighter => new FreehandAnnotation
        {
            Points = new List<Point> { start },
            IsHighlighter = true,
            HighlighterOpacity = HighlighterOpacity,
            IsStraightLine = HighlighterStraightLine,
            Color = ActiveColor,
            StrokeThickness = StrokeThickness
        },
        EditorTool.Blur => new BlurAnnotation
        {
            Bounds = new Rect(start, start),
            Color = ActiveColor,
            Mode = ActiveBlurMode,
            Strength = BlurStrength
        },
        _ => null
    };

    private void UpdateActiveDrawing(AnnotationItem item, Point start, Point current, bool shift)
    {
        switch (item)
        {
            case LineAnnotation line:
                line.End = shift ? AnnotationItem.SnapTo45Degrees(start, current) : current;
                break;

            case RectangleAnnotation rect:
                rect.Bounds = MakeDragRect(start, current, shift);
                break;

            case EllipseAnnotation ellipse:
                ellipse.Bounds = MakeDragRect(start, current, shift);
                break;

            case BlurAnnotation blur:
                blur.Bounds = MakeDragRect(start, current, shift);
                break;

            case FreehandAnnotation freehand:
                if (freehand.IsHighlighter)
                {
                    bool straight = _highlighterBaseStraightLine || shift;
                    freehand.IsStraightLine = straight;
                    if (straight)
                    {
                        Point end = shift ? AnnotationItem.SnapTo45Degrees(start, current) : current;
                        freehand.Points.Clear();
                        freehand.Points.Add(start);
                        freehand.Points.Add(end);
                    }
                    else
                    {
                        freehand.AddPoint(current);
                    }
                }
                else
                {
                    freehand.AddPoint(current);
                }
                break;
        }
    }

    private static Rect MakeDragRect(Point start, Point current, bool square)
    {
        if (!square) return CoordinateMapper.NormalizeRect(start, current);

        double dx = current.X - start.X;
        double dy = current.Y - start.Y;
        double side = Math.Max(Math.Abs(dx), Math.Abs(dy));
        Point adjusted = new(
            start.X + Math.Sign(dx == 0 ? 1 : dx) * side,
            start.Y + Math.Sign(dy == 0 ? 1 : dy) * side);
        return CoordinateMapper.NormalizeRect(start, adjusted);
    }

    private static bool IsValidAnnotation(AnnotationItem item) => item switch
    {
        LineAnnotation line => (line.End - line.Start).Length >= MinShapeSize,
        RectangleAnnotation rect => rect.Bounds.Width >= MinShapeSize && rect.Bounds.Height >= MinShapeSize,
        EllipseAnnotation ellipse => ellipse.Bounds.Width >= MinShapeSize && ellipse.Bounds.Height >= MinShapeSize,
        BlurAnnotation blur => blur.Bounds.Width >= 4.0 && blur.Bounds.Height >= 4.0,
        FreehandAnnotation freehand => freehand.Points.Count >= 1,
        _ => true
    };

    private static bool AreBoundsAndKeyEqual(AnnotationItem a, AnnotationItem b)
    {
        if (a is LineAnnotation la && b is LineAnnotation lb)
            return la.Start == lb.Start && la.End == lb.End;

        return a.GetBounds() == b.GetBounds();
    }

    private AnnotationItem? HitTestTopMost(Point pos)
    {
        for (int i = _annotations.Count - 1; i >= 0; i--)
        {
            if (_annotations[i].HitTest(pos))
                return _annotations[i];
        }
        return null;
    }

    private static ResizeHandle HitTestCropHandle(Point pos, Rect crop)
    {
        if (crop.IsEmpty) return ResizeHandle.None;
        double cx = crop.Left + crop.Width / 2.0;
        double cy = crop.Top + crop.Height / 2.0;

        var handles = new (ResizeHandle Handle, Point Pos)[]
        {
            (ResizeHandle.TopLeft, crop.TopLeft),
            (ResizeHandle.Top, new Point(cx, crop.Top)),
            (ResizeHandle.TopRight, crop.TopRight),
            (ResizeHandle.Right, new Point(crop.Right, cy)),
            (ResizeHandle.BottomRight, crop.BottomRight),
            (ResizeHandle.Bottom, new Point(cx, crop.Bottom)),
            (ResizeHandle.BottomLeft, crop.BottomLeft),
            (ResizeHandle.Left, new Point(crop.Left, cy))
        };

        double r2 = (HandleHitRadius + 3) * (HandleHitRadius + 3);
        foreach (var (h, p) in handles)
        {
            double dx = pos.X - p.X;
            double dy = pos.Y - p.Y;
            if (dx * dx + dy * dy <= r2)
                return h;
        }
        return ResizeHandle.None;
    }

    private void UpdateCursor(Point pos)
    {
        if (_activeTool == EditorTool.Crop)
        {
            ResizeHandle ch = HitTestCropHandle(pos, _cropRect);
            Cursor = ch != ResizeHandle.None
                ? CursorForHandle(ch)
                : _cropRect.Contains(pos) ? Cursors.SizeAll : Cursors.Cross;
            return;
        }

        if (_activeTool == EditorTool.Select)
        {
            if (_selectedAnnotation is not null)
            {
                ResizeHandle h = _selectedAnnotation.HitTestHandle(pos, HandleHitRadius);
                if (h != ResizeHandle.None)
                {
                    Cursor = CursorForHandle(h);
                    return;
                }
            }
            Cursor = HitTestTopMost(pos) is not null ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }

        Cursor = _activeTool switch
        {
            EditorTool.Text => Cursors.IBeam,
            EditorTool.Step => Cursors.Hand,
            _ => Cursors.Cross
        };
    }

    private static Cursor CursorForHandle(ResizeHandle handle) => handle switch
    {
        ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
        ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
        ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
        ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
        ResizeHandle.StartPoint or ResizeHandle.EndPoint => Cursors.Cross,
        _ => Cursors.SizeAll
    };

    private Point ClampToImage(Point pt)
    {
        if (_baseImage is null) return pt;
        return new Point(
            Math.Clamp(pt.X, 0, _baseImage.PixelWidth),
            Math.Clamp(pt.Y, 0, _baseImage.PixelHeight));
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_isDraggingCrop)
        {
            _isDraggingCrop = false;
            _isDrawingNewCrop = false;
            _activeHandle = ResizeHandle.None;
            InvalidateVisual();
        }
        if (_isDraggingSelection)
        {
            if (_selectedAnnotation is not null && _beforeEditSnapshot is not null && !AreBoundsAndKeyEqual(_beforeEditSnapshot, _selectedAnnotation))
            {
                _history.PushAlreadyExecuted(new ModifyAnnotationCommand(_selectedAnnotation, _beforeEditSnapshot, _selectedAnnotation.Clone(), "Переместить/изменить фигуру"));
            }
            _isDraggingSelection = false;
            _activeHandle = ResizeHandle.None;
            _beforeEditSnapshot = null;
            InvalidateVisual();
        }
        if (_activeDrawing is not null)
        {
            _activeDrawing = null;
            InvalidateVisual();
        }
        if (_isMeasuringRuler)
        {
            _isMeasuringRuler = false;
            InvalidateVisual();
        }
    }

    private void StartInlineText(Point position, TextAnnotation? existing)
    {
        CommitInlineText();

        if (existing is not null)
        {
            _editingTextAnnotation = existing;
            _editingTextBackup = (TextAnnotation)existing.Clone();
        }
        else
        {
            _editingTextAnnotation = null;
            _editingTextBackup = null;
        }

        Color color = existing?.Color ?? ActiveColor;
        double fontSize = existing?.FontSize ?? TextFontSize;
        bool hasBg = existing?.HasBackground ?? TextHasBackground;

        double luminance = 0.299 * color.R + 0.587 * color.G + 0.114 * color.B;
        Color fgColor = hasBg
            ? (luminance > 175 ? Color.FromRgb(18, 20, 26) : Colors.White)
            : color;

        var tb = new TextBox
        {
            Text = existing?.Text ?? string.Empty,
            FontFamily = new FontFamily("Segoe UI"),
            FontWeight = FontWeights.SemiBold,
            FontSize = Math.Clamp(fontSize, 10.0, 120.0),
            Foreground = new SolidColorBrush(fgColor),
            Background = hasBg
                ? new SolidColorBrush(color)
                : new SolidColorBrush(Color.FromArgb(110, 15, 23, 42)),
            CaretBrush = new SolidColorBrush(fgColor),
            BorderBrush = SelectionStrokeBrush,
            BorderThickness = new Thickness(1.5),
            Padding = hasBg ? new Thickness(9, 4, 9, 4) : new Thickness(4, 2, 4, 2),
            AcceptsReturn = true,
            MinWidth = 60,
            Tag = position
        };

        tb.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelInlineText();
            }
            else if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                e.Handled = true;
                CommitInlineText();
            }
        };

        tb.LostKeyboardFocus += (_, _) => CommitInlineText();

        // Hide existing annotation while editing inline (remembering original Z-order index)
        if (existing is not null)
        {
            _editingTextIndex = _annotations.IndexOf(existing);
            _annotations.Remove(existing);
            InvalidateVisual();
        }
        else
        {
            _editingTextIndex = -1;
        }

        Point clampedPos = new(
            Math.Clamp(position.X, 0, Math.Max(0, (_baseImage?.PixelWidth ?? 200) - 80)),
            Math.Clamp(position.Y, 0, Math.Max(0, (_baseImage?.PixelHeight ?? 200) - 40)));
        tb.Tag = clampedPos;

        SetLeft(tb, clampedPos.X);
        SetTop(tb, clampedPos.Y);
        Children.Add(tb);
        _inlineTextBox = tb;

        Dispatcher.BeginInvoke(() =>
        {
            tb.Focus();
            tb.CaretIndex = tb.Text.Length;
        });
    }

    public void CommitInlineText()
    {
        if (_committingText || _inlineTextBox is null) return;
        _committingText = true;

        try
        {
            var tb = _inlineTextBox;
            var pos = (Point)tb.Tag;
            string text = tb.Text.TrimEnd('\r', '\n');

            Children.Remove(tb);
            _inlineTextBox = null;

            if (_editingTextAnnotation is not null && _editingTextBackup is not null)
            {
                var target = _editingTextAnnotation;
                var backup = _editingTextBackup;
                int restoreIndex = _editingTextIndex;
                _editingTextAnnotation = null;
                _editingTextBackup = null;
                _editingTextIndex = -1;

                if (restoreIndex >= 0 && restoreIndex <= _annotations.Count)
                    _annotations.Insert(restoreIndex, target);
                else
                    _annotations.Add(target);

                if (string.IsNullOrWhiteSpace(text))
                {
                    _history.Execute(new RemoveAnnotationCommand(_annotations, target));
                }
                else
                {
                    target.Text = text;
                    if (text != backup.Text)
                    {
                        _history.PushAlreadyExecuted(new ModifyAnnotationCommand(target, backup, target.Clone(), "Изменить текст"));
                    }
                    SelectedAnnotation = target;
                }
            }
            else if (!string.IsNullOrWhiteSpace(text))
            {
                var ann = new TextAnnotation
                {
                    Position = pos,
                    Text = text,
                    Color = ActiveColor,
                    FontSize = TextFontSize,
                    HasBackground = TextHasBackground
                };
                _history.Execute(new AddAnnotationCommand(_annotations, ann));
            }

            InvalidateVisual();
        }
        finally
        {
            _committingText = false;
        }
    }

    public void CancelInlineText()
    {
        if (_committingText || _inlineTextBox is null) return;
        _committingText = true;

        try
        {
            Children.Remove(_inlineTextBox);
            _inlineTextBox = null;

            if (_editingTextAnnotation is not null && _editingTextBackup is not null)
            {
                _editingTextAnnotation.CopyStateFrom(_editingTextBackup);
                if (_editingTextIndex >= 0 && _editingTextIndex <= _annotations.Count)
                    _annotations.Insert(_editingTextIndex, _editingTextAnnotation);
                else
                    _annotations.Add(_editingTextAnnotation);
                SelectedAnnotation = _editingTextAnnotation;
            }

            _editingTextAnnotation = null;
            _editingTextBackup = null;
            _editingTextIndex = -1;
            InvalidateVisual();
        }
        finally
        {
            _committingText = false;
        }
    }
}
