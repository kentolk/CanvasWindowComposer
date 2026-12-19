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

    // ==================== Resize zones ====================

    [Fact]
    public void Resize_GrabLeftEdgeCenter_MovesOnlyTheLeftEdge()
    {
        var c = new WindowGestureController();
        Assert.True(c.BeginResize(HWnd, 100, 250, Rect, resizable: true, WidgetMode.None));

        // The grabbed edge follows the cursor's delta; the other three edges stay.
        Assert.Equal(new WindowRect(200, 100, 300, 300), c.Update(200, 250));
        Assert.Equal(new WindowRect(50, 100, 450, 300), c.Update(50, 250));
    }

    [Fact]
    public void Resize_GrabRightEdgeCenter_MovesOnlyTheRightEdge()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 500, 250, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(100, 100, 450, 300), c.Update(550, 250));
    }

    [Fact]
    public void Resize_GrabTopEdgeCenter_MovesOnlyTheTopEdge()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 300, 100, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(100, 150, 400, 250), c.Update(300, 150));
    }

    [Fact]
    public void Resize_GrabBottomEdgeCenter_MovesOnlyTheBottomEdge()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 300, 400, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(100, 100, 400, 350), c.Update(300, 450));
    }

    [Fact]
    public void Resize_GrabCorner_MovesBothAxes()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 100, 100, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(150, 150, 350, 250), c.Update(150, 150));
    }

    [Fact]
    public void Resize_ClampsToMinimumSize()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 100, 250, Rect, resizable: true, WidgetMode.None);

        // Dragging the left edge past the minimum keeps the right edge fixed.
        Assert.Equal(new WindowRect(300, 100, 200, 300), c.Update(450, 250));
        Assert.Equal(new WindowRect(300, 100, 200, 300), c.Update(500, 250));
        Assert.Equal(new WindowRect(300, 100, 200, 300), c.Update(600, 250));
    }

    [Fact]
    public void Resize_WorksWithNegativeCoordinates()
    {
        var c = new WindowGestureController();
        var negative = new WindowRect(-200, -100, 400, 300);
        // Grab 50px inside the left edge (Min-X zone) at the vertical centre
        // band (Centre-Y): only the left edge moves.
        c.BeginResize(HWnd, -150, 50, negative, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(-300, -100, 500, 300), c.Update(-250, 50));
    }

    [Fact]
    public void BeginResize_ExactCentre_ResizesFromCentre()
    {
        var c = new WindowGestureController();
        // AltSnap's centre band (24% per axis): a dead-centre grab resizes
        // symmetrically around the fixed centre on both axes.
        c.BeginResize(HWnd, 300, 250, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(0, 0, 600, 500), c.Update(400, 350));
    }

    [Fact]
    public void BeginResize_GrabInsideCornerRegion_ResizesBothAxes()
    {
        var c = new WindowGestureController();
        // 80px inside a 400px-wide window = 20% — inside the 38% corner band.
        c.BeginResize(HWnd, 180, 160, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(120, 120, 380, 280), c.Update(200, 180));
    }

    // Retargeted for the pinned-perpendicular scheme: an edge grab (top band
    // here, horizontal centre) moves ONLY the top edge — the X axis used to
    // grow symmetrically, which read as "the whole rect resizes from an edge".
    [Fact]
    public void BeginResize_GrabCentreXTopY_ResizesTopEdgeOnly()
    {
        var c = new WindowGestureController();
        c.BeginResize(HWnd, 300, 130, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(100, 150, 400, 250), c.Update(350, 180));
    }

    // Edge grab with a diagonal drag: the perpendicular axis must stay pinned
    // instead of growing symmetrically around the centre.
    [Fact]
    public void Resize_GrabLeftEdge_DiagonalDrag_KeepsHeightPinned()
    {
        var c = new WindowGestureController();
        // ox=0 -> Min-X edge band; oy=150/300 -> centred Y, now Pinned.
        c.BeginResize(HWnd, 100, 250, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(250, 100, 250, 300), c.Update(250, 400));
    }

    // A grab inside a corner region still resizes the two adjacent sides.
    [Fact]
    public void Resize_GrabCorner_DiagonalDrag_MovesBothAdjacentSides()
    {
        var c = new WindowGestureController();
        // ox=0, oy=0 -> Min-X + Min-Y corner.
        c.BeginResize(HWnd, 100, 100, Rect, resizable: true, WidgetMode.None);

        Assert.Equal(new WindowRect(180, 160, 320, 240), c.Update(180, 160));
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