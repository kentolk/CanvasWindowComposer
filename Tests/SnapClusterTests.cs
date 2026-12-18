using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class SnapClusterTests
{
    [Fact]
    public void FindCluster_SingleWindowReturnsRoot()
    {
        var cluster = SnapCluster.FindCluster(
            new[] { Window(1, 0, 0, 100, 100) },
            (IntPtr)1);

        Assert.Equal(new[] { (IntPtr)1 }, cluster);
    }

    [Fact]
    public void FindCluster_FindsPairSeparatedByDefaultGap()
    {
        var cluster = SnapCluster.FindCluster(
            new[] { Window(1, 0, 0, 100, 100), Window(2, 105, 0, 100, 100) },
            (IntPtr)1);

        Assert.Equal(2, cluster.Count);
        Assert.Contains((IntPtr)2, cluster);
    }

    [Fact]
    public void FindCluster_FollowsLShapeAndRejectsDiagonalOnlyNeighbor()
    {
        var cluster = SnapCluster.FindCluster(
            new[]
            {
                Window(1, 0, 0, 100, 100),
                Window(2, 105, 0, 100, 100),
                Window(3, 0, 105, 100, 100),
                Window(4, 105, 105, 100, 100),
                Window(5, 210, 210, 100, 100)
            },
            (IntPtr)1);

        Assert.Equal(4, cluster.Count);
        Assert.DoesNotContain((IntPtr)5, cluster);
    }

    [Fact]
    public void FindCluster_DoesNotIncludeDisjointIsland()
    {
        var cluster = SnapCluster.FindCluster(
            new[]
            {
                Window(1, 0, 0, 100, 100),
                Window(2, 105, 0, 100, 100),
                Window(3, 500, 500, 100, 100)
            },
            (IntPtr)1);

        Assert.Equal(2, cluster.Count);
        Assert.DoesNotContain((IntPtr)3, cluster);
    }

    [Fact]
    public void FindCluster_UsesGapEpsilonAndRequiresPositivePerpendicularOverlap()
    {
        var cluster = SnapCluster.FindCluster(
            new[]
            {
                Window(1, 0, 0, 100, 100),
                Window(2, 109, 0, 100, 100),
                Window(3, 110, 0, 100, 100),
                Window(4, 105, 100, 100, 100)
            },
            (IntPtr)1);

        Assert.Contains((IntPtr)2, cluster);
        Assert.DoesNotContain((IntPtr)3, cluster);
        Assert.DoesNotContain((IntPtr)4, cluster);
    }

    [Fact]
    public void FindCluster_SkipsMinimizedPinnedAndFixedWindowsButKeepsMovableWidgets()
    {
        var cluster = SnapCluster.FindCluster(
            new[]
            {
                Window(1, 0, 0, 100, 100),
                Window(2, 105, 0, 100, 100, state: WindowState.Minimized),
                Window(3, 0, 105, 100, 100, pinned: true),
                Window(4, 105, 105, 100, 100, widget: WidgetMode.Fixed),
                Window(5, 0, -105, 100, 100, widget: WidgetMode.Movable)
            },
            (IntPtr)1);

        Assert.Equal(2, cluster.Count);
        Assert.Contains((IntPtr)1, cluster);
        Assert.Contains((IntPtr)5, cluster);
    }

    [Fact]
    public void ComputeSnap_SnapsXToNeighborGapAndReturnsVerticalGuide()
    {
        var result = SnapCluster.ComputeSnap(
            new WindowRect(85, 10, 100, 100),
            new[] { (IntPtr)1 },
            new[] { Window(2, 200, 10, 100, 100) });

        Assert.Equal(new WindowRect(95, 10, 100, 100), result.Rect);
        var guide = result.Guides.First(g => g.IsVertical);
        Assert.Equal(197.5, guide.Position);
    }

    [Fact]
    public void ComputeSnap_SnapsYAndCanAlignEdgesAndCenters()
    {
        var yResult = SnapCluster.ComputeSnap(
            new WindowRect(10, 85, 100, 100),
            new[] { (IntPtr)1 },
            new[] { Window(2, 10, 200, 100, 100) });
        Assert.Equal(95, yResult.Rect.Y);
        Assert.Contains(yResult.Guides, guide => !guide.IsVertical);

        var aligned = SnapCluster.ComputeSnap(
            new WindowRect(200, 10, 100, 100),
            new[] { (IntPtr)1 },
            new[] { Window(2, 200, 10, 100, 100) });
        Assert.Equal(200, aligned.Rect.X);
        Assert.Contains(aligned.Guides, guide => guide.IsVertical && guide.Position == 200);

        var centered = SnapCluster.ComputeSnap(
            new WindowRect(222, 10, 20, 100),
            new[] { (IntPtr)1 },
            new[] { Window(2, 200, 10, 100, 100) });
        Assert.Equal(240, centered.Rect.X);
        Assert.Contains(centered.Guides, guide => guide.IsVertical && guide.Position == 250);
    }

    [Fact]
    public void ResizeClusterProportional_ClampsRootAndPreservesMinimumGap()
    {
        var resized = SnapCluster.ResizeClusterProportional(
            new Dictionary<IntPtr, WindowRect>
            {
                [(IntPtr)1] = new WindowRect(0, 0, 100, 100),
                [(IntPtr)2] = new WindowRect(105, 0, 100, 100)
            },
            (IntPtr)1,
            newW: 50,
            newH: 20,
            gap: 5,
            minW: 60,
            minH: 30);

        Assert.Equal(new WindowRect(0, 0, 60, 30), resized[(IntPtr)1]);
        Assert.Equal(65, resized[(IntPtr)2].X);
        Assert.Equal(60, resized[(IntPtr)2].W);
    }

    [Fact]
    public void ComputeSnap_HandlesNegativeCoordinates()
    {
        var result = SnapCluster.ComputeSnap(
            new WindowRect(-115, -20, 100, 100),
            new[] { (IntPtr)1 },
            new[] { Window(2, -10, -20, 100, 100) });

        Assert.Equal(-115, result.Rect.X);
        Assert.Contains(result.Guides, guide => guide.IsVertical && guide.Position == -12.5);
    }

    [Fact]
    public void FindNextSnapStop_PreservesPerpendicularPositionAndUsesNearestWindow()
    {
        var stop = SnapCluster.FindNextSnapStop(
            new[]
            {
                Window(1, 0, 0, 100, 100),
                Window(2, 300, 0, 100, 100),
                Window(3, 150, 500, 100, 100)
            },
            (IntPtr)1,
            NavDirection.Right);

        Assert.Equal(new WindowRect(195, 0, 100, 100), stop);
    }

    private static ClusterWindow Window(
        int hWnd,
        int x,
        int y,
        int w,
        int h,
        WindowState state = WindowState.Normal,
        bool pinned = false,
        WidgetMode widget = WidgetMode.None) =>
        new((IntPtr)hWnd, new WindowRect(x, y, w, h), state, pinned, widget);
}
