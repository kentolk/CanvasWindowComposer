using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

public class WindowSnapTests
{
    private static readonly FakeScreens Screens = new();

    private static List<WindowRect> Rects(params WindowRect[] rects) => new(rects);

    [Fact]
    public void SnapDragged_NeighbourEdge_LeavesTheGap()
    {
        var dragged = new WindowRect(502, 100, 100, 100);
        var neighbour = new WindowRect(605, 100, 100, 100);

        var r = WindowSnap.SnapDragged(dragged, Rects(neighbour), Screens, 552, 150);

        // Right edge 602 is 3px from the neighbour's left edge (605): the snap
        // parks it at 605 - 5 = 600.
        Assert.Equal(500, r.X);
        Assert.Equal(100, r.W);
    }

    [Fact]
    public void SnapDragged_NeighbourFarAway_DoesNothing()
    {
        var dragged = new WindowRect(500, 100, 100, 100);
        var neighbour = new WindowRect(650, 100, 100, 100);

        var r = WindowSnap.SnapDragged(dragged, Rects(neighbour), Screens, 550, 150);

        Assert.Equal(dragged, r);
    }

    [Fact]
    public void SnapDragged_TwoNeighbours_SnapsBothEdges()
    {
        var dragged = new WindowRect(502, 100, 100, 100);
        var left = new WindowRect(100, 100, 395, 100);
        var right = new WindowRect(605, 100, 100, 100);

        var r = WindowSnap.SnapDragged(dragged, Rects(left, right), Screens, 552, 150);

        Assert.Equal(500, r.X);
        Assert.Equal(100, r.W);
    }

