using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScreenSnap.Annotations;
using ScreenSnap.Models;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class AnnotationTests
{
    [Fact]
    public void LineAnnotation_HitTestMoveResizeAndCloneIndependence()
    {
        var line = new LineAnnotation
        {
            Start = new Point(10, 20),
            End = new Point(110, 20),
            StrokeThickness = 3.0,
            Color = Color.FromRgb(10, 20, 30)
        };

        // Midpoint and endpoints hit; point beyond tolerance=8.0 misses.
        Assert.True(line.HitTest(new Point(60, 20)));
        Assert.True(line.HitTest(new Point(10, 20)));
        Assert.True(line.HitTest(new Point(110, 20)));
        Assert.True(line.HitTest(new Point(60, 27.5)));
        Assert.False(line.HitTest(new Point(60, 28.5)));
        Assert.False(line.HitTest(new Point(120, 20)));

        line.Move(new Vector(5, -10));
        Assert.Equal(new Point(15, 10), line.Start);
        Assert.Equal(new Point(115, 10), line.End);

        // Resize EndPoint without snapping
        line.Resize(ResizeHandle.EndPoint, new Point(45, 50), keepAspectRatio: false);
        Assert.Equal(new Point(15, 10), line.Start);
        Assert.Equal(new Point(45, 50), line.End);

        // Resize EndPoint with 45° snap: dx=24, dy=7 from Start(15,10) -> dist=25 -> snaps to 0° => (40, 10)
        line.Resize(ResizeHandle.EndPoint, new Point(39, 17), keepAspectRatio: true);
        Assert.Equal(40.0, line.End.X, 6);
        Assert.Equal(10.0, line.End.Y, 6);

        // Resize StartPoint with 45° snap: from End(40,10) to (47,34) -> dx=7, dy=24, dist=25 -> snaps to 90° => (40, 35)
        line.Resize(ResizeHandle.StartPoint, new Point(47, 34), keepAspectRatio: true);
        Assert.Equal(40.0, line.Start.X, 6);
        Assert.Equal(35.0, line.Start.Y, 6);

        // Clone must be independent from original
        var clone = Assert.IsType<LineAnnotation>(line.Clone());
        clone.Start = new Point(0, 0);
        clone.End = new Point(99, 99);
        clone.Color = Colors.Yellow;
        Assert.Equal(new Point(40, 35), line.Start);
        Assert.Equal(new Point(40, 10), line.End);
        Assert.Equal(Color.FromRgb(10, 20, 30), line.Color);
    }

    [Fact]
    public void ArrowAnnotation_HitTestUsesWiderToleranceAndCloneIsIndependent()
    {
        var arrow = new ArrowAnnotation
        {
            Start = new Point(0, 50),
            End = new Point(100, 50),
            StrokeThickness = 3.0
        };

        // ArrowAnnotation hitDist = max(tolerance=8.0, 3.0*1.2 + 6.0 = 9.6) = 9.6
        Assert.True(arrow.HitTest(new Point(50, 50)));
        Assert.True(arrow.HitTest(new Point(0, 50)));
        Assert.True(arrow.HitTest(new Point(100, 50)));
        Assert.True(arrow.HitTest(new Point(50, 59.5)));
        Assert.False(arrow.HitTest(new Point(50, 59.7)));

        arrow.Move(new Vector(10, -5));
        Assert.Equal(new Point(10, 45), arrow.Start);
        Assert.Equal(new Point(110, 45), arrow.End);

        // Resize StartPoint without snap, then EndPoint with 45° snap
        arrow.Resize(ResizeHandle.StartPoint, new Point(0, 0), keepAspectRatio: false);
        Assert.Equal(new Point(0, 0), arrow.Start);

        arrow.Resize(ResizeHandle.EndPoint, new Point(8, -6), keepAspectRatio: true);
        Assert.Equal(7.071068, arrow.End.X, 5);
        Assert.Equal(-7.071068, arrow.End.Y, 5);

        var clone = Assert.IsType<ArrowAnnotation>(arrow.Clone());
        clone.Move(new Vector(50, 50));
        clone.StrokeThickness = 10.0;
        Assert.Equal(new Point(0, 0), arrow.Start);
        Assert.Equal(3.0, arrow.StrokeThickness);
    }

    [Fact]
    public void RectangleAnnotation_HollowVsFilledHitTestMoveResizeFlipAndClone()
    {
        var rect = new RectangleAnnotation
        {
            Bounds = new Rect(100, 100, 200, 100),
            StrokeThickness = 3.0,
            IsFilled = false
        };

        // Hollow: edge hits, center misses
        Assert.True(rect.HitTest(new Point(200, 100)));
        Assert.True(rect.HitTest(new Point(100, 150)));
        Assert.False(rect.HitTest(new Point(200, 150)));

        // Filled: center hits, outside beyond tolerance=8 misses
        rect.IsFilled = true;
        Assert.True(rect.HitTest(new Point(200, 150)));
        Assert.True(rect.HitTest(new Point(200, 93)));
        Assert.False(rect.HitTest(new Point(200, 91)));

        rect.Move(new Vector(-20, 10));
        Assert.Equal(new Rect(80, 110, 200, 100), rect.Bounds);

        // Resize BottomRight with keepAspectRatio: w=140, h=60 -> square 140x140
        rect.Resize(ResizeHandle.BottomRight, new Point(220, 170), keepAspectRatio: true);
        Assert.Equal(new Rect(80, 110, 140, 140), rect.Bounds);

        // Dragging Right edge past Left edge (80) flips rectangle
        rect.Resize(ResizeHandle.Right, new Point(30, 150), keepAspectRatio: false);
        Assert.Equal(new Rect(30, 110, 50, 140), rect.Bounds);

        var clone = Assert.IsType<RectangleAnnotation>(rect.Clone());
        clone.Bounds = new Rect(0, 0, 10, 10);
        clone.IsFilled = false;
        Assert.Equal(new Rect(30, 110, 50, 140), rect.Bounds);
        Assert.True(rect.IsFilled);
    }

    [Fact]
    public void EllipseAnnotation_HollowVsFilledHitTestMoveResizeFlipAndClone()
    {
        var ellipse = new EllipseAnnotation
        {
            Bounds = new Rect(100, 100, 200, 100),
            StrokeThickness = 3.0,
            IsFilled = false
        };

        // Hollow: cardinal edge points hit, center misses
        Assert.True(ellipse.HitTest(new Point(300, 150)));
        Assert.True(ellipse.HitTest(new Point(200, 100)));
        Assert.False(ellipse.HitTest(new Point(200, 150)));

        // Filled: center hits, far outside misses
        ellipse.IsFilled = true;
        Assert.True(ellipse.HitTest(new Point(200, 150)));
        Assert.False(ellipse.HitTest(new Point(200, 90)));

        ellipse.Move(new Vector(10, 20));
        Assert.Equal(new Rect(110, 120, 200, 100), ellipse.Bounds);

        // Resize BottomRight with keepAspectRatio
        ellipse.Resize(ResizeHandle.BottomRight, new Point(210, 320), keepAspectRatio: true);
        Assert.Equal(new Rect(110, 120, 200, 200), ellipse.Bounds);

        // Dragging Bottom edge past Top edge (120) flips ellipse
        ellipse.Resize(ResizeHandle.Bottom, new Point(200, 70), keepAspectRatio: false);
        Assert.Equal(new Rect(110, 70, 200, 50), ellipse.Bounds);

        var clone = Assert.IsType<EllipseAnnotation>(ellipse.Clone());
        clone.Bounds = new Rect(5, 5, 10, 10);
        clone.IsFilled = false;
        Assert.Equal(new Rect(110, 70, 200, 50), ellipse.Bounds);
        Assert.True(ellipse.IsFilled);
    }

    [Fact]
    public void FreehandAnnotation_AddPointThresholdSinglePointHighlighterMoveResizeAndDeepClone()
    {
        var freehand = new FreehandAnnotation
        {
            StrokeThickness = 2.0,
            IsHighlighter = false
        };

        Assert.Equal(2.0, freehand.EffectiveStrokeThickness);
        Assert.Equal(Rect.Empty, freehand.GetBounds());
        Assert.False(freehand.HitTest(new Point(0, 0)));

        freehand.AddPoint(new Point(10, 20));
        // Distance sqrt(2) ~= 1.414 < 1.5 -> skipped
        freehand.AddPoint(new Point(11, 21));
        // Distance 1.49 < 1.5 -> skipped
        freehand.AddPoint(new Point(11.49, 20));
        Assert.Single(freehand.Points);

        // Single-point bounds and hit-test
        Assert.Equal(new Rect(10, 20, 1, 1), freehand.GetBounds());
        Assert.True(freehand.HitTest(new Point(15, 20)));
        Assert.False(freehand.HitTest(new Point(20, 20)));

        // Exactly 1.5px -> accepted
        freehand.AddPoint(new Point(11.5, 20));
        Assert.Equal(2, freehand.Points.Count);

        // Highlighter thickness: max(14.0, StrokeThickness * 4.0)
        freehand.IsHighlighter = true;
        Assert.Equal(14.0, freehand.EffectiveStrokeThickness);
        freehand.StrokeThickness = 5.0;
        Assert.Equal(20.0, freehand.EffectiveStrokeThickness);

        // Replace points to test Move & proportional Resize cleanly
        freehand.Points = new List<Point>
        {
            new(10, 20),
            new(30, 40),
            new(50, 60)
        };
        Assert.Equal(4, freehand.GetHandles().Count);

        freehand.Move(new Vector(5, -5));
        Assert.Equal(new Point(15, 15), freehand.Points[0]);
        Assert.Equal(new Point(35, 35), freehand.Points[1]);
        Assert.Equal(new Point(55, 55), freehand.Points[2]);

        // Resize BottomRight from (55,55) to (95,95): oldBounds (15,15,40,40) -> newBounds (15,15,80,80), scale 2x
        freehand.Resize(ResizeHandle.BottomRight, new Point(95, 95), keepAspectRatio: false);
        Assert.Equal(new Point(15, 15), freehand.Points[0]);
        Assert.Equal(new Point(55, 55), freehand.Points[1]);
        Assert.Equal(new Point(95, 95), freehand.Points[2]);

        // Clone must deep-copy Points list
        var clone = Assert.IsType<FreehandAnnotation>(freehand.Clone());
        clone.Points[0] = new Point(999, 999);
        clone.Points.Add(new Point(1000, 1000));
        Assert.Equal(3, freehand.Points.Count);
        Assert.Equal(new Point(15, 15), freehand.Points[0]);
    }

    [Fact]
    public void StepNumberAnnotation_BoundsHitTestMoveCopyStateAndEmptyHandles()
    {
        var step = new StepNumberAnnotation
        {
            Center = new Point(50, 60),
            Number = 3,
            Radius = 16.0,
            Color = Color.FromRgb(59, 130, 246)
        };

        Assert.Equal(new Rect(34, 44, 32, 32), step.GetBounds());
        Assert.Empty(step.GetHandles());

        // hitRadius = Radius(16) + tolerance(8) * 0.6 = 20.8
        Assert.True(step.HitTest(new Point(70, 60)));
        Assert.False(step.HitTest(new Point(71, 60)));

        step.Move(new Vector(-10, 15));
        Assert.Equal(new Point(40, 75), step.Center);

        var source = new StepNumberAnnotation
        {
            Center = new Point(200, 300),
            Number = 12,
            Radius = 24.0,
            Color = Color.FromRgb(16, 185, 129),
            StrokeThickness = 6.0
        };
        step.CopyStateFrom(source);

        Assert.Equal(new Point(200, 300), step.Center);
        Assert.Equal(12, step.Number);
        Assert.Equal(24.0, step.Radius);
        Assert.Equal(Color.FromRgb(16, 185, 129), step.Color);
        Assert.Equal(6.0, step.StrokeThickness);
    }

    [Fact]
    public void TextAnnotation_BackgroundPaddingHitTestMoveAndCopyState()
    {
        var text = new TextAnnotation
        {
            Position = new Point(30, 40),
            Text = "Hello",
            FontSize = 20.0,
            HasBackground = true
        };

        Rect boundsWithBg = text.GetBounds();
        text.HasBackground = false;
        Rect boundsWithoutBg = text.GetBounds();

        // HasBackground adds PadX*2=20 vs 4 (+16 width) and PadY*2=10 vs 4 (+6 height).
        Assert.True(boundsWithBg.Width > boundsWithoutBg.Width);
        Assert.True(boundsWithBg.Height > boundsWithoutBg.Height);
        Assert.Equal(16.0, boundsWithBg.Width - boundsWithoutBg.Width, 6);
        Assert.Equal(6.0, boundsWithBg.Height - boundsWithoutBg.Height, 6);

        Assert.Empty(text.GetHandles());

        Assert.True(text.HitTest(new Point(boundsWithoutBg.Left - 7, boundsWithoutBg.Top)));
        Assert.False(text.HitTest(new Point(boundsWithoutBg.Left - 9, boundsWithoutBg.Top)));

        text.Move(new Vector(12, -8));
        Assert.Equal(new Point(42, 32), text.Position);

        var source = new TextAnnotation
        {
            Position = new Point(100, 200),
            Text = "Updated",
            FontSize = 32.0,
            HasBackground = true,
            FontFamilyName = "Consolas",
            Color = Colors.Lime
        };
        text.CopyStateFrom(source);

        Assert.Equal(new Point(100, 200), text.Position);
        Assert.Equal("Updated", text.Text);
        Assert.Equal(32.0, text.FontSize);
        Assert.True(text.HasBackground);
        Assert.Equal("Consolas", text.FontFamilyName);
        Assert.Equal(Colors.Lime, text.Color);
    }

    [Fact]
    public void BlurAnnotation_HitTestMoveResizeCloneAndCopyState()
    {
        var blur = new BlurAnnotation
        {
            Bounds = new Rect(20, 30, 100, 60),
            Mode = BlurMode.Pixelate,
            Strength = 14
        };

        // BlurAnnotation inflates bounds by tolerance * 0.5 = 4.0
        Assert.True(blur.HitTest(new Point(70, 60)));
        Assert.True(blur.HitTest(new Point(16.5, 60)));
        Assert.False(blur.HitTest(new Point(15.5, 60)));

        blur.Move(new Vector(10, -10));
        Assert.Equal(new Rect(30, 20, 100, 60), blur.Bounds);

        blur.Resize(ResizeHandle.TopLeft, new Point(10, 0), keepAspectRatio: false);
        Assert.Equal(new Rect(10, 0, 120, 80), blur.Bounds);

        var clone = Assert.IsType<BlurAnnotation>(blur.Clone());
        clone.Bounds = new Rect(0, 0, 10, 10);
        clone.Mode = BlurMode.BoxBlur;
        clone.Strength = 4;

        Assert.Equal(new Rect(10, 0, 120, 80), blur.Bounds);
        Assert.Equal(BlurMode.Pixelate, blur.Mode);
        Assert.Equal(14, blur.Strength);

        blur.CopyStateFrom(clone);
        Assert.Equal(new Rect(0, 0, 10, 10), blur.Bounds);
        Assert.Equal(BlurMode.BoxBlur, blur.Mode);
        Assert.Equal(4, blur.Strength);
    }

    [Theory]
    [InlineData(24.0, 7.0, 25.0, 0.0)]
    [InlineData(8.0, 6.0, 7.071068, 7.071068)]
    [InlineData(7.0, 24.0, 0.0, 25.0)]
    [InlineData(8.0, -6.0, 7.071068, -7.071068)]
    public void SnapTo45Degrees_SnapsToNearest45DegreeAxisPreservingDistance(
        double dx, double dy, double expectedDx, double expectedDy)
    {
        var origin = new Point(10, 20);
        var target = new Point(origin.X + dx, origin.Y + dy);

        Point snapped = AnnotationItem.SnapTo45Degrees(origin, target);

        Assert.Equal(origin.X + expectedDx, snapped.X, 5);
        Assert.Equal(origin.Y + expectedDy, snapped.Y, 5);
    }

    [Fact]
    public void ApplyRectResize_HandlesSingleEdgeCornerAspectAndMinimum4pxClamp()
    {
        var original = new Rect(10, 20, 100, 50);

        // Single edge drag
        Assert.Equal(
            new Rect(10, 20, 140, 50),
            AnnotationItem.ApplyRectResize(original, ResizeHandle.Right, new Point(150, 999), keepAspectRatio: false));

        Assert.Equal(
            new Rect(10, 5, 100, 65),
            AnnotationItem.ApplyRectResize(original, ResizeHandle.Top, new Point(999, 5), keepAspectRatio: false));

        // Corner keepAspectRatio: w=140, h=60 -> side=140
        Assert.Equal(
            new Rect(10, 20, 140, 140),
            AnnotationItem.ApplyRectResize(original, ResizeHandle.BottomRight, new Point(150, 80), keepAspectRatio: true));

        // Minimum 4px width/height clamp
        Assert.Equal(
            new Rect(10, 20, 4, 50),
            AnnotationItem.ApplyRectResize(original, ResizeHandle.Right, new Point(11, 40), keepAspectRatio: false));

        Assert.Equal(
            new Rect(10, 20, 100, 4),
            AnnotationItem.ApplyRectResize(original, ResizeHandle.Bottom, new Point(40, 20), keepAspectRatio: false));

        // Flipping with keepAspectRatio past opposite corner
        var square = new Rect(100, 100, 50, 50);
        Assert.Equal(
            new Rect(80, 80, 20, 20),
            AnnotationItem.ApplyRectResize(square, ResizeHandle.BottomRight, new Point(80, 90), keepAspectRatio: true));

        // Non-resize handle leaves rect unchanged
        Assert.Equal(
            original,
            AnnotationItem.ApplyRectResize(original, ResizeHandle.None, new Point(0, 0), keepAspectRatio: false));
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(5.0)]
    [InlineData(10.0)]
    [InlineData(15.0)]
    [InlineData(21.0)]
    [InlineData(40.0)]
    public void ArrowAnnotation_RenderShortArrow_DoesNotThrow(double length)
    {
        var arrow = new ArrowAnnotation
        {
            Start = new Point(10, 10),
            End = new Point(10 + length, 10),
            StrokeThickness = 3.5
        };

        var group = new DrawingGroup();
        using (DrawingContext dc = group.Open())
        {
            arrow.Render(dc, null);
        }

        Assert.NotEmpty(group.Children);
    }

    [Fact]
    public void BlurAnnotation_RenderCompletelyOffScreen_DrawsNothing()
    {
        var bg = BitmapSource.Create(10, 10, 96, 96, PixelFormats.Bgra32, null, new byte[10 * 10 * 4], 40);
        bg.Freeze();

        var offScreen = new BlurAnnotation { Bounds = new Rect(50, 50, 20, 20) };
        var group = new DrawingGroup();
        using (DrawingContext dc = group.Open())
        {
            offScreen.Render(dc, bg);
        }

        Assert.Empty(group.Children);
    }
}
