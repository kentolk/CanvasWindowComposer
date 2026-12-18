using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class WindowGestureControllerTests
{
    private static readonly WindowRect Rect = new(100, 100, 400, 300);
    private static readonly IntPtr HWnd = (IntPtr)42;

    // ==================== BeginDrag ====================

    [Fact]
    public void BeginDrag_RejectsFixedWidget()
    {
        var c = new WindowGestureController();
        Assert.False(c.BeginDrag(HWnd, 200, 200, Rect, WidgetMode.Fixed));
        Assert.False(c.IsActive);
    }

    [Fact]
    public void BeginDrag_AllowsNoneAndMovable()
    {
        var c = new WindowGestureController();
        Assert.True(c.BeginDrag(HWnd, 200, 200, Rect, WidgetMode.None));
        Assert.True(c.IsActive);
        c.Cancel();
        Assert.True(c.BeginDrag(HWnd, 200, 200, Rect, WidgetMode.Movable));
        Assert.True(c.IsActive);
    }

    [Fact]
    public void Drag_UpdateTranslatesRectByCursorDelta()
    {
        var c = new WindowGestureController();
        c.BeginDrag(HWnd, 200, 200, Rect, WidgetMode.None);

        Assert.Equal(new WindowRect(150, 120, 400, 300), c.Update(250, 220));
        // Size never changes during a drag.
        Assert.Equal(new WindowRect(90, 95, 400, 300), c.Update(190, 195));
        Assert.Equal(HWnd, c.TargetHWnd);
    }

    [Fact]
    public void Drag_EndReturnsFinalRectAndDeactivates()
    {
        var c = new WindowGestureController();
        c.BeginDrag(HWnd, 200, 200, Rect, WidgetMode.None);
        c.Update(250, 220);

        Assert.Equal(new WindowRect(150, 120, 400, 300), c.End());
        Assert.False(c.IsActive);
        Assert.Null(c.Update(300, 300));
    }

    // ==================== BeginResize gating ====================

    [Fact]
    public void BeginResize_RejectsNonResizable()
    {
        var c = new WindowGestureController();
        Assert.False(c.BeginResize(HWnd, 150, 150, Rect, resizable: false, WidgetMode.None));
        Assert.False(c.IsActive);
    }

    [Fact]
    public void BeginResize_RejectsFixedWidget()
    {
        var c = new WindowGestureController();
        Assert.False(c.BeginResize(HWnd, 150, 150, Rect, resizable: true, WidgetMode.Fixed));
        Assert.False(c.IsActive);
    }

    // ==================== Resize quadrants ====================

    [Fact]
    public void Resize_TopLeftQuadrant_AnchorsBottomRight()
    {
        var c = new WindowGestureController();
        Assert.True(c.BeginResize(HWnd, 150, 150, Rect, resizable: true, WidgetMode.None));

        // Cursor left+above centre -> bottom-right corner (500, 400) stays fixed.
        Assert.Equal(new WindowRect(200, 200, 300, 200), c.Update(200, 200));
    }

    [Fact]
    public void Resize_BottomRightQuadrant_AnchorsTopLeft()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 600, 500, Rect, resizable: true, WidgetMode.None);

        // Cursor right+below centre -> top-left corner (100, 100) stays fixed.
        Assert.Equal(new WindowRect(100, 100, 500, 400), c.Update(600, 500));
    }

    [Fact]
    public void Resize_TopRightQuadrant_AnchorsBottomLeft()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 600, 150, Rect, resizable: true, WidgetMode.None);

        // Cursor right+above centre -> bottom-left corner (100, 400) stays fixed.
        Assert.Equal(new WindowRect(100, 200, 500, 200), c.Update(600, 200));
    }

    [Fact]
    public void Resize_BottomLeftQuadrant_AnchorsTopRight()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 150, 500, Rect, resizable: true, WidgetMode.None);

        // Cursor left+below centre -> top-right corner (500, 100) stays fixed.
        Assert.Equal(new WindowRect(200, 100, 300, 400), c.Update(200, 500));
    }

    [Fact]
    public void Resize_ClampsToMinimumSize()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 150, 150, Rect, resizable: true, WidgetMode.None);

        // Cursor 50px from the anchor on both axes: floor wins (200x100).
        Assert.Equal(new WindowRect(300, 300, 200, 100), c.Update(450, 350));
    }

    [Fact]
    public void Resize_WorksWithNegativeCoordinates()
    {
        var c = new WindowGestureController();
        var negative = new WindowRect(-200, -100, 400, 300);
        c.BeginResize(HWnd, -150, 0, negative, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(-250, -50, 450, 250), c.Update(-250, -50));
    }

    [Fact]
    public void BeginResize_ExactCentre_AnchorsTopLeft()
    {
        var c = new WindowGestureController();
        // Centre = (300, 250): neither axis is strictly left/above -> top-left anchor.
        c.BeginResize(HWnd, 300, 250, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(100, 100, 300, 250), c.Update(400, 350));
    }

    // ==================== Inactive / cancel ====================

    [Fact]
    public void Update_WhenInactiveReturnsNull()
    {
        var c = new WindowGestureController();
        Assert.Null(c.Update(10, 10));
    }

    [Fact]
    public void End_WhenInactiveReturnsDefault()
    {
        var c = new WindowGestureController();
        Assert.Equal(default(WindowRect), c.End());
    }

    [Fact]
    public void Cancel_ResetsState()
    {
        var c = new WindowGestureController();
        c.BeginDrag(HWnd, 200, 200, Rect, WidgetMode.None);
        c.Update(250, 220);

        c.Cancel();
        Assert.False(c.IsActive);
        Assert.Equal(IntPtr.Zero, c.TargetHWnd);
        Assert.Null(c.Update(300, 300));
    }
}