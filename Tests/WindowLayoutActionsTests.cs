using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class WindowLayoutActionsTests
{
    private static readonly IntPtr Target = (IntPtr)42;
    private static readonly IntPtr Neighbour = (IntPtr)43;

    private sealed class Harness : IDisposable
    {
        public Canvas Canvas = new();
        public FakeScreens Screens = new();
        public TrackedWindowMetadata Metadata = new();
        public WindowLayoutActions Actions;

        public Harness()
        {
            Actions = new WindowLayoutActions(Canvas, Metadata);
        }

        /// <summary>The window's on-screen rect as the canvas projects it.</summary>
        public WindowRect ScreenOf(IntPtr hWnd) => Canvas.WorldToScreen(Canvas.Windows[hWnd]);

        public void Dispose() => Actions.Dispose();
    }

    // ==================== TOGGLE FIT ====================

    [Fact]
    public void ToggleFit_SnapsWindowToMonitorWorkingArea()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        h.Actions.ToggleFit(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
        Assert.Equal(1.0, h.Canvas.Zoom);
    }

    [Fact]
    public void ToggleFit_TwiceRestoresOriginalWorldRect()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        var original = h.Canvas.Windows[Target];

        h.Actions.ToggleFit(h.Screens, Target);
        h.Actions.ToggleFit(h.Screens, Target);

        Assert.Equal(original, h.Canvas.Windows[Target]);
    }

    [Fact]
    public void ToggleFit_DoesNotTouchCameraOrZoom()
    {
        using var h = new Harness();
        h.Canvas.SetView(0, 0, 0.5);
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        h.Actions.ToggleFit(h.Screens, Target);

        // The fit lands on the working area at whatever zoom is current, and
        // the camera stays where it was — repeated presses never teleport it.
        Assert.Equal(0.5, h.Canvas.Zoom);
        Assert.Equal(0, h.Canvas.CamX);
        Assert.Equal(0, h.Canvas.CamY);
        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFit_UsesTheMonitorContainingTheWindow()
    {
        using var h = new Harness();
        h.Screens.WorkingAreas = new()
        {
            new ScreenRect(0, 0, 1920, 1040),
            new ScreenRect(1920, 0, 1920, 1040),
        };
        // Camera at origin, zoom 1: world (2000, 100) projects to screen (2000, 100),
        // i.e. the second monitor.
        h.Canvas.SetWindow(Target, 2000, 100, 300, 200);

        h.Actions.ToggleFit(h.Screens, Target);

        Assert.Equal(new WindowRect(1920, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFit_UntrackedTarget_IsNoOp()
    {
        using var h = new Harness();

        h.Actions.ToggleFit(h.Screens, Target);

        Assert.False(h.Canvas.HasWindow(Target));
    }

    [Fact]
    public void ToggleFit_MinimizedTarget_IsNoOp()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        h.Canvas.CollapseWindow(Target);

        h.Actions.ToggleFit(h.Screens, Target);

        Assert.Equal(new WindowRect(100, 100, 300, 200), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFit_PinnedTarget_IsNoOp()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        h.Canvas.SetPinnedToScreen(Target, true);

        h.Actions.ToggleFit(h.Screens, Target);

        Assert.Equal(new WindowRect(100, 100, 300, 200), h.ScreenOf(Target));
    }

    [Fact]
    public void FrontMostTracked_EmptyCanvas_IsZero()
    {
        using var h = new Harness();
        Assert.Equal(IntPtr.Zero, WindowLayoutActions.FrontMostTracked(h.Canvas));
    }

    [Fact]
    public void FrontMostTracked_FollowsTheZOrderStamp()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 0, 0, 100, 100);
        h.Canvas.SetWindow(Neighbour, 0, 0, 100, 100);
        Assert.Equal(Neighbour, WindowLayoutActions.FrontMostTracked(h.Canvas));

        h.Canvas.BringToForeground(Target);
        Assert.Equal(Target, WindowLayoutActions.FrontMostTracked(h.Canvas));
    }

    // ==================== TOGGLE FILL FREE SPACE ====================

    [Fact]
    public void ToggleFillFreeSpace_EmptyMonitor_FillsTheWorkingArea()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_NeighbourAbove_LeavesTheSpaceBelowIt()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 500, 0, 400, 200);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        // Neighbour occupies y 0..200; with the default 12px gap the free
        // rect starts at y 212 and runs to the bottom of the working area.
        Assert.Equal(new WindowRect(0, 212, 1920, 828), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_NeighbourLeft_LeavesTheSpaceToItsRight()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 0, 300, 300, 400);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(312, 0, 1608, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_NeighbourRight_LeavesTheSpaceToItsLeft()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 1500, 300, 400, 400);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1488, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_NeighbourBelow_LeavesTheSpaceAboveIt()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 500, 800, 400, 240);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1920, 788), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_RespectsTheGap()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 500, 0, 400, 200);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target, gap: 50);

        Assert.Equal(new WindowRect(0, 250, 1920, 790), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_TwiceRestoresOriginalWorldRect()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        var original = h.Canvas.Windows[Target];

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);
        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(original, h.Canvas.Windows[Target]);
    }

    [Fact]
    public void ToggleFillFreeSpace_IgnoresMinimizedNeighbour()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 500, 0, 400, 200);
        h.Canvas.CollapseWindow(Neighbour);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_IgnoresPinnedNeighbour()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 500, 0, 400, 200);
        h.Canvas.SetPinnedToScreen(Neighbour, true);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_IgnoresFixedWidgetNeighbour()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 400, 200);
        h.Canvas.SetWindow(Neighbour, 500, 0, 400, 200);
        h.Metadata.Set(Neighbour, WidgetMode.Fixed);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_WindowRemoved_ClearsTheSavedRect()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);
        h.Canvas.RemoveWindow(Target);
        // Same handle, re-registered elsewhere: a stale cache entry would
        // "restore" the rect from before the removal instead of filling.
        h.Canvas.SetWindow(Target, 50, 50, 100, 100);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_ClampsToTheMinimumWindowSize()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 500, 400, 100);
        // Neighbours leave a 36px-tall strip between them — below the
        // canvas minimum, which then wins.
        h.Canvas.SetWindow(Neighbour, 0, 0, 1920, 500);
        h.Canvas.SetWindow((IntPtr)44, 0, 560, 1920, 480);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        var r = h.ScreenOf(Target);
        Assert.Equal(Canvas.MinWindowHeight, r.H);
        Assert.Equal(1920, r.W);
    }

    [Fact]
    public void ToggleFillFreeSpace_AtHalfZoom_ProjectsOntoTheFreeRect()
    {
        using var h = new Harness();
        h.Canvas.SetView(0, 0, 0.5);
        h.Canvas.SetWindow(Target, 200, 200, 600, 400);

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        // The free rect is computed in screen space; at zoom 0.5 the world
        // rect is twice its size, and the projection lands back on it.
        Assert.Equal(new WindowRect(0, 0, 1920, 1040), h.ScreenOf(Target));
    }

    [Fact]
    public void ToggleFillFreeSpace_UntrackedTarget_IsNoOp()
    {
        using var h = new Harness();

        h.Actions.ToggleFillFreeSpace(h.Screens, Target);

        Assert.False(h.Canvas.HasWindow(Target));
    }

    // ==================== SHRINK TO MINIMUM SPACE (Shift+Alt+MMB) ====================

    [Fact]
    public void ShrinkToMinimumSpace_RoomAround_ShrinksInPlace()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 800, 600);

        h.Actions.ShrinkToMinimumSpace(Target);

        Assert.Equal(new WindowRect(100, 100, 400, 300), h.ScreenOf(Target));
    }

    [Fact]
    public void ShrinkToMinimumSpace_NoRoom_TeleportsToNearestFreeSpotWithNeighbourSize()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 500, 300, 800, 600);
        // Neighbour sits inside the 400x300 the target would take in place.
        h.Canvas.SetWindow(Neighbour, 600, 400, 200, 200);

        h.Actions.ShrinkToMinimumSpace(Target);

        // Nearest free placement is right of the neighbour: (805,400) at the
        // neighbour's own size.
        Assert.Equal(new WindowRect(805, 400, 200, 200), h.ScreenOf(Target));
    }

    [Fact]
    public void ShrinkToMinimumSpace_IgnoresPinnedNeighbour()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 800, 600);
        h.Canvas.SetWindow(Neighbour, 200, 200, 200, 200);
        h.Canvas.SetPinnedToScreen(Neighbour, true);

        h.Actions.ShrinkToMinimumSpace(Target);

        Assert.Equal(new WindowRect(100, 100, 400, 300), h.ScreenOf(Target));
    }

    [Fact]
    public void ShrinkToMinimumSpace_UntrackedTarget_IsNoOp()
    {
        using var h = new Harness();

        h.Actions.ShrinkToMinimumSpace(Target);

        Assert.False(h.Canvas.HasWindow(Target));
    }
}