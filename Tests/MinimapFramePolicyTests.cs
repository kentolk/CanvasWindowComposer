using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class MinimapFramePolicyTests
{
    private static (double x, double y, double w, double h) Viewport => (0, 0, 1920, 1080);

    [Fact]
    public void ParkedFarWindow_DoesNotBlowUpTheFrame()
    {
        // The shade parks windows 100k world px below: fitting them made the
        // whole map a postage stamp (the user's screenshot).
        var windows = new List<(double x, double y, double w, double h)>
        {
            (100, 100, 200, 200),
            (0, -100_000, 400, 300),
        };

        var e = MinimapFramePolicy.NearExtents(Viewport, windows, MinimapFramePolicy.NearMarginWorldPx);

        Assert.Equal((0d, 0d, 1920d, 1080d), e);
    }

    [Fact]
    public void WindowWithinMargin_ExtendsTheFrame()
    {
        var windows = new List<(double x, double y, double w, double h)>
        {
            (1000, 5000, 200, 200),
        };

        var e = MinimapFramePolicy.NearExtents(Viewport, windows, MinimapFramePolicy.NearMarginWorldPx);

        Assert.Equal(5200d, e.maxY);
    }

    [Fact]
    public void WindowBeyondMargin_IsLeftOutOfTheFrame()
    {
        var windows = new List<(double x, double y, double w, double h)>
        {
            (0, 6100, 200, 200),
        };

        var e = MinimapFramePolicy.NearExtents(Viewport, windows, MinimapFramePolicy.NearMarginWorldPx);

        Assert.Equal(1080d, e.maxY);
    }

    [Fact]
    public void NoWindows_FrameIsTheViewport()
    {
        var e = MinimapFramePolicy.NearExtents(Viewport,
            new List<(double x, double y, double w, double h)>(), 5000);

        Assert.Equal((0d, 0d, 1920d, 1080d), e);
    }

    [Fact]
    public void WithZones_UnionsZoneRectsIntoTheFrame()
    {
        var extents = MinimapFramePolicy.NearExtents(Viewport,
            new List<(double x, double y, double w, double h)>(), 5000);
        var zones = new List<(double x, double y, double w, double h)>
        {
            (0, -2000, 3840, 5000),
            (10000, 0, 1920, 1080),
        };

        var e = MinimapFramePolicy.WithZones(extents, zones);

        Assert.Equal((0d, -2000d, 11920d, 3000d), e);
    }
}