    [Fact]
    public void SnapDragged_MousePokeAtMonitorTop_MaximizesToTheWorkingArea()
    {
        // The poke is mouse-driven: the cursor near the monitor's top edge
        // maximizes even though the window's own top edge is far from it.
        var dragged = new WindowRect(100, 300, 300, 200);

        var r = WindowSnap.SnapDragged(dragged, new List<WindowRect>(), Screens, 250, 5);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), r);
    }

    [Fact]
    public void SnapDragged_WindowEdgeAtTop_SnapsWithGapWithoutMaximizing()
    {
        // The grab point can be far below the top edge when the window reaches
        // the monitor top. This aligns the window without triggering maximize.
        var dragged = new WindowRect(100, 8, 300, 200);

        var r = WindowSnap.SnapDragged(dragged, new List<WindowRect>(), Screens, 250, 500);

        Assert.Equal(new WindowRect(100, WindowSnap.GapPx, 300, 200), r);
    }

    [Fact]
    public void SnapDragged_TopMonitorEdge_UsesConfiguredGap()
    {
        var dragged = new WindowRect(100, 8, 300, 200);

        var r = WindowSnap.SnapDragged(
            dragged, new List<WindowRect>(), Screens, 250, 500, gapPx: 10);

        Assert.Equal(10, r.Y);
    }

    [Fact]
    public void SnapDragged_LeftEdgeFlush()
    {
        var dragged = new WindowRect(3, 100, 300, 200);

        var r = WindowSnap.SnapDragged(dragged, new List<WindowRect>(), Screens, 153, 200);

        Assert.Equal(0, r.X);
        Assert.Equal(300, r.W);
    }

    // ==================== RESIZE SNAP ====================

    [Fact]
    public void SnapResize_RightEdgeOntoNeighbourLeft_LeavesTheGap()
    {
        var resized = new WindowRect(100, 100, 400, 300);
        var neighbour = new WindowRect(520, 100, 100, 100);

        // Right edge 500 is 20px from the neighbour's left edge (520): snaps to
        // 520 - 5 = 515, so the rect becomes (100, 100, 415, 300).
        var r = WindowSnap.SnapResize(resized, Rects(neighbour), Screens,
            ResizeAxis.Max, ResizeAxis.Center);

        Assert.Equal(515, r.X + r.W);
        Assert.Equal(100, r.X);
    }

    [Fact]
    public void SnapResize_LeftEdgeOntoNeighbourRight_LeavesTheGap()
    {
        var resized = new WindowRect(270, 100, 400, 300);
        var neighbour = new WindowRect(100, 100, 150, 100);

        // Left edge 270 is 15px from the neighbour's right edge (250) + gap:
        // snaps to 250 + 5 = 255 → width grows, right edge stays.
        var r = WindowSnap.SnapResize(resized, Rects(neighbour), Screens,
            ResizeAxis.Min, ResizeAxis.Center);

        Assert.Equal(255, r.X);
        Assert.Equal(670, r.X + r.W);
    }

    [Fact]
    public void SnapResize_EdgeOntoMonitorEdge_IsFlush()
    {
        var resized = new WindowRect(100, 100, 400, 300);

        // Right edge 500 is far from the monitor's right edge (1920) — no snap.
        var far = WindowSnap.SnapResize(resized, new List<WindowRect>(), Screens,
            ResizeAxis.Max, ResizeAxis.Center);
        Assert.Equal(500, far.X + far.W);

        // Right edge at 1915 is within the 20px threshold of 1920: flush.
        var near = new WindowRect(1515, 100, 400, 300);
        var snapped = WindowSnap.SnapResize(near, new List<WindowRect>(), Screens,
            ResizeAxis.Max, ResizeAxis.Center);
        Assert.Equal(1920, snapped.X + snapped.W);
    }

    [Fact]
    public void SnapResize_CentreAxis_NeverSnaps()
    {
        var resized = new WindowRect(100, 100, 400, 300);
        var neighbour = new WindowRect(505, 100, 100, 100);

        var r = WindowSnap.SnapResize(resized, Rects(neighbour), Screens,
            ResizeAxis.Center, ResizeAxis.Center);

        Assert.Equal(resized, r);
    }

    [Fact]
    public void SnapResize_NoSnapWhenPerpendicularRangesDoNotOverlap()
    {
        var resized = new WindowRect(100, 100, 400, 300);
        // Neighbour's left edge (505) is exactly on the resized right edge
        // (500) ± gap, but it sits far below: the snap must not fire.
        var neighbour = new WindowRect(505, 900, 100, 100);

        var r = WindowSnap.SnapResize(resized, Rects(neighbour), Screens,
            ResizeAxis.Max, ResizeAxis.Center);

        Assert.Equal(500, r.X + r.W);
    }

    [Fact]
    public void SnapResize_TopEdgeOntoNeighbourBottom_LeavesTheGap()
    {
        var resized = new WindowRect(100, 270, 400, 300);
        var neighbour = new WindowRect(100, 100, 100, 150);

        // Top edge 270 is 15px from the neighbour's bottom (250) + gap:
        // snaps to 250 + 5 = 255.
        var r = WindowSnap.SnapResize(resized, Rects(neighbour), Screens,
            ResizeAxis.Center, ResizeAxis.Min);

        Assert.Equal(255, r.Y);
        Assert.Equal(570, r.Y + r.H);
    }

    [Fact]
    public void SnapResize_TopEdgeOntoMonitor_LeavesTheGap()
    {
        var resized = new WindowRect(100, 15, 400, 300);

        var r = WindowSnap.SnapResize(resized, new List<WindowRect>(), Screens,
            ResizeAxis.Center, ResizeAxis.Min);

        Assert.Equal(WindowSnap.GapPx, r.Y);
        Assert.Equal(315, r.Y + r.H);
    }

    [Fact]
    public void SnapResize_MinimumSize_DoesNotPullMovingEdgeBack()
    {
        var resized = new WindowRect(300, 100, Canvas.MinWindowWidth, 300);
        var neighbour = new WindowRect(135, 100, 150, 100);

        var r = WindowSnap.SnapResize(resized, Rects(neighbour), Screens,
            ResizeAxis.Min, ResizeAxis.Center);

        Assert.Equal(resized, r);
    }

    [Fact]
    public void SnapResize_MinimumSize_DoesNotPullTopEdgeBack()
    {
        var resized = new WindowRect(100, 300, 400, Canvas.MinWindowHeight);
        var neighbour = new WindowRect(100, 135, 100, 150);

        var r = WindowSnap.SnapResize(resized, Rects(neighbour), Screens,
            ResizeAxis.Center, ResizeAxis.Min);

        Assert.Equal(resized, r);
    }

    // ============ RESIZE MAGNET: ruler alignment + size matching ============

    [Fact]
    public void SnapResize_RightEdgeFlushOntoNeighbourRight_StraightensTheRow()
    {
        var resized = new WindowRect(0, 100, 400, 300);
        // The neighbour's right edge sits 5px right of the dragged edge (400).
        var neighbour = new WindowRect(35, 100, 370, 100);

        var snap = WindowSnap.SnapResizeWithGuides(resized, Rects(neighbour), Screens,
            ResizeAxis.Max, ResizeAxis.Center);

        Assert.Equal(405, snap.Rect.X + snap.Rect.W);
        var guide = Assert.Single(snap.Guides);
        Assert.True(guide.IsVertical);
        Assert.Equal(405, guide.Position);
    }

    [Fact]
    public void SnapResize_BottomEdgeFlushOntoNeighbourBottom_MatchesHeight()
    {
        var resized = new WindowRect(100, 100, 400, 300);       // bottom 400
        var neighbour = new WindowRect(150, 150, 200, 235);     // bottom 385, 15px away

        var snap = WindowSnap.SnapResizeWithGuides(resized, Rects(neighbour), Screens,
            ResizeAxis.Center, ResizeAxis.Max);

        Assert.Equal(385, snap.Rect.Y + snap.Rect.H);
        var guide = Assert.Single(snap.Guides);
        Assert.False(guide.IsVertical);
        Assert.Equal(385, guide.Position);
    }

    [Fact]
    public void SnapResize_RightEdge_SizeMagnet_MatchesNeighbourWidth()
    {
        var resized = new WindowRect(100, 100, 210, 300);       // W=210, right edge 310
        var neighbour = new WindowRect(800, 120, 225, 100);    // W=225: size distance 15

        var snap = WindowSnap.SnapResizeWithGuides(resized, Rects(neighbour), Screens,
            ResizeAxis.Max, ResizeAxis.Center);

        // The width clicks to the neighbour's 225: the right edge lands at 325.
        Assert.Equal(225, snap.Rect.W);
        Assert.Equal(325, snap.Rect.X + snap.Rect.W);
        var guide = Assert.Single(snap.Guides);
        Assert.Equal(325, guide.Position);
    }

    [Fact]
    public void SnapResize_LeftEdge_SizeMagnet_KeepsTheFixedRightEdge()
    {
        var resized = new WindowRect(300, 100, 250, 300);      // W=250, right edge 550
        var neighbour = new WindowRect(800, 120, 225, 100);    // W=225: size distance 25 > 20

        var snap = WindowSnap.SnapResizeWithGuides(resized, Rects(neighbour), Screens,
            ResizeAxis.Min, ResizeAxis.Center);

        Assert.Equal(resized, snap.Rect);
        Assert.Empty(snap.Guides);
    }

    [Fact]
    public void SnapResize_SizeMagnet_RequiresPerpendicularOverlap()
    {
        var resized = new WindowRect(100, 100, 210, 300);
        // Close width, but the neighbour sits far below: no vertical overlap.
        var neighbour = new WindowRect(800, 900, 225, 100);

        var snap = WindowSnap.SnapResizeWithGuides(resized, Rects(neighbour), Screens,
            ResizeAxis.Max, ResizeAxis.Center);

        Assert.Equal(resized, snap.Rect);
        Assert.Empty(snap.Guides);
    }

    [Fact]
    public void SnapResize_CornerDrag_ProducesOneGuidePerSnappedAxis()
    {
        var resized = new WindowRect(100, 100, 210, 300);   // right 310, bottom 400
        var rightN = new WindowRect(245, 100, 70, 100);     // right edge 315: flush distance 5
        var bottomN = new WindowRect(100, 330, 100, 60);    // bottom edge 390: flush distance 10

        var snap = WindowSnap.SnapResizeWithGuides(resized, Rects(rightN, bottomN), Screens,
            ResizeAxis.Max, ResizeAxis.Max);

        Assert.Equal(315, snap.Rect.X + snap.Rect.W);
        Assert.Equal(390, snap.Rect.Y + snap.Rect.H);
        Assert.Equal(2, snap.Guides.Count);
        Assert.Contains(snap.Guides, g => g.IsVertical && g.Position == 315);
        Assert.Contains(snap.Guides, g => !g.IsVertical && g.Position == 390);
    }
}