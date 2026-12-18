using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class PseudoFullscreenTests
{
    private static readonly IntPtr Target = (IntPtr)42;
    private static readonly IntPtr Other = (IntPtr)43;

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

    // ==================== PSEUDO-FULLSCREEN ====================

    [Fact]
    public void TogglePseudoFullscreen_CoversFullMonitorBounds()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        // Full bounds (0,0,1920,1080), NOT the working area (height 1040).
        Assert.Equal(new WindowRect(0, 0, 1920, 1080), h.ScreenOf(Target));
    }

    [Fact]
    public void TogglePseudoFullscreen_TwiceRestoresOriginalWorldRect()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        var original = h.Canvas.Windows[Target];

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);
        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        Assert.Equal(original, h.Canvas.Windows[Target]);
    }

    [Fact]
    public void TogglePseudoFullscreen_DoesNotMoveTheCamera()
    {
        using var h = new Harness();
        h.Canvas.SetView(100, 100, 1.0);
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        Assert.Equal(100.0, h.Canvas.CamX);
        Assert.Equal(100.0, h.Canvas.CamY);
        Assert.Equal(1.0, h.Canvas.Zoom);
        Assert.Equal(new WindowRect(0, 0, 1920, 1080), h.ScreenOf(Target));
    }

    [Fact]
    public void TogglePseudoFullscreen_AutoResetsOnPan()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        var original = h.Canvas.Windows[Target];

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);
        h.Canvas.Pan(200, 0);

        Assert.Equal(original, h.Canvas.Windows[Target]);
    }

    [Fact]
    public void TogglePseudoFullscreen_AutoResetsOnZoom()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        var original = h.Canvas.Windows[Target];

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);
        h.Canvas.SetView(0, 0, 0.5);

        Assert.Equal(original, h.Canvas.Windows[Target]);
    }

    [Fact]
    public void TogglePseudoFullscreen_AutoResetsOnJump()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        var original = h.Canvas.Windows[Target];

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);
        h.Canvas.CenterOn(0, 0, 500, 500, 1920, 1080);

        Assert.Equal(original, h.Canvas.Windows[Target]);
    }

    [Fact]
    public void TogglePseudoFullscreen_AutoResetsWhenAnotherActionMovesTheCamera()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        h.Canvas.SetWindow(Other, 500, 500, 300, 200);
        var originalTarget = h.Canvas.Windows[Target];

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);
        h.Canvas.Pan(200, 0); // a camera move from any source fires CameraChanged

        Assert.Equal(originalTarget, h.Canvas.Windows[Target]);
    }

    [Fact]
    public void TogglePseudoFullscreen_UsesTheMonitorContainingTheWindow()
    {
        using var h = new Harness();
        h.Screens.Bounds = new()
        {
            new ScreenRect(0, 0, 1920, 1080),
            new ScreenRect(1920, 0, 1920, 1080),
        };
        // Camera at origin, zoom 1: world (2000, 100) projects to screen (2000, 100),
        // i.e. the second monitor.
        h.Canvas.SetWindow(Target, 2000, 100, 300, 200);

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        Assert.Equal(new WindowRect(1920, 0, 1920, 1080), h.ScreenOf(Target));
    }

    [Fact]
    public void TogglePseudoFullscreen_SwitchesBetweenWindows()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        h.Canvas.SetWindow(Other, 500, 500, 300, 200);
        var originalTarget = h.Canvas.Windows[Target];

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);
        h.Actions.TogglePseudoFullscreen(h.Screens, Other);

        // Single-window invariant: the first press is rolled back, the second expands.
        Assert.Equal(originalTarget, h.Canvas.Windows[Target]);
        Assert.Equal(new WindowRect(0, 0, 1920, 1080), h.ScreenOf(Other));
    }

    [Fact]
    public void TogglePseudoFullscreen_WindowRemoved_ClearsState()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);
        h.Canvas.RemoveWindow(Target);
        h.Canvas.Pan(200, 0); // must not throw or restore anything

        h.Canvas.SetWindow(Other, 50, 50, 100, 100);
        var originalOther = h.Canvas.Windows[Other];
        h.Actions.TogglePseudoFullscreen(h.Screens, Other);
        Assert.Equal(new WindowRect(0, 0, 1920, 1080), h.ScreenOf(Other));

        h.Canvas.Pan(100, 0);
        Assert.Equal(originalOther, h.Canvas.Windows[Other]);
    }

    [Fact]
    public void TogglePseudoFullscreen_UntrackedTarget_IsNoOp()
    {
        using var h = new Harness();

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        Assert.False(h.Canvas.HasWindow(Target));
    }

    [Fact]
    public void TogglePseudoFullscreen_MinimizedTarget_IsNoOp()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        h.Canvas.CollapseWindow(Target);

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        Assert.Equal(new WindowRect(100, 100, 300, 200), h.ScreenOf(Target));
    }

    [Fact]
    public void TogglePseudoFullscreen_PinnedTarget_IsNoOp()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        h.Canvas.SetPinnedToScreen(Target, true);

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        Assert.Equal(new WindowRect(100, 100, 300, 200), h.ScreenOf(Target));
    }

    [Fact]
    public void TogglePseudoFullscreen_FixedWidgetTarget_IsNoOp()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);
        h.Metadata.Set(Target, WidgetMode.Fixed);

        h.Actions.TogglePseudoFullscreen(h.Screens, Target);

        Assert.Equal(new WindowRect(100, 100, 300, 200), h.ScreenOf(Target));
    }

    // ==================== NUDGE WINDOW ====================

    [Fact]
    public void NudgeWindow_ShiftsByStepPxAtZoomOne()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Left);
        Assert.Equal(60.0, h.Canvas.Windows[Target].X);

        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Right);
        Assert.Equal(100.0, h.Canvas.Windows[Target].X);

        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Up);
        Assert.Equal(60.0, h.Canvas.Windows[Target].Y);

        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Down);
        Assert.Equal(100.0, h.Canvas.Windows[Target].Y);
    }

    [Fact]
    public void NudgeWindow_ShiftsByStepOverZoom()
    {
        using var h = new Harness();
        h.Canvas.SetView(0, 0, 0.5);
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        // 40 screen px at zoom 0.5 = 80 world px.
        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Left);
        Assert.Equal(20.0, h.Canvas.Windows[Target].X);

        h.Canvas.SetView(0, 0, 0.25);
        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Left);
        Assert.Equal(-140.0, h.Canvas.Windows[Target].X);
    }

    [Fact]
    public void NudgeWindow_CustomStep()
    {
        using var h = new Harness();
        h.Canvas.SetWindow(Target, 100, 100, 300, 200);

        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Left, 100);

        Assert.Equal(0.0, h.Canvas.Windows[Target].X);
    }

    [Fact]
    public void NudgeWindow_Untracked_IsNoOp()
    {
        using var h = new Harness();

        WindowLayoutActions.NudgeWindow(h.Canvas, Target, NavDirection.Left);

        Assert.False(h.Canvas.HasWindow(Target));
    }
}