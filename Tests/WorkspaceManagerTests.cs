using System;
using System.Collections.Generic;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class WorkspaceManagerTests
{
    private sealed class Harness : IDisposable
    {
        public Canvas Canvas = new();
        public FakeWindowApi Api = new();
        public FakeInputRouter Input = new();
        public FakeScreens Screens = new() { PrimaryWa = new ScreenRect(0, 0, 1920, 1080) };
        public FakeAppConfig Config = new();
        public WindowManager Wm;
        public WorkspaceManager Workspaces;
        public IntPtr Foreground = IntPtr.Zero;
        public int ZonesChangedCount;

        public Harness()
        {
            Wm = new WindowManager(Canvas, Api, Config, Input, new FakeClock());
            Workspaces = new WorkspaceManager(Canvas, Wm, Input, Screens, Config, () => Foreground);
            Workspaces.ZonesChanged += () => ZonesChangedCount++;
        }

        public void Dispose()
        {
            Workspaces.Dispose();
        }
    }

    // ============ Default layout ============

    [Fact]
    public void DefaultLayout_IsACrossOfFive1920x1080Zones()
    {
        var rects = new List<(double X, double Y, double W, double H)>();
        for (int slot = 1; slot <= WorkingSpaces.SlotCount; slot++)
        {
            var (x, y) = WorkingSpaces.DefaultPosition(slot);
            rects.Add((x, y, WorkingSpaces.ZoneW, WorkingSpaces.ZoneH));
        }

        Assert.Equal(5, rects.Count);
        Assert.All(rects, r => { Assert.Equal(1920, r.W); Assert.Equal(1080, r.H); });

        // No two zones overlap.
        for (int i = 0; i < rects.Count; i++)
            for (int j = i + 1; j < rects.Count; j++)
            {
                bool overlapX = rects[i].X < rects[j].X + rects[j].W &&
                                rects[j].X < rects[i].X + rects[i].W;
                bool overlapY = rects[i].Y < rects[j].Y + rects[j].H &&
                                rects[j].Y < rects[i].Y + rects[i].H;
                Assert.False(overlapX && overlapY, $"slots overlap");
            }
    }

    // ============ Teleport ============

    [Fact]
    public void Teleport_OnAFullHdViewport_SnapsCameraToTheZone()
    {
        using var h = new Harness();

        h.Input.RaiseWorkspaceTeleport(1);

        Assert.Equal(1.0, h.Canvas.Zoom);
        Assert.Equal(0, h.Canvas.CamX);
        Assert.Equal(0, h.Canvas.CamY);
    }

    [Fact]
    public void Teleport_LeftZone_LandsOnItsCoordinates()
    {
        using var h = new Harness();

        h.Input.RaiseWorkspaceTeleport(2);

        var (x, y) = WorkingSpaces.DefaultPosition(2);
        Assert.Equal(x, h.Canvas.CamX);
        Assert.Equal(y, h.Canvas.CamY);
    }

    [Fact]
    public void Teleport_OnASmallViewport_ZoomsOutToFitTheZone()
    {
        using var h = new Harness();
        h.Screens.PrimaryWa = new ScreenRect(0, 0, 960, 540);

        h.Input.RaiseWorkspaceTeleport(1);

        Assert.Equal(0.5, h.Canvas.Zoom);
        // The viewport now covers exactly one zone in world space.
        var (vx, vy, vw, vh) = h.Canvas.GetViewport(960, 540);
        Assert.Equal(0, vx);
        Assert.Equal(0, vy);
        Assert.Equal(1920, vw);
        Assert.Equal(1080, vh);
    }

    [Fact]
    public void Teleport_InvalidSlot_IsANoOp()
    {
        using var h = new Harness();

        h.Input.RaiseWorkspaceTeleport(0);
        h.Input.RaiseWorkspaceTeleport(6);

        Assert.Equal(0, h.Canvas.CamX);
        Assert.Equal(0, h.Canvas.CamY);
        Assert.Equal(1.0, h.Canvas.Zoom);
    }

    // ============ Reassign ============

    [Fact]
    public void Reassign_SavesTheCameraPosition_AndTeleportUsesIt()
    {
        using var h = new Harness();

        h.Canvas.SetCamera(1234, 5678);
        h.Input.RaiseWorkspaceReassign(3);

        Assert.True(h.Config.TryGetWorkspacePosition(3, out double x, out double y));
        Assert.Equal(1234, x);
        Assert.Equal(5678, y);
        Assert.Equal(1, h.ZonesChangedCount);

        h.Canvas.SetCamera(0, 0);
        h.Input.RaiseWorkspaceTeleport(3);

        Assert.Equal(1234, h.Canvas.CamX);
        Assert.Equal(5678, h.Canvas.CamY);
    }

    [Fact]
    public void Reassign_InvalidSlot_IsANoOp()
    {
        using var h = new Harness();

        h.Input.RaiseWorkspaceReassign(0);

        Assert.False(h.Config.TryGetWorkspacePosition(0, out _, out _));
        Assert.Equal(0, h.ZonesChangedCount);
    }

    // ============ Move focused window ============

    [Fact]
    public void MoveFocusedWindow_MovesTheTrackedWindowIntoTheZone()
    {
        using var h = new Harness();
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var w = h.Canvas.Windows[(IntPtr)7];
        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        Assert.Equal(zx, w.X);
        Assert.Equal(zy, w.Y);
        // Size unchanged, camera untouched.
        Assert.Equal(800, w.W);
        Assert.Equal(600, w.H);
        Assert.Equal(0, h.Canvas.CamX);
        Assert.Equal(0, h.Canvas.CamY);
    }

    [Fact]
    public void MoveFocusedWindow_IgnoresPinnedWindows()
    {
        using var h = new Harness();
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Canvas.SetPinnedToScreen((IntPtr)7, true);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);

        Assert.Equal(5000, h.Canvas.Windows[(IntPtr)7].X);
    }

    [Fact]
    public void MoveFocusedWindow_IgnoresUntrackedForegroundWindows()
    {
        using var h = new Harness();
        h.Foreground = (IntPtr)99; // not on the canvas

        h.Input.RaiseWorkspaceMoveWindow(2);

        Assert.Empty(h.Canvas.Windows);
    }

    [Fact]
    public void MoveFocusedWindow_UsesTheReassignedZonePosition()
    {
        using var h = new Harness();
        h.Canvas.SetWindow((IntPtr)7, 0, 0, 800, 600);
        h.Foreground = (IntPtr)7;
        h.Config.SetWorkspacePosition(5, 4000, 4000);

        h.Input.RaiseWorkspaceMoveWindow(5);

        Assert.Equal(4000, h.Canvas.Windows[(IntPtr)7].X);
        Assert.Equal(4000, h.Canvas.Windows[(IntPtr)7].Y);
    }

    // ============ Config parsing ============

    [Fact]
    public void ApplyValues_ParsesWorkspacePositions()
    {
        var config = new AppConfig();
        config.ApplyValues(AppConfig.ParseIniLines(new[]
        {
            "Workspace1=100,200",
            "Workspace2=-2120,0"
        }));

        Assert.True(config.TryGetWorkspacePosition(1, out double x1, out double y1));
        Assert.Equal(100, x1);
        Assert.Equal(200, y1);
        Assert.True(config.TryGetWorkspacePosition(2, out double x2, out double y2));
        Assert.Equal(-2120, x2);
    }

    [Fact]
    public void ApplyValues_MalformedWorkspacePositions_FallBackToDefault()
    {
        var config = new AppConfig();
        config.ApplyValues(AppConfig.ParseIniLines(new[]
        {
            "Workspace1=abc,def",
            "Workspace2=1,2,3"
        }));

        Assert.False(config.TryGetWorkspacePosition(1, out _, out _));
        Assert.False(config.TryGetWorkspacePosition(2, out _, out _));
        Assert.False(config.TryGetWorkspacePosition(3, out _, out _));
        Assert.False(config.TryGetWorkspacePosition(0, out _, out _));
        Assert.False(config.TryGetWorkspacePosition(6, out _, out _));
    }
}