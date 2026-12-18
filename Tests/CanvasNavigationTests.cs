using System;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class CanvasNavigationTests
{
    [Fact]
    public void CenterOnWindow_CentersUsingPrimaryWorkingArea()
    {
        var canvas = new Canvas();
        var screens = new FakeScreens
        {
            // Deliberately different from the primary working area, so a
            // regression back to VirtualScreen shows up as a failure.
            Virtual = new ScreenRect(-1920, 0, 3840, 1080),
            PrimaryWa = new ScreenRect(0, 0, 1600, 900)
        };
        var world = new WorldRect { X = 4000, Y = 3000, W = 400, H = 300 };

        CanvasNavigation.CenterOnWindow(canvas, screens, world);

        // Camera lands so the window's centre sits at the middle of a 1600x900
        // viewport: 4000 + 200 - 800 = 3400, 3000 + 150 - 450 = 2700.
        Assert.Equal(3400, canvas.CamX);
        Assert.Equal(2700, canvas.CamY);
    }

    [Fact]
    public void CenterOnWindow_PutsWindowCentreAtViewportCentre()
    {
        var canvas = new Canvas();
        var screens = new FakeScreens { PrimaryWa = new ScreenRect(0, 0, 1920, 1040) };
        var world = new WorldRect { X = 5000, Y = -2000, W = 800, H = 600 };

        CanvasNavigation.CenterOnWindow(canvas, screens, world);

        var (sx, sy) = canvas.WorldToScreen(world.X + world.W / 2, world.Y + world.H / 2);
        Assert.Equal(960, sx);
        Assert.Equal(520, sy);
    }

    [Fact]
    public void CenterOnWindow_IsIndependentOfMonitorCount()
    {
        // Attaching a second monitor must not change where "jump to window"
        // lands — that was the VirtualScreen bug.
        static double CamFor(FakeScreens s)
        {
            var canvas = new Canvas();
            CanvasNavigation.CenterOnWindow(canvas, s, new WorldRect { X = 1000, Y = 0, W = 400, H = 300 });
            return canvas.CamX;
        }

        var single = new FakeScreens { Virtual = new ScreenRect(0, 0, 1920, 1080) };
        var dual = new FakeScreens { Virtual = new ScreenRect(-1920, 0, 3840, 1080) };

        Assert.Equal(CamFor(single), CamFor(dual));
    }

    // ==================== ScreenCoverage ====================

    [Fact]
    public void ScreenCoverage_WindowOffScreenEntirely_IsZero()
    {
        var screens = new FakeScreens();
        Assert.Equal(0, CanvasNavigation.ScreenCoverage(new WindowRect(5000, 5000, 400, 300), screens));
    }

    [Fact]
    public void ScreenCoverage_WindowFillingTheMonitor_IsOne()
    {
        var screens = new FakeScreens();
        Assert.Equal(1.0, CanvasNavigation.ScreenCoverage(new WindowRect(0, 0, 1920, 1080), screens), 6);
    }

    [Fact]
    public void ScreenCoverage_WindowLargerThanTheMonitor_ClampsAtOne()
    {
        var screens = new FakeScreens();
        Assert.Equal(1.0, CanvasNavigation.ScreenCoverage(new WindowRect(-500, -500, 4000, 3000), screens), 6);
    }

    [Fact]
    public void ScreenCoverage_MeasuresTheScreenNotTheWindow()
    {
        var screens = new FakeScreens();

        // Both are 40% visible as a fraction of themselves. Only one of them
        // fills the view, which is the distinction the old rule could not make.
        var sliver = new WindowRect(1808, 100, 400, 300);      // 112 of 400 wide
        var hangingOff = new WindowRect(-1152, 0, 1920, 1080); // 768 of 1920 wide

        Assert.True(CanvasNavigation.ScreenCoverage(sliver, screens) < 0.1);
        Assert.True(CanvasNavigation.ScreenCoverage(hangingOff, screens) > 0.35);
    }

    [Fact]
    public void ScreenCoverage_IsPerMonitorNotAcrossTheVirtualDesktop()
    {
        // Three monitors side by side. A window filling the middle one covers a
        // third of the desktop but all of a screen, and is plainly not a sliver.
        var screens = new FakeScreens
        {
            Bounds =
            {
                new ScreenRect(1920, 0, 1920, 1080),
                new ScreenRect(3840, 0, 1920, 1080),
            }
        };

        var onSecond = new WindowRect(1920, 0, 1920, 1080);
        Assert.Equal(1.0, CanvasNavigation.ScreenCoverage(onSecond, screens), 6);
    }

    [Fact]
    public void ScreenCoverage_DegenerateRect_IsZero()
    {
        var screens = new FakeScreens();
        Assert.Equal(0, CanvasNavigation.ScreenCoverage(new WindowRect(0, 0, 0, 0), screens));
    }

    private static readonly NavTarget SearchOrigin = new((IntPtr)1, null, -5, -5, 10, 10, false);

    private static NavTarget SearchTarget(int id, double centerX, double centerY, bool anchor = false) =>
        new(anchor ? IntPtr.Zero : (IntPtr)id, anchor ? $"anchor-{id}" : null,
            centerX - 5, centerY - 5, 10, 10, anchor);

    [Theory]
    [InlineData(1, 30, 0, 2)]
    [InlineData(0, -30, 0, 2)]
    [InlineData(2, 0, -30, 2)]
    [InlineData(3, 0, 30, 2)]
    public void FindNextInDirection_HandlesAllFourDirections(int direction, double x, double y, int id)
    {
        var target = SearchTarget(id, x, y);

        Assert.Equal(target, CanvasNavigation.FindNextInDirection(
            SearchOrigin, new[] { target }, (NavDirection)direction));
    }

    [Fact]
    public void FindNextInDirection_PrefersAlignedTargetInsideCone()
    {
        var aligned = SearchTarget(2, 100, 0);
        var diagonal = SearchTarget(3, 55, 45);

        Assert.Equal(aligned, CanvasNavigation.FindNextInDirection(
            SearchOrigin, new[] { diagonal, aligned }, NavDirection.Right));
    }

    [Fact]
    public void FindNextInDirection_FallsBackToForwardHalfPlaneWhenConeIsEmpty()
    {
        var outsideCone = SearchTarget(2, 20, 100);

        Assert.Equal(outsideCone, CanvasNavigation.FindNextInDirection(
            SearchOrigin, new[] { outsideCone }, NavDirection.Right));
    }

    [Fact]
    public void FindNextInDirection_SkipsMinimizedPinnedAndBothWidgetModes()
    {
        var candidates = new[]
        {
            SearchTarget(2, 20, 0) with { IsMinimized = true },
            SearchTarget(3, 30, 0) with { PinnedToScreen = true },
            SearchTarget(4, 40, 0) with { WidgetMode = WidgetMode.Fixed },
            SearchTarget(5, 50, 0) with { WidgetMode = WidgetMode.Movable },
            SearchTarget(6, 60, 0) with { ExcludedFromNavigation = true },
            SearchTarget(7, 70, 0)
        };

        Assert.Equal(candidates[^1], CanvasNavigation.FindNextInDirection(
            SearchOrigin, candidates, NavDirection.Right));
    }

    [Fact]
    public void FindNextTarget_CanReturnPersistentAnchor()
    {
        var screens = new FakeScreens { PrimaryWa = new ScreenRect(0, 0, 100, 100) };
        var canvas = new Canvas();
        var anchor = new CanvasAnchor("anchor", "Docs", 200, 50);

        var target = CanvasNavigation.FindNextTarget(
            canvas, screens, NavDirection.Right, anchors: new[] { anchor });

        Assert.True(target?.IsAnchor);
        Assert.Equal("anchor", target?.AnchorId);
    }

    [Fact]
    public void FindNextTarget_SkipsWidgetMetadataAndPinnedWindows()
    {
        var canvas = new Canvas();
        canvas.SetWindow((IntPtr)2, 2000, 100, 300, 300);
        canvas.SetWindow((IntPtr)3, 3000, 100, 300, 300);
        canvas.SetWindow((IntPtr)4, 4000, 100, 300, 300);
        canvas.SetWindow((IntPtr)5, 5000, 100, 300, 300);
        canvas.SetPinnedToScreen((IntPtr)4, true);
        var metadata = new TrackedWindowMetadata();
        metadata.Set((IntPtr)2, WidgetMode.Fixed);
        metadata.Set((IntPtr)3, WidgetMode.Movable);
        metadata.Set((IntPtr)5, WidgetMode.Fixed, excludeFromNavigation: true);
        var screens = new FakeScreens();

        var target = CanvasNavigation.FindNextTarget(canvas, screens, NavDirection.Right, metadata);

        Assert.Null(target);
    }

    [Fact]
    public void FindNextInDirection_EmptyOrOnlyBehindTargets_ReturnsNull()
    {
        Assert.Null(CanvasNavigation.FindNextInDirection(
            SearchOrigin, Array.Empty<NavTarget>(), NavDirection.Right));
        Assert.Null(CanvasNavigation.FindNextInDirection(
            SearchOrigin, new[] { SearchTarget(2, -30, 0) }, NavDirection.Right));
    }
}
