using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure overlay marker projection (step 8.1): the shader's mapping
/// <c>screenPos = (world - cam) * zoom - passOff</c> applied to monitor
/// outlines (multi-monitor, negative coordinates), bookmark pins (slot order,
/// X/Y only) and the Home crosshair.
/// </summary>
public class OverlayMarkerProjectorTests
{
    private static MarkerCamera Identity() => new(0, 0, 1, 0, 0);

    // ==================== Project ====================

    [Fact]
    public void Project_IdentityCameraIsUnchanged()
    {
        var (x, y) = OverlayMarkerProjector.Project(Identity(), 100, 50);
        Assert.Equal(100, x);
        Assert.Equal(50, y);
    }

    [Fact]
    public void Project_ScalesWithZoomAndShiftsByCameraAndPassOff()
    {
        var camera = new MarkerCamera(100, 50, 2, 10, 20);
        var (x, y) = OverlayMarkerProjector.Project(camera, 200, 100);
        Assert.Equal((200 - 100) * 2 - 10, x);
        Assert.Equal((100 - 50) * 2 - 20, y);
    }

    // ==================== monitor outlines ====================

    [Fact]
    public void MonitorOutlines_ProjectsAllScreensInOrder()
    {
        var screens = new List<ScreenRect>
        {
            new(0, 0, 1920, 1080),
            new(-1920, 0, 1280, 1024)
        };

        var outlines = OverlayMarkerProjector.MonitorOutlines(Identity(), screens);

        Assert.Equal(2, outlines.Length);
        Assert.Equal(new MarkerRect(0, 0, 1920, 1080), outlines[0]);
        // The left monitor keeps its negative virtual-screen coordinates.
        Assert.Equal(new MarkerRect(-1920, 0, -640, 1024), outlines[1]);
    }

    [Fact]
    public void MonitorOutlines_NegativeCoordsScaleWithZoom()
    {
        var screens = new List<ScreenRect> { new(-1000, -500, 1000, 500) };
        var camera = new MarkerCamera(0, 0, 0.5, 0, 0);

        var outlines = OverlayMarkerProjector.MonitorOutlines(camera, screens);

        Assert.Equal(new MarkerRect(-500, -250, 0, 0), outlines[0]);
    }

    [Fact]
    public void MonitorOutlines_SubtractsPassOff()
    {
        var screens = new List<ScreenRect> { new(0, 0, 1920, 1080) };
        var camera = new MarkerCamera(0, 0, 1, 1920, 0);

        var outlines = OverlayMarkerProjector.MonitorOutlines(camera, screens);

        Assert.Equal(new MarkerRect(-1920, 0, 0, 1080), outlines[0]);
    }

    [Fact]
    public void MonitorOutlines_EmptyScreensReturnEmpty()
    {
        var outlines = OverlayMarkerProjector.MonitorOutlines(
            Identity(), System.Array.Empty<ScreenRect>());
        Assert.Empty(outlines);
    }

    // ==================== bookmark pins ====================

    [Fact]
    public void BookmarkPins_SortsBySlotKeyNotEnumerationOrder()
    {
        var bookmarks = new Dictionary<string, CameraPoint>
        {
            ["3"] = new("three", 300, 30, 1),
            ["1"] = new("one", 100, 10, 1),
            ["2"] = new("two", 200, 20, 1)
        };

        var pins = OverlayMarkerProjector.BookmarkPins(Identity(), bookmarks);

        Assert.Equal(3, pins.Length);
        Assert.Equal(new MarkerPoint(100, 10), pins[0]);
        Assert.Equal(new MarkerPoint(200, 20), pins[1]);
        Assert.Equal(new MarkerPoint(300, 30), pins[2]);
    }

    [Fact]
    public void BookmarkPins_UsesXyOnlyAndIgnoresStoredZoom()
    {
        var bookmarks = new Dictionary<string, CameraPoint>
        {
            ["1"] = new("zoomed", 640, 360, 2.5)
        };

        var pins = OverlayMarkerProjector.BookmarkPins(Identity(), bookmarks);

        Assert.Equal(new MarkerPoint(640, 360), pins[0]);
    }

    [Fact]
    public void BookmarkPins_ProjectionAppliesCameraZoomAndPassOff()
    {
        var bookmarks = new Dictionary<string, CameraPoint>
        {
            ["1"] = new("one", 1000, 800, 1)
        };
        var camera = new MarkerCamera(500, 400, 2, 100, 100);

        var pins = OverlayMarkerProjector.BookmarkPins(camera, bookmarks);

        Assert.Equal(new MarkerPoint((1000 - 500) * 2 - 100, (800 - 400) * 2 - 100), pins[0]);
    }

    [Fact]
    public void BookmarkPins_NonNumericKeySortsLast()
    {
        var bookmarks = new Dictionary<string, CameraPoint>
        {
            ["abc"] = new("odd", 700, 70, 1),
            ["1"] = new("one", 100, 10, 1)
        };

        var pins = OverlayMarkerProjector.BookmarkPins(Identity(), bookmarks);

        Assert.Equal(new MarkerPoint(100, 10), pins[0]);
        Assert.Equal(new MarkerPoint(700, 70), pins[1]);
    }

    [Fact]
    public void BookmarkPins_EmptyReturnsEmpty()
    {
        var pins = OverlayMarkerProjector.BookmarkPins(
            Identity(), new Dictionary<string, CameraPoint>());
        Assert.Empty(pins);
    }

    // ==================== Home ====================

    [Fact]
    public void ProjectHome_ProjectsPointUnderCamera()
    {
        var home = new CameraPoint("Home", 1000, 800, 1);

        Assert.Equal(new MarkerPoint(500, 400),
            OverlayMarkerProjector.ProjectHome(new MarkerCamera(500, 400, 1, 0, 0), home));
        Assert.Equal(new MarkerPoint(900, 700),
            OverlayMarkerProjector.ProjectHome(new MarkerCamera(500, 400, 2, 100, 100), home));
    }
}