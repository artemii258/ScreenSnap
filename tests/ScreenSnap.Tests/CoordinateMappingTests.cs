using System.Windows;
using ScreenSnap.Native;
using ScreenSnap.Services;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class CoordinateMappingTests
{
    [Theory]
    [InlineData(1920.0, 1080.0, 1920, 1080, 100.0, 200.0, 100.0, 200.0)] // 100%
    [InlineData(1536.0, 864.0, 1920, 1080, 100.0, 200.0, 125.0, 250.0)]  // 125%
    [InlineData(1280.0, 720.0, 1920, 1080, 100.0, 200.0, 150.0, 300.0)]  // 150%
    [InlineData(960.0, 540.0, 1920, 1080, 100.0, 200.0, 200.0, 400.0)]   // 200%
    public void CanvasToPixel_AndPixelToCanvas_RoundTripAcrossDpiScales(
        double canvasW, double canvasH, int pixelW, int pixelH,
        double canvasX, double canvasY, double expectedPixelX, double expectedPixelY)
    {
        var canvasPoint = new Point(canvasX, canvasY);

        Point pixelPoint = CoordinateMapper.CanvasToPixel(canvasPoint, canvasW, canvasH, pixelW, pixelH);
        Assert.Equal(expectedPixelX, pixelPoint.X, 6);
        Assert.Equal(expectedPixelY, pixelPoint.Y, 6);

        Point roundTripped = CoordinateMapper.PixelToCanvas(pixelPoint, canvasW, canvasH, pixelW, pixelH);
        Assert.Equal(canvasX, roundTripped.X, 6);
        Assert.Equal(canvasY, roundTripped.Y, 6);
    }

    [Fact]
    public void CanvasToPixel_ClampsOutOfRangeCoordinatesAndHandlesInvalidBounds()
    {
        Assert.Equal(
            new Point(0, 0),
            CoordinateMapper.CanvasToPixel(new Point(-50, -10), 1536, 864, 1920, 1080));

        Assert.Equal(
            new Point(1920, 1080),
            CoordinateMapper.CanvasToPixel(new Point(2000, 1200), 1536, 864, 1920, 1080));

        Assert.Equal(
            new Point(0, 0),
            CoordinateMapper.CanvasToPixel(new Point(50, 50), 0, 864, 1920, 1080));

        Assert.Equal(
            new Point(0, 0),
            CoordinateMapper.PixelToCanvas(new Point(50, 50), 1536, 864, 0, 1080));
    }

    [Fact]
    public void CanvasRectToPixelRect_ScalesAt125And150ClipsEdgesAndRejectsEmpty()
    {
        // 125% DPI: 1536x864 -> 1920x1080 (factor 1.25)
        Assert.Equal(
            new Int32Rect(125, 250, 500, 300),
            CoordinateMapper.CanvasRectToPixelRect(new Rect(100, 200, 400, 240), 1536, 864, 1920, 1080));

        // 150% DPI: 1280x720 -> 1920x1080 (factor 1.5)
        Assert.Equal(
            new Int32Rect(150, 300, 600, 360),
            CoordinateMapper.CanvasRectToPixelRect(new Rect(100, 200, 400, 240), 1280, 720, 1920, 1080));

        // Near right/bottom edge: left=1875, top=1065, clipped right=1920, bottom=1080
        Assert.Equal(
            new Int32Rect(1875, 1065, 45, 15),
            CoordinateMapper.CanvasRectToPixelRect(new Rect(1500, 852, 100, 50), 1536, 864, 1920, 1080));

        // Negative origin clipped to 0,0
        Assert.Equal(
            new Int32Rect(0, 0, 100, 50),
            CoordinateMapper.CanvasRectToPixelRect(new Rect(-20, -10, 100, 50), 1536, 864, 1920, 1080));

        // Empty / zero-size rects return Int32Rect.Empty
        Assert.Equal(
            Int32Rect.Empty,
            CoordinateMapper.CanvasRectToPixelRect(Rect.Empty, 1536, 864, 1920, 1080));
        Assert.Equal(
            Int32Rect.Empty,
            CoordinateMapper.CanvasRectToPixelRect(new Rect(10, 10, 0, 50), 1536, 864, 1920, 1080));
    }

    [Fact]
    public void VirtualRectToCanvasRect_MapsDualMonitorNegativeOriginClipsAndRejectsDisjoint()
    {
        var virtualBounds = new RECT(-1920, 0, 1920, 1080); // 3840x1080
        const double canvasW = 1920.0;
        const double canvasH = 540.0; // scale 0.5

        // Window filling left monitor (-1920..0, 0..1080) maps to left half of canvas
        var leftWindow = new RECT(-1920, 0, 0, 1080);
        Assert.Equal(
            new Rect(0, 0, 960, 540),
            CoordinateMapper.VirtualRectToCanvasRect(leftWindow, virtualBounds, canvasW, canvasH));

        // Window spanning across both monitors
        var spanningWindow = new RECT(-960, 270, 960, 810);
        Assert.Equal(
            new Rect(480, 135, 960, 270),
            CoordinateMapper.VirtualRectToCanvasRect(spanningWindow, virtualBounds, canvasW, canvasH));

        // Window extending beyond left and top edges gets clipped to virtualBounds
        var overhangingWindow = new RECT(-2100, -100, -960, 540);
        Assert.Equal(
            new Rect(0, 0, 480, 270),
            CoordinateMapper.VirtualRectToCanvasRect(overhangingWindow, virtualBounds, canvasW, canvasH));

        // Disjoint window returns Rect.Empty
        var disjointWindow = new RECT(2000, 0, 2500, 400);
        Assert.Equal(
            Rect.Empty,
            CoordinateMapper.VirtualRectToCanvasRect(disjointWindow, virtualBounds, canvasW, canvasH));
    }

    [Fact]
    public void CanvasPointToVirtualScreenPoint_HandlesNegativeOriginAndClampsToInclusiveMaxMinusOne()
    {
        var virtualBounds = new RECT(-1920, 0, 1920, 1080);

        POINT origin = CoordinateMapper.CanvasPointToVirtualScreenPoint(new Point(0, 0), 1920, 540, virtualBounds);
        Assert.Equal(-1920, origin.X);
        Assert.Equal(0, origin.Y);

        POINT center = CoordinateMapper.CanvasPointToVirtualScreenPoint(new Point(960, 270), 1920, 540, virtualBounds);
        Assert.Equal(0, center.X);
        Assert.Equal(540, center.Y);

        POINT maxClamped = CoordinateMapper.CanvasPointToVirtualScreenPoint(new Point(1920, 540), 1920, 540, virtualBounds);
        Assert.Equal(1919, maxClamped.X);
        Assert.Equal(1079, maxClamped.Y);

        POINT minClamped = CoordinateMapper.CanvasPointToVirtualScreenPoint(new Point(-10, -5), 1920, 540, virtualBounds);
        Assert.Equal(-1920, minClamped.X);
        Assert.Equal(0, minClamped.Y);
    }

    [Theory]
    [InlineData(10, 20, 110, 70)]   // top-left to bottom-right
    [InlineData(110, 70, 10, 20)]   // bottom-right to top-left
    [InlineData(110, 20, 10, 70)]   // top-right to bottom-left
    [InlineData(10, 70, 110, 20)]   // bottom-left to top-right
    public void NormalizeRect_AllFourDragDirections_ProduceIdenticalRect(
        double x1, double y1, double x2, double y2)
    {
        Assert.Equal(
            new Rect(10, 20, 100, 50),
            CoordinateMapper.NormalizeRect(new Point(x1, y1), new Point(x2, y2)));
    }

    [Fact]
    public void ClampRect_ClampsAgainstCanvasBoundsAndReturnsEmptyForNonPositiveBounds()
    {
        Assert.Equal(
            new Rect(20, 30, 100, 80),
            CoordinateMapper.ClampRect(new Rect(20, 30, 100, 80), 400, 300));

        Assert.Equal(
            new Rect(0, 0, 400, 300),
            CoordinateMapper.ClampRect(new Rect(-50, -25, 600, 500), 400, 300));

        Assert.Equal(
            new Rect(400, 100, 0, 50),
            CoordinateMapper.ClampRect(new Rect(500, 100, 50, 50), 400, 300));

        Assert.Equal(Rect.Empty, CoordinateMapper.ClampRect(new Rect(10, 10, 50, 50), 0, 300));
        Assert.Equal(Rect.Empty, CoordinateMapper.ClampRect(new Rect(10, 10, 50, 50), 400, -10));
    }

    [Fact]
    public void CanvasRectToPixelRect_CompletelyOutOfBounds_ReturnsEmpty()
    {
        Assert.Equal(
            Int32Rect.Empty,
            CoordinateMapper.CanvasRectToPixelRect(new Rect(2000, 100, 100, 50), 1536, 864, 1920, 1080));

        Assert.Equal(
            Int32Rect.Empty,
            CoordinateMapper.CanvasRectToPixelRect(new Rect(-200, -100, 50, 50), 1536, 864, 1920, 1080));
    }
}
