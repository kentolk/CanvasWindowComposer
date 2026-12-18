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

        var r = WindowSnap.SnapDragged(dragged, Rects(neighbour), Screens);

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

        var r = WindowSnap.SnapDragged(dragged, Rects(neighbour), Screens);

        Assert.Equal(dragged, r);
    }

    [Fact]
    public void SnapDragged_TwoNeighbours_SnapsBothEdges()
    {
        var dragged = new WindowRect(502, 100, 100, 100);
        var left = new WindowRect(100, 100, 395, 100);
        var right = new WindowRect(605, 100, 100, 100);

        var r = WindowSnap.SnapDragged(dragged, Rects(left, right), Screens);

        Assert.Equal(500, r.X);
        Assert.Equal(100, r.W);
    }

    [Fact]
    public void SnapDragged_TopEdgePoke_MaximizesToTheWorkingArea()
    {
        var dragged = new WindowRect(100, 5, 300, 200);

        var r = WindowSnap.SnapDragged(dragged, new List<WindowRect>(), Screens);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), r);
    }

    [Fact]
    public void SnapDragged_LeftEdgeFlush()
    {
        var dragged = new WindowRect(3, 100, 300, 200);

        var r = WindowSnap.SnapDragged(dragged, new List<WindowRect>(), Screens);

        Assert.Equal(0, r.X);
        Assert.Equal(300, r.W);
    }
}