using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class SpatialNavigationTests
{
    private static readonly NavTarget Origin = new((IntPtr)1, null, -5, -5, 10, 10, false);

    private static NavTarget At(int id, double centerX, double centerY, bool isAnchor = false) =>
        new(isAnchor ? IntPtr.Zero : (IntPtr)id,
            isAnchor ? $"anchor-{id}" : null,
            centerX - 5, centerY - 5, 10, 10, isAnchor);

    [Theory]
    [InlineData(1, 20, 0, 2)]
    [InlineData(0, -20, 0, 2)]
    [InlineData(2, 0, -20, 2)]
    [InlineData(3, 0, 20, 2)]
    public void FindNextInDirection_SupportsAllFourDirections(
        int direction, double x, double y, int id)
    {
        var target = At(id, x, y);

        Assert.Equal(target,
            SpatialNavigation.FindNextInDirection(Origin, new[] { target }, (NavDirection)direction));
    }

    [Fact]
    public void FindNextInDirection_IncludesDiagonalTargetsInsideTheCone()
    {
        var diagonal = At(2, 20, 25);

        Assert.Equal(diagonal, SpatialNavigation.FindNextInDirection(Origin, new[] { diagonal }, NavDirection.Right));
    }

    [Fact]
    public void FindNextInDirection_PrefersAlignedWindowOverCloserDiagonal()
    {
        var aligned = At(2, 100, 0);
        var diagonal = At(3, 55, 45);

        Assert.Equal(aligned,
            SpatialNavigation.FindNextInDirection(Origin, new[] { diagonal, aligned }, NavDirection.Right));
    }

    [Fact]
    public void FindNextInDirection_SkipsMinimizedPinnedAndWidgets()
    {
        var minimized = At(2, 10, 0) with { IsMinimized = true };
        var pinned = At(3, 20, 0) with { PinnedToScreen = true };
        var fixedWidget = At(4, 30, 0) with { WidgetMode = WidgetMode.Fixed };
        var movableWidget = At(5, 40, 0) with { WidgetMode = WidgetMode.Movable };
        var excluded = At(6, 50, 0) with { ExcludedFromNavigation = true };
        var eligible = At(7, 60, 0);

        Assert.Equal(eligible,
            SpatialNavigation.FindNextInDirection(Origin,
                new[] { minimized, pinned, fixedWidget, movableWidget, excluded, eligible },
                NavDirection.Right));
    }

    [Fact]
    public void FindNextInDirection_CanSelectAnchor()
    {
        var anchor = At(2, 20, 0, isAnchor: true);

        Assert.Equal(anchor, SpatialNavigation.FindNextInDirection(Origin, new[] { anchor }, NavDirection.Right));
    }

    [Fact]
    public void FindNextInDirection_FallsBackToForwardHalfPlaneWhenConeIsEmpty()
    {
        var outsideCone = At(2, 10, 100);

        Assert.Equal(outsideCone,
            SpatialNavigation.FindNextInDirection(Origin, new[] { outsideCone }, NavDirection.Right));
    }

    [Fact]
    public void FindNextInDirection_SkipsOriginAndReturnsNullWhenNoCandidateIsForward()
    {
        var behind = At(2, -10, 0);

        Assert.Null(SpatialNavigation.FindNextInDirection(Origin, new[] { Origin, behind }, NavDirection.Right));
    }
}
