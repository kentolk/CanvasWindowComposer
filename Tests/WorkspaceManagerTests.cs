using System;
using System.Collections.Generic;
using System.IO;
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
        public FakeClock Clock = new();
        public WindowManager Wm;
        public WorkspaceManager Workspaces;
        public IntPtr Foreground = IntPtr.Zero;
        public int ZonesChangedCount;
        public List<int> MovedSlots = new();

        public Harness(WindowPositionStore? positions = null, ClusterGroupStore? groups = null)
        {
            Wm = new WindowManager(Canvas, Api, Config, Input, Clock);
            Workspaces = new WorkspaceManager(
                Canvas, Wm, Input, Screens, Config, () => Foreground, positions, groups: groups, clock: Clock);
            Workspaces.ZonesChanged += () => ZonesChangedCount++;
            Workspaces.WindowMovedToZone += slot => MovedSlots.Add(slot);
        }

        /// <summary>
        /// Drive the teleport flight to its landing: the fake clock jumps past
        /// the flight duration and one manual frame finishes the run.
        /// </summary>
        public void CompleteTeleportFlight()
        {
            Clock.Advance(WorkspaceManager.TeleportFlightMs * 4);
            Workspaces.AdvanceTeleportFlight();
        }

        public void Dispose()
        {
            Workspaces.Dispose();
        }
    }

    // ============ Default layout ============

    [Fact]
    public void DefaultLayout_IsAnXOfFive5760x1080Zones()
    {
        var rects = new List<(double X, double Y, double W, double H)>();
        for (int slot = 1; slot <= WorkingSpaces.SlotCount; slot++)
        {
            var (x, y) = WorkingSpaces.DefaultPosition(slot);
            rects.Add((x, y, WorkingSpaces.ZoneW, WorkingSpaces.ZoneH));
        }

        Assert.Equal(5, rects.Count);
        Assert.All(rects, r => { Assert.Equal(5760, r.W); Assert.Equal(1080, r.H); });

        // X arrangement: 1 in the center, 2-5 at the diagonal corners.
        Assert.Equal((0.0, 0.0), WorkingSpaces.DefaultPosition(1));
        Assert.Equal((-(WorkingSpaces.ZoneW + WorkingSpaces.Gap), -(WorkingSpaces.ZoneH + WorkingSpaces.Gap)),
            WorkingSpaces.DefaultPosition(2));
        Assert.Equal((WorkingSpaces.ZoneW + WorkingSpaces.Gap, -(WorkingSpaces.ZoneH + WorkingSpaces.Gap)),
            WorkingSpaces.DefaultPosition(3));
        Assert.Equal((-(WorkingSpaces.ZoneW + WorkingSpaces.Gap), WorkingSpaces.ZoneH + WorkingSpaces.Gap),
            WorkingSpaces.DefaultPosition(4));
        Assert.Equal((WorkingSpaces.ZoneW + WorkingSpaces.Gap, WorkingSpaces.ZoneH + WorkingSpaces.Gap),
            WorkingSpaces.DefaultPosition(5));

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
    public void Teleport_KeepsTheCurrentZoom_AndShiftsTheViewLeft()
    {
        using var h = new Harness();

        h.Input.RaiseWorkspaceTeleport(1);
        h.CompleteTeleportFlight();

        // Teleport is pan-only: the zoom the user had stays untouched (it used
        // to zoom-fit the zone, shrinking every window on screen).
        Assert.Equal(1.0, h.Canvas.Zoom);
        var (vx, vy, vw, vh) = h.Canvas.GetViewport(1920, 1080);
        Assert.Equal(WorkingSpaces.ZoneW / 2 - 1920, vx + vw / 2);
        Assert.Equal(WorkingSpaces.ZoneH / 2, vy + vh / 2);
    }

    [Fact]
    public void Teleport_TopLeftZone_ShiftsTheViewLeftByOneMonitor()
    {
        using var h = new Harness();

        h.Input.RaiseWorkspaceTeleport(2);
        h.CompleteTeleportFlight();

        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        var (vx, vy, vw, vh) = h.Canvas.GetViewport(1920, 1080);
        Assert.Equal(zx + WorkingSpaces.ZoneW / 2 - 1920, vx + vw / 2);
        Assert.Equal(zy + WorkingSpaces.ZoneH / 2, vy + vh / 2);
    }

    [Fact]
    public void Teleport_PreservesAUserZoomLevel()
    {
        using var h = new Harness();
        h.Screens.PrimaryWa = new ScreenRect(0, 0, 960, 540);
        h.Canvas.SetView(0, 0, 0.5);

        h.Input.RaiseWorkspaceTeleport(1);
        h.CompleteTeleportFlight();

        // Whatever zoom the user had is kept; only the position changes.
        Assert.Equal(0.5, h.Canvas.Zoom);
        var (vx, vy, vw, vh) = h.Canvas.GetViewport(960, 540);
        Assert.Equal(960 / 0.5, vw);
        Assert.Equal(540 / 0.5, vh);
        Assert.Equal(WorkingSpaces.ZoneW / 2 - 1920, vx + vw / 2);
        Assert.Equal(WorkingSpaces.ZoneH / 2, vy + vh / 2);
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

    [Fact]
    public void Teleport_FliesTheCameraInsteadOfSnapping()
    {
        using var h = new Harness();
        h.Canvas.SetCamera(-4000, 0);

        var (zx, _) = WorkingSpaces.DefaultPosition(2);
        // ZoneCamera for slot 2 at zoom 1 on a 1920-wide primary view.
        double targetX = zx + WorkingSpaces.ZoneW / 2 - 1920.0 / 2 - 1920;

        h.Input.RaiseWorkspaceTeleport(2);

        // The flight has started but no frame ticked yet: the camera still
        // sits at its launch point — no snap happened.
        Assert.Equal(-4000, h.Canvas.CamX);

        // Mid-flight: the camera travels toward the zone but has not arrived.
        h.Clock.Advance(WorkspaceManager.TeleportFlightMs / 2);
        h.Workspaces.AdvanceTeleportFlight();
        Assert.True(h.Canvas.CamX != -4000);
        Assert.True(h.Canvas.CamX != targetX);

        // Completion lands exactly on the zone camera position.
        h.Clock.Advance(WorkspaceManager.TeleportFlightMs);
        h.Workspaces.AdvanceTeleportFlight();
        Assert.Equal(targetX, h.Canvas.CamX);
    }

    [Fact]
    public void Teleport_UnderReduceMotion_LandsInstantlyAndResumesReconcile()
    {
        using var h = new Harness();
        h.Config.ReduceMotion = true;
        h.Canvas.SetCamera(-4000, 0);

        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        double targetX = zx + WorkingSpaces.ZoneW / 2 - 1920.0 / 2 - 1920;
        double targetY = zy + WorkingSpaces.ZoneH / 2 - 1080.0 / 2;

        h.Input.RaiseWorkspaceTeleport(2);

        // No frame ticked, no clock advanced: the instant path lands in the
        // call itself (the flight machinery would leave the camera at -4000).
        Assert.Equal(targetX, h.Canvas.CamX);
        Assert.Equal(targetY, h.Canvas.CamY);
        // The landing block OnTeleportFrameTick would normally run has run
        // here — reconcile is back to its pre-teleport state.
        Assert.False(h.Wm.SuspendReconcile);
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
        h.CompleteTeleportFlight();

        var (vx, vy, vw, vh) = h.Canvas.GetViewport(1920, 1080);
        Assert.Equal(1234 + WorkingSpaces.ZoneW / 2 - 1920, vx + vw / 2);
        Assert.Equal(5678 + WorkingSpaces.ZoneH / 2, vy + vh / 2);
    }

    [Fact]
    public void Reassign_InvalidSlot_IsANoOp()
    {
        using var h = new Harness();

        h.Input.RaiseWorkspaceReassign(0);

        Assert.False(h.Config.TryGetWorkspacePosition(0, out _, out _));
        Assert.Equal(0, h.ZonesChangedCount);
    }

    [Fact]
    public void BookmarkHotkeys_SaveAndJumpCameraUsingExistingWorkspaceManager()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cwc_bookmarks_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var positions = new WindowPositionStore(dir);
            positions.Load();
            using var h = new Harness(positions);
            h.Canvas.SetView(400, -300, 0.75);

            h.Input.RaiseBookmarkSave(4);
            h.Canvas.SetView(0, 0, 1);
            h.Input.RaiseBookmarkJump(4);

            Assert.Equal(400, h.Canvas.CamX);
            Assert.Equal(-300, h.Canvas.CamY);
            Assert.Equal(0.75, h.Canvas.Zoom);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Teleport_WithHoldToPeekOn_ArmsTheGestureInsteadOfJumping()
    {
        using var h = new Harness();
        h.Config.EnableHoldToPeek = true;

        h.Input.RaiseWorkspaceTeleport(2);

        // The press only arms the hold gesture; the teleport itself waits for
        // the physical key release, which a headless harness cannot deliver.
        // The camera must stay put until then.
        Assert.Equal(0, h.Canvas.CamX);
        Assert.Equal(0, h.Canvas.CamY);
    }

    [Fact]
    public void Teleport_PressDuringAFlight_RetargetsTheFlightInsteadOfArmingAPeek()
    {
        using var h = new Harness();
        h.Config.EnableHoldToPeek = false;

        // First press starts the glide...
        h.Input.RaiseWorkspaceTeleport(2);

        // ...and a second press while the flight is still in the air must
        // retarget it, not arm a peek: two animators writing the camera at
        // once fight, and the landing of one clobbers the preview of the other.
        h.Config.EnableHoldToPeek = true;
        h.Input.RaiseWorkspaceTeleport(3);

        // No snap on press; the flight is still running toward the new zone.
        Assert.Equal(0, h.Canvas.CamX);
        h.CompleteTeleportFlight();

        // Lands on zone 3's camera position — the retarget won.
        var (zx, zy) = WorkingSpaces.DefaultPosition(3);
        Assert.Equal(zx + WorkingSpaces.ZoneW / 2 - 1920.0 / 2 - 1920, h.Canvas.CamX);
        Assert.Equal(zy + WorkingSpaces.ZoneH / 2 - 1080.0 / 2, h.Canvas.CamY);
    }

    [Fact]
    public void PeekEnding_RestoresAReconcilePauseItDidNotOwn()
    {
        using var h = new Harness();
        h.Config.EnableHoldToPeek = true;

        // A foreign pause (drag, another flight) is in place BEFORE the peek
        // arms; the gesture must hand it back, not clear it.
        h.Wm.SuspendReconcile = true;
        h.Input.RaiseWorkspaceTeleport(2);

        h.Workspaces.Dispose();

        Assert.True(h.Wm.SuspendReconcile);
    }

    [Fact]
    public void BookmarkSlots_BeyondTheSpaceCount_AreNoOps()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cwc_bmslots_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var positions = new WindowPositionStore(dir);
            positions.Load();
            using var h = new Harness(positions);

            // Bookmarks track WorkingSpaces.SlotCount - five, not nine. A slot
            // beyond that is a no-op even when the store would accept it.
            positions.SaveBookmark("5", "Five", 500, 400, 1);
            h.Canvas.SetView(0, 0, 1);

            h.Input.RaiseBookmarkJump(6);
            Assert.Equal(0, h.Canvas.CamX);

            h.Input.RaiseBookmarkJump(5);
            Assert.Equal(500, h.Canvas.CamX);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void HomeToggle_AlternatesBetweenHomeAndPreviousCameraView()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cwc_home_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var positions = new WindowPositionStore(dir);
            positions.Load();
            using var h = new Harness(positions);
            h.Canvas.SetView(700, -250, 0.75);

            h.Input.RaiseHomeToggle();
            Assert.Equal(0, h.Canvas.CamX);
            Assert.Equal(0, h.Canvas.CamY);
            Assert.Equal(1, h.Canvas.Zoom);

            h.Input.RaiseHomeToggle();
            Assert.Equal(700, h.Canvas.CamX);
            Assert.Equal(-250, h.Canvas.CamY);
            Assert.Equal(0.75, h.Canvas.Zoom);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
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

    [Fact]
    public void MoveFocusedWindow_SpreadsRightOfTheWindowsAlreadyInZone()
    {
        using var h = new Harness();
        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        // Two windows already sit side by side in zone 2.
        h.Canvas.SetWindow((IntPtr)7, zx, zy, 800, 600);
        h.Canvas.SetWindow((IntPtr)8, zx + 805, zy, 400, 300);
        // The focused window comes from far away.
        h.Canvas.SetWindow((IntPtr)9, 5000, 5000, 800, 600);
        h.Foreground = (IntPtr)9;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var w = h.Canvas.Windows[(IntPtr)9];
        // Lands right of the rightmost zone window, 5px gap away, at the zone top.
        Assert.Equal(zx + 805 + 400 + 5, w.X);
        Assert.Equal(zy, w.Y);
        // Size unchanged.
        Assert.Equal(800, w.W);
        Assert.Equal(600, w.H);
    }

    [Fact]
    public void MoveFocusedWindow_IgnoresWindowsOutsideTheZone()
    {
        using var h = new Harness();
        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        // One window inside the zone, one far outside it.
        h.Canvas.SetWindow((IntPtr)7, zx, zy, 800, 600);
        h.Canvas.SetWindow((IntPtr)8, 5000, 5000, 400, 300);
        h.Canvas.SetWindow((IntPtr)9, 0, 0, 800, 600);
        h.Foreground = (IntPtr)9;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var w = h.Canvas.Windows[(IntPtr)9];
        // Only the in-zone window pushes the placement right.
        Assert.Equal(zx + 800 + 5, w.X);
        Assert.Equal(zy, w.Y);
    }

    [Fact]
    public void MoveFocusedWindow_WrapsToANewRowWhenTheRowWouldOverflow()
    {
        using var h = new Harness();
        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        // A 5000-wide window leaves only 755px before the zone's right edge.
        h.Canvas.SetWindow((IntPtr)7, zx, zy, 5000, 600);
        h.Canvas.SetWindow((IntPtr)9, 5000, 5000, 1000, 600);
        h.Foreground = (IntPtr)9;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var w = h.Canvas.Windows[(IntPtr)9];
        // Right of the wide window would spill past the zone, so the new one
        // starts a fresh row 5px below the occupied row.
        Assert.Equal(zx, w.X);
        Assert.Equal(zy + 605, w.Y);
    }

    [Fact]
    public void MoveFocusedWindow_TallerThanTheZone_KeepsTheTopAlignedSpot()
    {
        using var h = new Harness();
        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        h.Canvas.SetWindow((IntPtr)7, zx, zy, 5000, 600);
        h.Canvas.SetWindow((IntPtr)9, 5000, 5000, 1000, 1440);
        h.Foreground = (IntPtr)9;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var w = h.Canvas.Windows[(IntPtr)9];
        // Taller than the 1080-high zone, so no row can hold it: it lands
        // right of the wide window at the zone top, as before.
        Assert.Equal(zx + 5005, w.X);
        Assert.Equal(zy, w.Y);
    }

    [Fact]
    public void MoveFocusedWindow_WiderThanTheZone_LandsAtTheZoneTopLeft()
    {
        using var h = new Harness();
        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        h.Canvas.SetWindow((IntPtr)9, 5000, 5000, 6000, 600);
        h.Foreground = (IntPtr)9;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var w = h.Canvas.Windows[(IntPtr)9];
        // Nothing to wrap around: the zone is empty, so the oversized window
        // keeps the top-left spot even though it cannot fit horizontally.
        Assert.Equal(zx, w.X);
        Assert.Equal(zy, w.Y);
    }

    // ============ Manual cluster groups (step 11) ============

    [Fact]
    public void MoveFocusedWindow_GroupedWindow_MovesTheWholeGroupPreservingOffsets()
    {
        var groups = new ClusterGroupStore();
        groups.CreateGroup(new[] { (IntPtr)7, (IntPtr)8 });
        using var h = new Harness(groups: groups);
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Canvas.SetWindow((IntPtr)8, 6000, 4000, 400, 300);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        var a = h.Canvas.Windows[(IntPtr)7];
        var b = h.Canvas.Windows[(IntPtr)8];
        // The group's top-left lands on the computed spot ...
        Assert.Equal(zx, a.X);
        Assert.Equal(zy + 1000, a.Y);
        Assert.Equal(zx + 1000, b.X);
        Assert.Equal(zy, b.Y);
        // ... and every member keeps its size.
        Assert.Equal(800, a.W);
        Assert.Equal(600, a.H);
        Assert.Equal(400, b.W);
        Assert.Equal(300, b.H);
    }

    [Fact]
    public void MoveFocusedWindow_GroupSpillingPastTheRow_WrapsBelow()
    {
        var groups = new ClusterGroupStore();
        groups.CreateGroup(new[] { (IntPtr)7, (IntPtr)8 });
        using var h = new Harness(groups: groups);
        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        // The pair spans 4000px side by side; an unrelated window in zone 2
        // pushes the landing spot right of itself.
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 2000, 600);
        h.Canvas.SetWindow((IntPtr)8, 7000, 5000, 2000, 600);
        h.Canvas.SetWindow((IntPtr)10, zx + 2000, zy, 2000, 600);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var a = h.Canvas.Windows[(IntPtr)7];
        var b = h.Canvas.Windows[(IntPtr)8];
        // The group would spill past the zone's right edge at that spot, so
        // the pair lands in a fresh row below the zone's window.
        Assert.Equal(zx, a.X);
        Assert.Equal(zy + 605, a.Y);
        Assert.Equal(zx + 2000, b.X);
        Assert.Equal(zy + 605, b.Y);
    }

    [Fact]
    public void MoveFocusedWindow_GroupWithPinnedMember_MovesOnlyTheEligibleOnes()
    {
        var groups = new ClusterGroupStore();
        groups.CreateGroup(new[] { (IntPtr)7, (IntPtr)8, (IntPtr)9 });
        using var h = new Harness(groups: groups);
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Canvas.SetWindow((IntPtr)8, 6000, 5000, 400, 300);
        h.Canvas.SetWindow((IntPtr)9, 7000, 5000, 400, 300);
        h.Canvas.SetPinnedToScreen((IntPtr)9, true);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        Assert.Equal(zx, h.Canvas.Windows[(IntPtr)7].X);
        Assert.Equal(zy, h.Canvas.Windows[(IntPtr)7].Y);
        Assert.Equal(zx + 1000, h.Canvas.Windows[(IntPtr)8].X);
        Assert.Equal(zy, h.Canvas.Windows[(IntPtr)8].Y);
        // The pinned member stays exactly where it was.
        Assert.Equal(7000, h.Canvas.Windows[(IntPtr)9].X);
        Assert.Equal(5000, h.Canvas.Windows[(IntPtr)9].Y);
    }

    [Fact]
    public void MoveFocusedWindow_GroupBelowTwoEligible_FallsBackToTheSingleWindowPath()
    {
        var groups = new ClusterGroupStore();
        groups.CreateGroup(new[] { (IntPtr)7, (IntPtr)8 });
        using var h = new Harness(groups: groups);
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Canvas.SetWindow((IntPtr)8, 6000, 5000, 400, 300);
        h.Canvas.SetPinnedToScreen((IntPtr)8, true);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        Assert.Equal(zx, h.Canvas.Windows[(IntPtr)7].X);
        Assert.Equal(zy, h.Canvas.Windows[(IntPtr)7].Y);
        Assert.Equal(6000, h.Canvas.Windows[(IntPtr)8].X); // pinned member untouched
    }

    [Fact]
    public void MoveFocusedWindow_UngroupedWindow_LeavesGroupsAlone()
    {
        var groups = new ClusterGroupStore();
        groups.CreateGroup(new[] { (IntPtr)7, (IntPtr)8 });
        using var h = new Harness(groups: groups);
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Canvas.SetWindow((IntPtr)8, 6000, 5000, 400, 300);
        h.Canvas.SetWindow((IntPtr)10, 5000, 6000, 200, 200);
        h.Foreground = (IntPtr)10;

        h.Input.RaiseWorkspaceMoveWindow(2);

        var (zx, zy) = WorkingSpaces.DefaultPosition(2);
        Assert.Equal(zx, h.Canvas.Windows[(IntPtr)10].X);
        Assert.Equal(zy, h.Canvas.Windows[(IntPtr)10].Y);
        // The group members did not follow an unrelated window.
        Assert.Equal(5000, h.Canvas.Windows[(IntPtr)7].X);
        Assert.Equal(6000, h.Canvas.Windows[(IntPtr)8].X);
    }

    // ============ Window-move notification (minimap refresh) ============

    [Fact]
    public void MoveFocusedWindow_FiresWindowMovedToZone_WithTheTargetSlot()
    {
        using var h = new Harness();
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(3);

        Assert.Equal(new[] { 3 }, h.MovedSlots);
    }

    [Fact]
    public void MoveFocusedWindow_GroupMove_FiresWindowMovedToZoneOnce()
    {
        var groups = new ClusterGroupStore();
        groups.CreateGroup(new[] { (IntPtr)7, (IntPtr)8 });
        using var h = new Harness(groups: groups);
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Canvas.SetWindow((IntPtr)8, 6000, 5000, 400, 300);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);

        Assert.Equal(new[] { 2 }, h.MovedSlots);
    }

    [Fact]
    public void MoveFocusedWindow_Refusals_DoNotFireWindowMovedToZone()
    {
        using var h = new Harness();
        h.Canvas.SetWindow((IntPtr)7, 5000, 5000, 800, 600);
        h.Canvas.SetPinnedToScreen((IntPtr)7, true);
        h.Foreground = (IntPtr)7;

        h.Input.RaiseWorkspaceMoveWindow(2);  // pinned: refused
        h.Foreground = (IntPtr)99;            // untracked: refused
        h.Input.RaiseWorkspaceMoveWindow(2);
        h.Foreground = (IntPtr)7;
        h.Input.RaiseWorkspaceMoveWindow(9);  // invalid slot: refused

        Assert.Empty(h.MovedSlots);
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
        Assert.Equal(0, y2);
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