using System;
using System.Collections.Generic;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class WindowPlacementSolverTests
{
    private static readonly (int x, int y, int w, int h) Primary = (0, 0, 1920, 1080);

    // ==================== PlaceAuto ====================

    [Fact]
    public void PlaceAuto_EmptyOccupied_ClampsIntoMonitor()
    {
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(5000, 5000, 400, 300), Primary, Array.Empty<WindowRect>());

        Assert.Equal(1520, result.X); // 1920 - 400
        Assert.Equal(780, result.Y); // 1080 - 300
    }

    [Fact]
    public void PlaceAuto_PlacesRightOfNearest_WithDefaultGap()
    {
        var occupied = new[] { new WindowRect(100, 100, 400, 300) };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 400, 300), Primary, occupied);

        Assert.Equal(505, result.X); // 100 + 400 + 5
        Assert.Equal(100, result.Y);
    }

    [Fact]
    public void PlaceAuto_HonoursCustomGap()
    {
        var occupied = new[] { new WindowRect(100, 100, 400, 300) };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 400, 300), Primary, occupied, gap: 0);

        Assert.Equal(500, result.X);
    }

    [Fact]
    public void PlaceAuto_NegativeGap_TreatedAsZero()
    {
        var occupied = new[] { new WindowRect(100, 100, 400, 300) };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 400, 300), Primary, occupied, gap: -50);

        Assert.Equal(500, result.X);
    }

    [Fact]
    public void PlaceAuto_FallsToBelow_WhenRightSideIsBlocked()
    {
        // Nearest window sits against the monitor's right edge: the right
        // candidate clamps back onto it, so placement falls through to below.
        var occupied = new[] { new WindowRect(1500, 100, 400, 300) };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 400, 300), Primary, occupied);

        Assert.Equal(1500, result.X);
        Assert.Equal(405, result.Y); // 100 + 300 + 5
    }

    [Fact]
    public void PlaceAuto_PicksNearestOfSeveralOccupied()
    {
        var occupied = new[]
        {
            new WindowRect(1400, 100, 400, 300), // far
            new WindowRect(500, 100, 400, 300),  // nearest to a window at (0,0)
        };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 400, 300), Primary, occupied);

        Assert.Equal(905, result.X); // 500 + 400 + 5
        Assert.Equal(100, result.Y);
    }

    [Fact]
    public void PlaceAuto_AvoidsOverlap_WhenCandidateWouldCoverOccupied()
    {
        // Two stacked windows fill the left column; a new window must not land
        // on top of either.
        var occupied = new[]
        {
            new WindowRect(0, 0, 400, 300),
            new WindowRect(0, 312, 400, 300),
        };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 400, 300), Primary, occupied);

        Assert.True(result.X >= 405 || result.Y >= 610,
            $"expected overlap-free placement, got ({result.X},{result.Y})");
        bool overlaps = occupied.Any(r =>
            result.X < r.X + r.W && result.X + result.W > r.X &&
            result.Y < r.Y + r.H && result.Y + result.H > r.Y);
        Assert.False(overlaps);
    }

    [Fact]
    public void PlaceAuto_NegativeMonitorCoordinates_Work()
    {
        var monitor = (-1920, 0, 1920, 1080);
        var occupied = new[] { new WindowRect(-1800, 100, 400, 300) };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(-1920, 0, 400, 300), monitor, occupied);

        Assert.Equal(-1395, result.X); // -1800 + 400 + 5
        Assert.Equal(100, result.Y);
    }

    [Fact]
    public void PlaceAuto_IgnoresOccupiedOnOtherMonitors()
    {
        var occupied = new[] { new WindowRect(2000, 100, 400, 300) }; // monitor 1
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 400, 300), Primary, occupied);

        // No obstacle on the primary monitor: clamped into it, not pushed around.
        Assert.Equal(0, result.X);
        Assert.Equal(0, result.Y);
    }

    [Fact]
    public void PlaceAuto_FullMonitor_StaysWithinMonitorBounds()
    {
        var small = (0, 0, 800, 600);
        var occupied = new[]
        {
            new WindowRect(0, 0, 400, 300),
            new WindowRect(400, 0, 400, 300),
            new WindowRect(0, 300, 400, 300),
            new WindowRect(400, 300, 400, 300),
        };
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(0, 0, 200, 150), small, occupied);

        // Degenerate fallback: no clean slot exists, but the result must stay
        // inside the monitor and keep its size.
        Assert.InRange(result.X, 0, 800 - 200);
        Assert.InRange(result.Y, 0, 600 - 150);
        Assert.Equal(200, result.W);
        Assert.Equal(150, result.H);
    }

    [Fact]
    public void PlaceAuto_DegenerateMonitor_ReturnsInput()
    {
        var result = WindowPlacementSolver.PlaceAuto(
            new WindowRect(10, 10, 100, 100), (0, 0, 0, 0), Array.Empty<WindowRect>());

        Assert.Equal(10, result.X);
        Assert.Equal(10, result.Y);
    }

    // ==================== ResolveSize ====================

    [Fact]
    public void ResolveSize_ParsesWxH()
    {
        Assert.Equal((800, 600), WindowPlacementSolver.ResolveSize("800x600", 1, 1));
        Assert.Equal((800, 600), WindowPlacementSolver.ResolveSize("800*600", 1, 1));
        Assert.Equal((800, 600), WindowPlacementSolver.ResolveSize("  800X600 ", 1, 1));
    }

    [Fact]
    public void ResolveSize_FallsBackOnNullEmptyOrMalformed()
    {
        Assert.Equal((400, 300), WindowPlacementSolver.ResolveSize(null, 400, 300));
        Assert.Equal((400, 300), WindowPlacementSolver.ResolveSize("", 400, 300));
        Assert.Equal((400, 300), WindowPlacementSolver.ResolveSize("banana", 400, 300));
        Assert.Equal((400, 300), WindowPlacementSolver.ResolveSize("800", 400, 300));
        Assert.Equal((400, 300), WindowPlacementSolver.ResolveSize("0x600", 400, 300));
        Assert.Equal((400, 300), WindowPlacementSolver.ResolveSize("-1x-1", 400, 300));
    }

    // ==================== ResolvePosition ====================

    [Fact]
    public void ResolvePosition_ResolvesNamedAnchors()
    {
        var monitor = (0, 0, 1920, 1080);
        var size = (400, 300);

        Assert.Equal((0, 0), WindowPlacementSolver.ResolvePosition("top-left", monitor, size, 99, 99));
        Assert.Equal((1520, 0), WindowPlacementSolver.ResolvePosition("top-right", monitor, size, 99, 99));
        Assert.Equal((0, 780), WindowPlacementSolver.ResolvePosition("bottom-left", monitor, size, 99, 99));
        Assert.Equal((1520, 780), WindowPlacementSolver.ResolvePosition("bottom-right", monitor, size, 99, 99));
        Assert.Equal((760, 390), WindowPlacementSolver.ResolvePosition("center", monitor, size, 99, 99));
        Assert.Equal((0, 390), WindowPlacementSolver.ResolvePosition("left", monitor, size, 99, 99));
        Assert.Equal((1520, 390), WindowPlacementSolver.ResolvePosition("right", monitor, size, 99, 99));
        Assert.Equal((760, 0), WindowPlacementSolver.ResolvePosition("top", monitor, size, 99, 99));
        Assert.Equal((760, 780), WindowPlacementSolver.ResolvePosition("bottom", monitor, size, 99, 99));
    }

    [Fact]
    public void ResolvePosition_IsCaseInsensitive()
    {
        var monitor = (0, 0, 1920, 1080);
        Assert.Equal((1520, 780), WindowPlacementSolver.ResolvePosition("BOTTOM-RIGHT", monitor, (400, 300), 0, 0));
    }

    [Fact]
    public void ResolvePosition_KeepsCurrentOnNullOrUnknown()
    {
        var monitor = (0, 0, 1920, 1080);
        Assert.Equal((42, 43), WindowPlacementSolver.ResolvePosition(null, monitor, (400, 300), 42, 43));
        Assert.Equal((42, 43), WindowPlacementSolver.ResolvePosition("banana", monitor, (400, 300), 42, 43));
    }

    // ==================== PlaceNextTo ====================

    [Fact]
    public void PlaceNextTo_PlacesRightOfGivenNearest_WithDefaultGap()
    {
        var nearest = new WindowRect(100, 100, 400, 300);
        var result = WindowPlacementSolver.PlaceNextTo(
            nearest, new WindowRect(0, 0, 400, 300), Primary, new[] { nearest });

        Assert.Equal(505, result.X); // 100 + 400 + 5
        Assert.Equal(100, result.Y);
    }

    [Fact]
    public void PlaceNextTo_UsesGivenNearest_NotTheClosestOccupied()
    {
        // The neighbour is given, not searched: a closer occupied rect must
        // not steal the slot from the one the caller pointed at.
        var result = WindowPlacementSolver.PlaceNextTo(
            new WindowRect(700, 700, 100, 100), new WindowRect(0, 0, 400, 300), Primary,
            new[] { new WindowRect(0, 0, 100, 100), new WindowRect(700, 700, 100, 100) });

        Assert.Equal(805, result.X); // 700 + 100 + 5 — right of the GIVEN nearest
        Assert.Equal(700, result.Y);
    }

    [Fact]
    public void PlaceNextTo_SkipsSlotsOverlappingAnyOccupied()
    {
        // Right slot collides with an unrelated window; below is free.
        var nearest = new WindowRect(100, 100, 400, 300);
        var result = WindowPlacementSolver.PlaceNextTo(
            nearest, new WindowRect(0, 0, 400, 300), Primary,
            new[] { nearest, new WindowRect(490, 120, 40, 40) });

        Assert.Equal(100, result.X);
        Assert.Equal(405, result.Y); // 100 + 300 + 5
    }

    [Fact]
    public void PlaceNextTo_FallsToBelow_WhenRightSlotClampsOntoNearest()
    {
        var nearest = new WindowRect(1500, 100, 400, 300);
        var result = WindowPlacementSolver.PlaceNextTo(
            nearest, new WindowRect(0, 0, 400, 300), Primary, new[] { nearest });

        Assert.Equal(1500, result.X);
        Assert.Equal(405, result.Y); // 100 + 300 + 5
    }

    [Fact]
    public void PlaceNextTo_NegativeGap_TreatedAsZero()
    {
        var nearest = new WindowRect(100, 100, 400, 300);
        var result = WindowPlacementSolver.PlaceNextTo(
            nearest, new WindowRect(0, 0, 400, 300), Primary, new[] { nearest }, gap: -50);

        Assert.Equal(500, result.X);
        Assert.Equal(100, result.Y);
    }

    // ==================== SelectMonitorIndex ====================

    [Fact]
    public void SelectMonitorIndex_ResolvesValidIndex()
    {
        Assert.Equal(0, WindowPlacementSolver.SelectMonitorIndex("0", 2));
        Assert.Equal(1, WindowPlacementSolver.SelectMonitorIndex("1", 2));
        Assert.Equal(1, WindowPlacementSolver.SelectMonitorIndex(" 1 ", 2));
    }

    [Fact]
    public void SelectMonitorIndex_RejectsInvalidSpecs()
    {
        Assert.Equal(-1, WindowPlacementSolver.SelectMonitorIndex(null, 2));
        Assert.Equal(-1, WindowPlacementSolver.SelectMonitorIndex("", 2));
        Assert.Equal(-1, WindowPlacementSolver.SelectMonitorIndex("abc", 2));
        Assert.Equal(-1, WindowPlacementSolver.SelectMonitorIndex("-1", 2));
        Assert.Equal(-1, WindowPlacementSolver.SelectMonitorIndex("5", 2));
        Assert.Equal(-1, WindowPlacementSolver.SelectMonitorIndex("0", 0));
    }

    // ==================== FindMonitorContaining ====================

    [Fact]
    public void FindMonitorContaining_LocatesMonitor()
    {
        var screens = new List<(int x, int y, int w, int h)>
        {
            (0, 0, 1920, 1080),
            (1920, 0, 1920, 1080),
        };

        Assert.Equal(0, WindowPlacementSolver.FindMonitorContaining(screens, 100, 100));
        Assert.Equal(1, WindowPlacementSolver.FindMonitorContaining(screens, 2000, 500));
        Assert.Equal(-1, WindowPlacementSolver.FindMonitorContaining(screens, 5000, 5000));
        Assert.Equal(-1, WindowPlacementSolver.FindMonitorContaining(Array.Empty<(int, int, int, int)>(), 0, 0));
    }
}