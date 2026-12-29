using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using ScreenSnap.Services;

namespace ScreenSnap.Annotations;

public interface IEditorCommand
{
    string Description { get; }
    void Execute();
    void Undo();
}

public sealed class AddAnnotationCommand : IEditorCommand
{
    private readonly IList<AnnotationItem> _annotations;
    private readonly AnnotationItem _item;

    public string Description => "Добавить фигуру";

    public AddAnnotationCommand(IList<AnnotationItem> annotations, AnnotationItem item)
    {
        _annotations = annotations;
        _item = item;
    }

    public void Execute()
    {
        if (!_annotations.Contains(_item))
            _annotations.Add(_item);
    }

    public void Undo()
    {
        _annotations.Remove(_item);
    }
}

public sealed class AddStepAnnotationCommand : IEditorCommand
{
    private readonly IList<AnnotationItem> _annotations;
    private readonly StepNumberAnnotation _item;
    private readonly int _previousNextStep;
    private readonly int _newNextStep;
    private readonly Action<int> _setNextStep;

    public string Description => "Добавить шаг";

    public AddStepAnnotationCommand(
        IList<AnnotationItem> annotations,
        StepNumberAnnotation item,
        int previousNextStep,
        int newNextStep,
        Action<int> setNextStep)
    {
        _annotations = annotations;
        _item = item;
        _previousNextStep = previousNextStep;
        _newNextStep = newNextStep;
        _setNextStep = setNextStep;
    }

    public void Execute()
    {
        if (!_annotations.Contains(_item))
            _annotations.Add(_item);
        _setNextStep(_newNextStep);
    }

    public void Undo()
    {
        _annotations.Remove(_item);
        _setNextStep(_previousNextStep);
    }
}

public sealed class RemoveAnnotationCommand : IEditorCommand
{
    private readonly IList<AnnotationItem> _annotations;
    private readonly AnnotationItem _item;
    private int _removedIndex = -1;

    public string Description => "Удалить фигуру";

    public RemoveAnnotationCommand(IList<AnnotationItem> annotations, AnnotationItem item)
    {
        _annotations = annotations;
        _item = item;
    }

    public void Execute()
    {
        _removedIndex = _annotations.IndexOf(_item);
        if (_removedIndex >= 0)
            _annotations.RemoveAt(_removedIndex);
    }

    public void Undo()
    {
        if (_removedIndex < 0 || _annotations.Contains(_item)) return;
        if (_removedIndex <= _annotations.Count)
            _annotations.Insert(_removedIndex, _item);
        else
            _annotations.Add(_item);
    }
}

public sealed class ReorderAnnotationCommand : IEditorCommand
{
    private readonly IList<AnnotationItem> _annotations;
    private readonly AnnotationItem _item;
    private readonly int _newIndex;
    private int _oldIndex = -1;

    public string Description { get; }

    public ReorderAnnotationCommand(IList<AnnotationItem> annotations, AnnotationItem item, int newIndex, string description = "Изменить порядок")
    {
        _annotations = annotations;
        _item = item;
        _newIndex = newIndex;
        Description = description;
    }

    public void Execute()
    {
        _oldIndex = _annotations.IndexOf(_item);
        if (_oldIndex < 0) return;

        int target = Math.Clamp(_newIndex, 0, Math.Max(0, _annotations.Count - 1));
        if (_oldIndex == target) return;

        _annotations.RemoveAt(_oldIndex);
        _annotations.Insert(target, _item);
    }

    public void Undo()
    {
        if (_oldIndex < 0) return;
        int cur = _annotations.IndexOf(_item);
        if (cur < 0 || cur == _oldIndex) return;

        _annotations.RemoveAt(cur);
        int restore = Math.Clamp(_oldIndex, 0, _annotations.Count);
        _annotations.Insert(restore, _item);
    }
}

