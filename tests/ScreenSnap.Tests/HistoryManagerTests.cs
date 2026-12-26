using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Annotations;
using ScreenSnap.Models;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class HistoryManagerTests
{
    private sealed class CountingCommand : IEditorCommand
    {
        public string Description { get; }
        public int ExecuteCalls { get; private set; }
        public int UndoCalls { get; private set; }

        public CountingCommand(string description = "Counting")
        {
            Description = description;
        }

        public void Execute() => ExecuteCalls++;
        public void Undo() => UndoCalls++;
    }

    private static BitmapSource CreateSolidQuadrantBitmap()
    {
        // 4x4 BGRA32 bitmap:
        // top-left 2x2: red (B=0, G=0, R=255, A=255)
        // top-right 2x2: green (B=0, G=255, R=0, A=255)
        // bottom-left 2x2: blue (B=255, G=0, R=0, A=255)
        // bottom-right 2x2: white (B=255, G=255, R=255, A=255)
        const int width = 4;
        const int height = 4;
        const int stride = width * 4;
        byte[] pixels = new byte[stride * height];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = y * stride + x * 4;
                if (y < 2 && x < 2)
                {
                    pixels[idx] = 0;
                    pixels[idx + 1] = 0;
                    pixels[idx + 2] = 255;
                }
                else if (y < 2)
                {
                    pixels[idx] = 0;
                    pixels[idx + 1] = 255;
                    pixels[idx + 2] = 0;
                }
                else if (x < 2)
                {
                    pixels[idx] = 255;
                    pixels[idx + 1] = 0;
                    pixels[idx + 2] = 0;
                }
                else
                {
                    pixels[idx] = 255;
                    pixels[idx + 1] = 255;
                    pixels[idx + 2] = 255;
                }
                pixels[idx + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96.0, 96.0, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static byte[] ReadPixels(BitmapSource bitmap)
    {
        int stride = bitmap.PixelWidth * 4;
        byte[] buffer = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(buffer, stride, 0);
        return buffer;
    }

    private static ImageSource RenderBlurAndGetPatch(BlurAnnotation blur, BitmapSource background)
    {
        var group = new DrawingGroup();
        using (DrawingContext dc = group.Open())
        {
            blur.Render(dc, background);
        }

        var imageDrawing = Assert.IsType<ImageDrawing>(Assert.Single(group.Children));
        return imageDrawing.ImageSource;
    }

    [Fact]
    public void Execute_UpdatesStackStateAndRaisesStateChanged()
    {
        var history = new HistoryManager();
        int stateChangedCount = 0;
        history.StateChanged += (_, _) => stateChangedCount++;

        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(0, history.UndoCount);
        Assert.Equal(0, history.RedoCount);

        var cmd = new CountingCommand();
        history.Execute(cmd);

        Assert.Equal(1, cmd.ExecuteCalls);
        Assert.Equal(0, cmd.UndoCalls);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(1, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
        Assert.Equal(1, stateChangedCount);
    }

    [Fact]
    public void Execute_NullCommand_ThrowsArgumentNullException()
    {
        var history = new HistoryManager();
        Assert.Throws<ArgumentNullException>(() => history.Execute(null!));
        Assert.Throws<ArgumentNullException>(() => history.PushAlreadyExecuted(null!));
    }

    [Fact]
    public void UndoRedo_EmptyStacks_ReturnsFalseWithoutThrowingOrRaisingEvent()
    {
        var history = new HistoryManager();
        int stateChangedCount = 0;
        history.StateChanged += (_, _) => stateChangedCount++;

        Assert.False(history.Undo());
        Assert.False(history.Redo());
        Assert.Equal(0, stateChangedCount);
        Assert.Equal(0, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
    }

    [Fact]
    public void ExecuteAfterUndo_ClearsRedoStack()
    {
        var history = new HistoryManager();
        var cmd1 = new CountingCommand("First");
        var cmd2 = new CountingCommand("Second");

        history.Execute(cmd1);
        Assert.True(history.Undo());
        Assert.True(history.CanRedo);
        Assert.Equal(1, history.RedoCount);

        history.Execute(cmd2);

        Assert.False(history.CanRedo);
        Assert.Equal(0, history.RedoCount);
        Assert.Equal(1, history.UndoCount);
        Assert.False(history.Redo());
        Assert.Equal(1, cmd1.ExecuteCalls);
        Assert.Equal(1, cmd1.UndoCalls);
    }

    [Fact]
    public void PushAlreadyExecuted_DoesNotInvokeExecuteAndClearsRedoStack()
    {
        var history = new HistoryManager();
        var initial = new CountingCommand("Initial");
        var interactive = new CountingCommand("Interactive");

        history.Execute(initial);
        Assert.True(history.Undo());
        Assert.True(history.CanRedo);

        int stateChangedCount = 0;
        history.StateChanged += (_, _) => stateChangedCount++;

        history.PushAlreadyExecuted(interactive);

        Assert.Equal(0, interactive.ExecuteCalls);
        Assert.Equal(1, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
        Assert.True(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(1, stateChangedCount);

        Assert.True(history.Undo());
        Assert.Equal(1, interactive.UndoCalls);
        Assert.Equal(0, interactive.ExecuteCalls);

        Assert.True(history.Redo());
        Assert.Equal(1, interactive.ExecuteCalls);
    }

    [Fact]
    public void UndoRedoSequence_AddRemoveModify_RestoresZOrderAndState()
    {
        var annotations = new List<AnnotationItem>();
        var history = new HistoryManager();

        var first = new RectangleAnnotation { Bounds = new Rect(10, 10, 40, 40) };
        var middle = new LineAnnotation { Start = new Point(0, 0), End = new Point(50, 50) };
        var last = new StepNumberAnnotation { Center = new Point(80, 80), Number = 1 };

        history.Execute(new AddAnnotationCommand(annotations, first));
        history.Execute(new AddAnnotationCommand(annotations, middle));
        history.Execute(new AddAnnotationCommand(annotations, last));
        Assert.Equal(new AnnotationItem[] { first, middle, last }, annotations);

        // Removing the middle item and undoing must restore it at index 1, not append at end.
        history.Execute(new RemoveAnnotationCommand(annotations, middle));
        Assert.Equal(new AnnotationItem[] { first, last }, annotations);

        var beforeRect = first.Clone();
        var afterRect = (RectangleAnnotation)first.Clone();
        afterRect.Bounds = new Rect(100, 120, 60, 30);
        afterRect.Color = Color.FromRgb(16, 185, 129);
        afterRect.IsFilled = true;

        history.Execute(new ModifyAnnotationCommand(first, beforeRect, afterRect));
        Assert.Equal(new Rect(100, 120, 60, 30), first.Bounds);
        Assert.True(first.IsFilled);
        Assert.Equal(Color.FromRgb(16, 185, 129), first.Color);

        // Undo modify
        Assert.True(history.Undo());
        Assert.Equal(new Rect(10, 10, 40, 40), first.Bounds);
        Assert.False(first.IsFilled);
        Assert.Equal(Color.FromRgb(239, 68, 68), first.Color);

        // Undo remove restores original z-order index 1
        Assert.True(history.Undo());
        Assert.Equal(new AnnotationItem[] { first, middle, last }, annotations);

        // Undo all adds
        Assert.True(history.Undo());
        Assert.True(history.Undo());
        Assert.True(history.Undo());
        Assert.Empty(annotations);
        Assert.False(history.CanUndo);
        Assert.Equal(5, history.RedoCount);

        // Redo all back to final state
        Assert.True(history.Redo());
        Assert.True(history.Redo());
        Assert.True(history.Redo());
        Assert.Equal(new AnnotationItem[] { first, middle, last }, annotations);

        Assert.True(history.Redo());
        Assert.Equal(new AnnotationItem[] { first, last }, annotations);

        Assert.True(history.Redo());
        Assert.Equal(new Rect(100, 120, 60, 30), first.Bounds);
        Assert.True(first.IsFilled);
        Assert.False(history.CanRedo);
        Assert.Equal(5, history.UndoCount);
    }

    [Fact]
    public void ModifyAnnotationCommand_BlurAnnotation_RestoresStateAndInvalidatesCache()
    {
        var background = CreateSolidQuadrantBitmap();
        var blur = new BlurAnnotation
        {
            Bounds = new Rect(0, 0, 4, 4),
            Mode = BlurMode.Pixelate,
            Strength = 2
        };

        var initialPatch = RenderBlurAndGetPatch(blur, background);
        var cacheHitPatch = RenderBlurAndGetPatch(blur, background);
        Assert.Same(initialPatch, cacheHitPatch);

        var before = (BlurAnnotation)blur.Clone();
        var after = (BlurAnnotation)blur.Clone();
        after.Mode = BlurMode.BoxBlur;
        after.Strength = 1;
        after.Bounds = new Rect(1, 1, 3, 3);

        var history = new HistoryManager();
        history.Execute(new ModifyAnnotationCommand(blur, before, after));

        Assert.Equal(BlurMode.BoxBlur, blur.Mode);
        Assert.Equal(1, blur.Strength);
        Assert.Equal(new Rect(1, 1, 3, 3), blur.Bounds);

        var afterExecutePatch = RenderBlurAndGetPatch(blur, background);
        Assert.NotSame(initialPatch, afterExecutePatch);

        Assert.True(history.Undo());
        Assert.Equal(BlurMode.Pixelate, blur.Mode);
        Assert.Equal(2, blur.Strength);
        Assert.Equal(new Rect(0, 0, 4, 4), blur.Bounds);

        var afterUndoPatch = RenderBlurAndGetPatch(blur, background);
        Assert.NotSame(afterExecutePatch, afterUndoPatch);

        // Even when before/after snapshots have identical properties, CopyStateFrom must still invalidate cache.
        var identicalSnapshot = blur.Clone();
        history.Execute(new ModifyAnnotationCommand(blur, identicalSnapshot, identicalSnapshot.Clone()));
        var afterSameStateExecutePatch = RenderBlurAndGetPatch(blur, background);
        Assert.NotSame(afterUndoPatch, afterSameStateExecutePatch);

        Assert.True(history.Undo());
        var afterSameStateUndoPatch = RenderBlurAndGetPatch(blur, background);
        Assert.NotSame(afterSameStateExecutePatch, afterSameStateUndoPatch);
    }

    [Fact]
    public void CropCommand_CropsPixelsShiftsIntersectingDropsOutsideAndRestoresOnUndo()
    {
        BitmapSource currentImage = CreateSolidQuadrantBitmap();
        var insideRect = new RectangleAnnotation { Bounds = new Rect(2, 2, 2, 2) };
        var partialRect = new RectangleAnnotation { Bounds = new Rect(0, 1, 3, 2) };
        var outsideRect = new RectangleAnnotation { Bounds = new Rect(0, 0, 1, 1) };
        var annotations = new List<AnnotationItem> { insideRect, partialRect, outsideRect };

        var history = new HistoryManager();
        var cropCmd = new CropCommand(
            () => currentImage,
            img => currentImage = img,
            annotations,
            new Int32Rect(2, 2, 2, 2));

        history.Execute(cropCmd);

        Assert.Equal(2, currentImage.PixelWidth);
        Assert.Equal(2, currentImage.PixelHeight);
        // Bottom-right 2x2 quadrant is pure opaque white (255, 255, 255, 255).
        byte[] croppedPixels = ReadPixels(currentImage);
        Assert.Equal(new byte[]
        {
            255, 255, 255, 255, 255, 255, 255, 255,
            255, 255, 255, 255, 255, 255, 255, 255
        }, croppedPixels);

        Assert.Equal(2, annotations.Count);
        var shiftedInside = Assert.IsType<RectangleAnnotation>(annotations[0]);
        var shiftedPartial = Assert.IsType<RectangleAnnotation>(annotations[1]);
        Assert.Equal(insideRect.Id, shiftedInside.Id);
        Assert.Equal(new Rect(0, 0, 2, 2), shiftedInside.Bounds);
        Assert.Equal(partialRect.Id, shiftedPartial.Id);
        Assert.Equal(new Rect(-2, -1, 3, 2), shiftedPartial.Bounds);

        // Undo must restore exact original image dimensions, pixels, count, and coordinates.
        Assert.True(history.Undo());
        Assert.Equal(4, currentImage.PixelWidth);
        Assert.Equal(4, currentImage.PixelHeight);
        byte[] restoredPixels = ReadPixels(currentImage);
        // Verify top-left pixel is red (B=0,G=0,R=255,A=255) and bottom-right is white.
        Assert.Equal(0, restoredPixels[0]);
        Assert.Equal(0, restoredPixels[1]);
        Assert.Equal(255, restoredPixels[2]);
        Assert.Equal(255, restoredPixels[3]);
        Assert.Equal(255, restoredPixels[60]);
        Assert.Equal(255, restoredPixels[61]);
        Assert.Equal(255, restoredPixels[62]);
        Assert.Equal(255, restoredPixels[63]);

        Assert.Equal(3, annotations.Count);
        Assert.Equal(new Rect(2, 2, 2, 2), annotations[0].GetBounds());
        Assert.Equal(new Rect(0, 1, 3, 2), annotations[1].GetBounds());
        Assert.Equal(new Rect(0, 0, 1, 1), annotations[2].GetBounds());
    }

    [Fact]
    public void Clear_ResetsBothStacksAndRaisesStateChanged()
    {
        var history = new HistoryManager();
        history.Execute(new CountingCommand("One"));
        history.Execute(new CountingCommand("Two"));
        Assert.True(history.Undo());
        Assert.Equal(1, history.UndoCount);
        Assert.Equal(1, history.RedoCount);

        int stateChangedCount = 0;
        history.StateChanged += (_, _) => stateChangedCount++;

        history.Clear();

        Assert.False(history.CanUndo);
        Assert.False(history.CanRedo);
        Assert.Equal(0, history.UndoCount);
        Assert.Equal(0, history.RedoCount);
        Assert.Equal(1, stateChangedCount);
    }

    [Fact]
    public void RemoveAnnotationCommand_UndoAfterNoOpRemove_DoesNotAddItem()
    {
        var annotations = new List<AnnotationItem>();
        var orphan = new RectangleAnnotation { Bounds = new Rect(0, 0, 10, 10) };
        var history = new HistoryManager();

        history.Execute(new RemoveAnnotationCommand(annotations, orphan));
        Assert.Empty(annotations);

        Assert.True(history.Undo());
        Assert.Empty(annotations);
    }

    [Fact]
    public void CropCommand_UndoPreservesObjectIdentityForPriorCommands()
    {
        BitmapSource currentImage = CreateSolidQuadrantBitmap();
        var annotations = new List<AnnotationItem>();
        var history = new HistoryManager();

        var rect = new RectangleAnnotation { Bounds = new Rect(2, 2, 2, 2) };
        history.Execute(new AddAnnotationCommand(annotations, rect));

        var before = rect.Clone();
        var after = (RectangleAnnotation)rect.Clone();
        after.Bounds = new Rect(1, 1, 3, 3);
        history.Execute(new ModifyAnnotationCommand(rect, before, after));

        history.Execute(new CropCommand(
            () => currentImage,
            img => currentImage = img,
            annotations,
            new Int32Rect(1, 1, 2, 2)));

        Assert.True(history.Undo()); // undo crop
        Assert.Same(rect, Assert.Single(annotations));
        Assert.Equal(new Rect(1, 1, 3, 3), rect.Bounds);

        Assert.True(history.Undo()); // undo modify must affect visible annotation
        Assert.Equal(new Rect(2, 2, 2, 2), Assert.Single(annotations).GetBounds());

        Assert.True(history.Undo()); // undo add must actually remove the annotation
        Assert.Empty(annotations);
    }

    [Fact]
    public void AddStepAnnotationCommand_UndoAndRedo_RestoreNextStepNumber()
    {
        var annotations = new List<AnnotationItem>();
        var history = new HistoryManager();
        int nextStep = 1;

        var step1 = new StepNumberAnnotation { Center = new Point(10, 10), Number = 1 };
        var step2 = new StepNumberAnnotation { Center = new Point(30, 30), Number = 2 };

        history.Execute(new AddStepAnnotationCommand(annotations, step1, previousNextStep: 1, newNextStep: 2, n => nextStep = n));
        Assert.Equal(2, nextStep);
        Assert.Single(annotations);

        history.Execute(new AddStepAnnotationCommand(annotations, step2, previousNextStep: 2, newNextStep: 3, n => nextStep = n));
        Assert.Equal(3, nextStep);
        Assert.Equal(2, annotations.Count);

        Assert.True(history.Undo());
        Assert.Equal(2, nextStep);
        Assert.Single(annotations);

        Assert.True(history.Redo());
        Assert.Equal(3, nextStep);
        Assert.Equal(2, annotations.Count);
    }
}
