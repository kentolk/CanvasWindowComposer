using System;
using System.Collections.Generic;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure geometry for the step-18 DWM portals: aspect-fit sizing, the default
/// bottom-right placement with the 5px gap, crop conversion into the
/// source-window coordinate space, corner snapping (including negative
/// monitor coordinates) and dead-HWND pruning.
/// </summary>
public class PortalLayoutTests
{
    // ==================== FitAspect: proportions ====================

    [Fact]
    public void FitAspect_WideSource_FillsTheWidth()
    {
        // 16:9 source: 320 wide leaves 180 high, exactly the max height.
        var (w, h) = PortalLayout.FitAspect(1920, 1080, 320, 180);

        Assert.Equal(320, w);
        Assert.Equal(180, h);
    }

    [Fact]
    public void FitAspect_SquareSource_IsLimitedByTheHeight()
    {
        var (w, h) = PortalLayout.FitAspect(1000, 1000, 320, 180);

        Assert.Equal(180, h);
        Assert.Equal(180, w);
    }

    [Fact]
    public void FitAspect_PortraitSource_ClampsWidthUpToTheMinimum()
    {
        // 600x800 portrait (3:4): height-limited to 180 gives width 135,
        // below the portal minimum — clamped up to 160.
        var (w, h) = PortalLayout.FitAspect(600, 800, 320, 180);

        Assert.Equal(180, h);
        Assert.Equal(PortalLayout.MinPortalWidth, w);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1920, 0)]
    [InlineData(0, 1080)]
    [InlineData(-100, 100)]
    public void FitAspect_DegenerateSource_FallsBackToOneToOne(int sw, int sh)
    {
        var (w, h) = PortalLayout.FitAspect(sw, sh, 320, 180);

        // 1:1 aspect: height-limited to 180, width follows.
        Assert.Equal(180, h);
        Assert.Equal(180, w);
    }

    [Fact]
    public void FitAspect_SmallCaps_ClampUpToTheMinimumPortalSize()
    {
        var (w, h) = PortalLayout.FitAspect(1920, 1080, maxW: 100, maxH: 50);

        Assert.Equal(PortalLayout.MinPortalWidth, w);
        Assert.Equal(PortalLayout.MinPortalHeight, h);
    }

    // ==================== DefaultPlacement ====================

    [Fact]
    public void DefaultPlacement_SitsBottomRightWithTheGap()
    {
        var screens = new FakeScreens(); // working area 1920x1040
        var source = new ScreenRect(0, 0, 1920, 1080);

        ScreenRect placement = PortalLayout.DefaultPlacement(source, screens);

        Assert.Equal(320, placement.Width);
        Assert.Equal(180, placement.Height);
        Assert.Equal(1920 - PortalLayout.GapPx - 320, placement.X);
        Assert.Equal(1040 - PortalLayout.GapPx - 180, placement.Y);
    }

    [Fact]
    public void DefaultPlacement_UsesTheWorkingAreaNotTheFullBounds()
    {
        var screens = new FakeScreens();
        screens.PrimaryWa = new ScreenRect(0, 0, 1920, 1000); // 40px taskbar

        ScreenRect placement = PortalLayout.DefaultPlacement(new ScreenRect(0, 0, 1920, 1080), screens);

        Assert.Equal(1000 - PortalLayout.GapPx - 180, placement.Y);
    }

    [Fact]
    public void DefaultPlacement_SmallWorkingArea_ClampsTheOriginInside()
    {
        var screens = new FakeScreens();
        screens.PrimaryWa = new ScreenRect(0, 0, 200, 100);

        ScreenRect placement = PortalLayout.DefaultPlacement(new ScreenRect(0, 0, 1000, 1000), screens);

        // A square source gives a 180x180 portal; 200x100 cannot contain it,
        // so the origin clamps to (15, 0) rather than going negative or
        // past the right edge.
        Assert.Equal(200 - PortalLayout.GapPx - 180, placement.X);
        Assert.Equal(0, placement.Y);
    }

    // ==================== ToSourceCrop ====================

    [Fact]
    public void ToSourceCrop_SubtractsTheSourceOrigin()
    {
        var crop = new ScreenRect(100, 50, 80, 60);
        var source = new ScreenRect(50, 20, 1920, 1080);

        ScreenRect? converted = PortalLayout.ToSourceCrop(crop, source);

        Assert.NotNull(converted);
        Assert.Equal(50, converted!.Value.X);
        Assert.Equal(30, converted.Value.Y);
        Assert.Equal(80, converted.Value.Width);
        Assert.Equal(60, converted.Value.Height);
    }

    [Fact]
    public void ToSourceCrop_NegativeScreenCoordinates_AreStillValid()
    {
        // A crop on a monitor left of the primary: negative screen coords.
        var crop = new ScreenRect(-1900, -350, 100, 100);
        var source = new ScreenRect(-1920, -400, 1920, 1080);

        ScreenRect? converted = PortalLayout.ToSourceCrop(crop, source);

        Assert.Equal(20, converted!.Value.X);
        Assert.Equal(50, converted.Value.Y);
    }

    [Fact]
    public void ToSourceCrop_NullCrop_StaysNull()
    {
        Assert.Null(PortalLayout.ToSourceCrop(null, new ScreenRect(0, 0, 1920, 1080)));
    }

    // ==================== SnapToCorner ====================

    [Fact]
    public void SnapToCorner_TopLeft_AlignsFlushAndKeepsSize()
    {
        var monitor = new ScreenRect(0, 0, 1920, 1080);

        ScreenRect snapped = PortalLayout.SnapToCorner(new ScreenRect(3, 2, 100, 50), monitor);

        Assert.Equal(new ScreenRect(0, 0, 100, 50), snapped);
    }

    [Fact]
    public void SnapToCorner_BottomRight_WorksThroughTheDerivedEdges()
    {
        var monitor = new ScreenRect(0, 0, 1920, 1080);

        ScreenRect snapped = PortalLayout.SnapToCorner(new ScreenRect(1818, 1033, 100, 50), monitor);

        Assert.Equal(monitor.Right - 100, snapped.X);
        Assert.Equal(monitor.Bottom - 50, snapped.Y);
        Assert.Equal(100, snapped.Width);
        Assert.Equal(50, snapped.Height);
    }

    [Theory]
    [InlineData(3, 300)]    // near left, far from top and bottom
    [InlineData(900, 2)]    // near top, far from both sides
    [InlineData(8, 8)]      // near both, but outside the gap on each axis
    public void SnapToCorner_FarFromACorner_LeavesTheRectUnchanged(int x, int y)
    {
        var monitor = new ScreenRect(0, 0, 1920, 1080);
        var moved = new ScreenRect(x, y, 100, 50);

        ScreenRect snapped = PortalLayout.SnapToCorner(moved, monitor);

        Assert.Equal(moved, snapped);
    }

    [Fact]
    public void SnapToCorner_BothAxesWithinGap_StillSnaps()
    {
        var monitor = new ScreenRect(0, 0, 1920, 1080);
        var moved = new ScreenRect(PortalLayout.GapPx, PortalLayout.GapPx, 100, 50);

        ScreenRect snapped = PortalLayout.SnapToCorner(moved, monitor);

        Assert.Equal(new ScreenRect(0, 0, 100, 50), snapped);
    }

    [Fact]
    public void SnapToCorner_NegativeMonitorCoordinates_SnapToTheNegativeCorner()
    {
        // Secondary monitor left of the primary: negative origin.
        var monitor = new ScreenRect(-1920, -400, 1920, 1080);

        ScreenRect topLeft = PortalLayout.SnapToCorner(new ScreenRect(-1918, -398, 100, 50), monitor);
        Assert.Equal(new ScreenRect(-1920, -400, 100, 50), topLeft);

        ScreenRect bottomRight = PortalLayout.SnapToCorner(new ScreenRect(-98, -395, 100, 50), monitor);
        Assert.Equal(-100, bottomRight.X);
        Assert.Equal(-400, bottomRight.Y);
        Assert.Equal(100, bottomRight.Width);
    }

    [Fact]
    public void SnapToCorner_CustomGap_WidensTheCaptureZone()
    {
        var monitor = new ScreenRect(0, 0, 1920, 1080);
        var moved = new ScreenRect(9, 9, 100, 50);

        Assert.Equal(moved, PortalLayout.SnapToCorner(moved, monitor));
        Assert.Equal(new ScreenRect(0, 0, 100, 50),
            PortalLayout.SnapToCorner(moved, monitor, gap: 10));
    }

    // ==================== FindDead: destroyed HWND pruning ====================

    [Fact]
    public void FindDead_ReturnsOnlyPortalsWhoseSourceIsGone()
    {
        var portals = new[] { (IntPtr)1, (IntPtr)2, (IntPtr)3 };
        var alive = new[] { (IntPtr)2, (IntPtr)3 };

        List<IntPtr> dead = PortalLayout.FindDead(portals, alive);

        Assert.Equal(new[] { (IntPtr)1 }, dead);
    }

    [Fact]
    public void FindDead_AllAlive_ReturnsEmpty()
    {
        var portals = new[] { (IntPtr)1, (IntPtr)2 };

        Assert.Empty(PortalLayout.FindDead(portals, portals));
    }

    [Fact]
    public void FindDead_EmptyPortalList_ReturnsEmpty()
    {
        Assert.Empty(PortalLayout.FindDead(Array.Empty<IntPtr>(), new[] { (IntPtr)1 }));
    }

    [Fact]
    public void FindDead_DuplicateDeadPortals_AreReportedOnce()
    {
        List<IntPtr> dead = PortalLayout.FindDead(
            new[] { (IntPtr)7, (IntPtr)7, (IntPtr)8 }, new[] { (IntPtr)8 });

        Assert.Equal(new[] { (IntPtr)7 }, dead);
    }

    // ==================== ClampOpacity / PortalSpec defaults ====================

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.0, 0.1)]
    [InlineData(-3.0, 0.1)]
    [InlineData(2.0, 1.0)]
    [InlineData(0.9, 0.9)]
    public void ClampOpacity_KeepsValuesInsideTheRange(double input, double expected)
    {
        Assert.Equal(expected, PortalLayout.ClampOpacity(input), 10);
    }

    [Fact]
    public void PortalSpec_Defaults_MirrorThePortalDefaults()
    {
        var spec = new PortalSpec
        {
            HWnd = (IntPtr)42,
            Placement = new ScreenRect(10, 20, 320, 180),
        };

        Assert.Equal((IntPtr)42, spec.HWnd);
        Assert.Null(spec.Crop);
        Assert.Equal(PortalLayout.DefaultOpacity, spec.Opacity, 10);
        Assert.False(spec.ClickThrough);
    }
}