public sealed class ModifyAnnotationCommand : IEditorCommand
{
    private readonly AnnotationItem _target;
    private readonly AnnotationItem _before;
    private AnnotationItem _after;

    public string Description { get; }

    public ModifyAnnotationCommand(AnnotationItem target, AnnotationItem beforeSnapshot, AnnotationItem afterSnapshot, string description = "Изменить фигуру")
    {
        _target = target;
        _before = beforeSnapshot;
        _after = afterSnapshot;
        Description = description;
    }

    public void UpdateAfter(AnnotationItem newAfterSnapshot) => _after = newAfterSnapshot;

    public void Execute() => _target.CopyStateFrom(_after);

    public void Undo() => _target.CopyStateFrom(_before);
}

public sealed class CropCommand : IEditorCommand
{
    private readonly Func<BitmapSource> _getImage;
    private readonly Action<BitmapSource> _setImage;
    private readonly IList<AnnotationItem> _annotations;
    private readonly Int32Rect _cropRect;

    private BitmapSource? _oldImage;
    private BitmapSource? _croppedImage;
    private List<(AnnotationItem Item, AnnotationItem Snapshot)>? _oldEntries;
    private List<(AnnotationItem Item, AnnotationItem Snapshot)>? _newEntries;

    public string Description => "Обрезка";

    public CropCommand(
        Func<BitmapSource> getImage,
        Action<BitmapSource> setImage,
        IList<AnnotationItem> annotations,
        Int32Rect cropRect)
    {
        _getImage = getImage;
        _setImage = setImage;
        _annotations = annotations;
        _cropRect = cropRect;
    }

    public void Execute()
    {
        if (_oldImage is null)
        {
            _oldImage = _getImage();
            _oldEntries = _annotations.Select(a => (a, a.Clone())).ToList();

            _croppedImage = ScreenCaptureService.CropBitmap(_oldImage, _cropRect);

            var cropArea = new Rect(0, 0, _croppedImage.PixelWidth, _croppedImage.PixelHeight);
            var shift = new Vector(-_cropRect.X, -_cropRect.Y);

            _newEntries = new List<(AnnotationItem, AnnotationItem)>();
            foreach (var (item, beforeSnapshot) in _oldEntries)
            {
                var movedSnapshot = beforeSnapshot.Clone();
                movedSnapshot.Move(shift);
                movedSnapshot.InvalidateCache();
                if (movedSnapshot.GetBounds().IntersectsWith(cropArea))
                {
                    _newEntries.Add((item, movedSnapshot));
                }
            }
        }

        _setImage(_croppedImage!);
        _annotations.Clear();
        foreach (var (item, afterSnapshot) in _newEntries!)
        {
            item.CopyStateFrom(afterSnapshot);
            item.InvalidateCache();
            _annotations.Add(item);
        }
    }

    public void Undo()
    {
        if (_oldImage is null || _oldEntries is null) return;

        _setImage(_oldImage);
        _annotations.Clear();
        foreach (var (item, beforeSnapshot) in _oldEntries)
        {
            item.CopyStateFrom(beforeSnapshot);
            item.InvalidateCache();
            _annotations.Add(item);
        }
    }
}

public sealed class HistoryManager
{
    private readonly Stack<IEditorCommand> _undoStack = new();
    private readonly Stack<IEditorCommand> _redoStack = new();

    public event EventHandler? StateChanged;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;
    public IEditorCommand? PeekUndo() => _undoStack.Count > 0 ? _undoStack.Peek() : null;

    public void Execute(IEditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        command.Execute();
        _undoStack.Push(command);
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Records a command whose Execute() effect was already applied interactively.
    /// </summary>
    public void PushAlreadyExecuted(IEditorCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _undoStack.Push(command);
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        var cmd = _undoStack.Pop();
        cmd.Undo();
        _redoStack.Push(cmd);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        var cmd = _redoStack.Pop();
        cmd.Execute();
        _undoStack.Push(cmd);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
