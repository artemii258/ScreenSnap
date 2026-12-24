using System.Windows;
using ScreenSnap.Native;
using ScreenSnap.Windows;
using Xunit;

namespace ScreenSnap.Tests;

public sealed class TrayPopupTests
{
    [Fact]
    public void CalculatePopupPosition_BottomRightTaskbar_100PercentDpi_ClampsAboveTaskbarAndRightEdge()
    {
        var cursor = new POINT { X = 1820, Y = 1060 };
        var workArea = new RECT(0, 0, 1920, 1040);

        Point pos = TrayPopupWindow.CalculatePopupPosition(
            cursor,
            workArea,
            scaleX: 1.0,
            scaleY: 1.0,
            popupWidthDip: 368,
            popupHeightDip: 340,
            marginDip: 8.0);

        Assert.Equal(1920 - 368 - 8.0, pos.X, precision: 2);
        Assert.Equal(1040 - 340 - 8.0, pos.Y, precision: 2);
    }

    [Fact]
    public void CalculatePopupPosition_HighDpi150Percent_DividesPhysicalCoordsByDpiScale()
    {
        var cursor = new POINT { X = 2730, Y = 1590 };
        var workArea = new RECT(0, 0, 2880, 1560);

        Point pos = TrayPopupWindow.CalculatePopupPosition(
            cursor,
            workArea,
            scaleX: 1.5,
            scaleY: 1.5,
            popupWidthDip: 368,
            popupHeightDip: 340,
            marginDip: 8.0);

        // 2880 / 1.5 = 1920 DIP, 1560 / 1.5 = 1040 DIP
        Assert.Equal(1920 - 368 - 8.0, pos.X, precision: 2);
        Assert.Equal(1040 - 340 - 8.0, pos.Y, precision: 2);
    }

    [Fact]
    public void CalculatePopupPosition_TopTaskbar_PositionsBelowTopWorkAreaEdge()
    {
        var cursor = new POINT { X = 1820, Y = 20 };
        var workArea = new RECT(0, 40, 1920, 1080);

        Point pos = TrayPopupWindow.CalculatePopupPosition(
            cursor,
            workArea,
            scaleX: 1.0,
            scaleY: 1.0,
            popupWidthDip: 368,
            popupHeightDip: 340,
            marginDip: 8.0);

        Assert.Equal(1920 - 368 - 8.0, pos.X, precision: 2);
        Assert.Equal(40 + 8.0, pos.Y, precision: 2);
    }

    [Fact]
    public void CalculatePopupPosition_SecondaryMonitorNegativeCoords_ClampsInsideMonitorWorkArea()
    {
        var cursor = new POINT { X = -120, Y = 1060 };
        var workArea = new RECT(-1920, 0, 0, 1040);

        Point pos = TrayPopupWindow.CalculatePopupPosition(
            cursor,
            workArea,
            scaleX: 1.0,
            scaleY: 1.0,
            popupWidthDip: 368,
            popupHeightDip: 340,
            marginDip: 8.0);

        Assert.InRange(pos.X, -1920 + 8.0, 0 - 368 - 8.0);
        Assert.Equal(0 - 368 - 8.0, pos.X, precision: 2);
        Assert.Equal(1040 - 340 - 8.0, pos.Y, precision: 2);
    }

    [Fact]
    public void CalculatePopupPosition_TinyWorkAreaSmallerThanPopup_ReturnsFiniteSafeCoordinates()
    {
        var cursor = new POINT { X = 100, Y = 100 };
        var workArea = new RECT(0, 0, 200, 150);

        Point pos = TrayPopupWindow.CalculatePopupPosition(
            cursor,
            workArea,
            scaleX: 1.0,
            scaleY: 1.0,
            popupWidthDip: 368,
            popupHeightDip: 340,
            marginDip: 8.0);

        Assert.True(double.IsFinite(pos.X));
        Assert.True(double.IsFinite(pos.Y));
        Assert.Equal(8.0, pos.X, precision: 2);
        Assert.Equal(8.0, pos.Y, precision: 2);
    }
}
