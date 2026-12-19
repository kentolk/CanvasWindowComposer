using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

public class WindowGestureCoordinatorTests : IDisposable
{
    private const int ThickFrame = (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_THICKFRAME;

    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeScreens _screens = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowRulesStore _rules;
    private readonly ClusterGroupStore _groups = new();
    private readonly WindowManager _wm;
    private readonly WindowGestureCoordinator _coordinator;
    private bool _shiftPressed;
    private bool _ctrlPressed;
    private readonly List<IntPtr> _plowCalls = new();

    public WindowGestureCoordinatorTests()
    {
        _rules = new WindowRulesStore(Path.GetTempPath());
        _wm = new WindowManager(_canvas, _api, _config, _input,
            clock: null, vds: null, useAsyncProjection: false,
            rules: _rules, metadata: _metadata);
        _coordinator = new WindowGestureCoordinator(
            _canvas, _wm, _input, _metadata, _rules, _api, _screens, () => _shiftPressed,
            groups: _groups, isCtrlPressed: () => _ctrlPressed,
            pushOverlapLive: _plowCalls.Add);
    }

    public void Dispose()
    {
        _coordinator.Dispose();
        _wm.Dispose();
    }

    private IntPtr AddTrackedWindow(int x = 100, int y = 100, int w = 400, int h = 300,
        int style = ThickFrame, uint pid = 1)
    {
        var hWnd = (IntPtr)42;
        _api.AddWindow(hWnd, x, y, w, h, pid, style, manageable: true, title: "Test");
        _api.HitTest = (_, _) => hWnd;
        _wm.RegisterWindow(hWnd);
        return hWnd;
    }

    // ==================== Alt+LMB drag ====================

    [Fact]
    public void AltLeftDrag_MovesWindowAndCanvas()
    {
        IntPtr hWnd = AddTrackedWindow();

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        Assert.True(_wm.SuspendReconcile);

        _input.RaiseWindowGestureMoved(250, 220);
        Assert.Equal(150, _api.Windows[hWnd].X);
        Assert.Equal(120, _api.Windows[hWnd].Y);
        Assert.Equal(400, _api.Windows[hWnd].W); // drag never resizes
        Assert.Equal(300, _api.Windows[hWnd].H);

        _input.RaiseWindowGestureEnded();
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(150, _canvas.Windows[hWnd].X);
        Assert.Equal(120, _canvas.Windows[hWnd].Y);
    }

    [Fact]
    public void ShiftAltLeftDrag_MovesTheWholeConnectedCluster()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr member = (IntPtr)43;
        _api.AddWindow(member, 305, 100, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(member);
        _api.HitTest = (_, _) => root;
        _shiftPressed = true;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
        Assert.Equal(315, _api.Windows[member].X);
        Assert.Equal(200, _api.Windows[member].W);
    }

    [Fact]
    public void ShiftAltRightResize_ResizesClusterProportionally()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr member = (IntPtr)43;
        _api.AddWindow(member, 305, 100, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(member);
        _api.HitTest = (_, _) => root;
        _shiftPressed = true;

        Assert.True(_input.AltRightDownFilter!(299, 150));
        _input.RaiseWindowGestureMoved(399, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(300, _api.Windows[root].W);
        Assert.Equal(300, _api.Windows[member].W);
        Assert.True(_api.Windows[member].X >= _api.Windows[root].X + _api.Windows[root].W + 5);
    }

    [Fact]
    public void PlainAltLeftDrag_SnappedNeighbourTravelsAlong()
    {
        // Snap-to-neighbour IS the cluster of two (step 11 rework): no Shift
        // and no manual group — the 5px-gap neighbour simply rides along.
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr member = (IntPtr)43;
        _api.AddWindow(member, 305, 100, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(member);
        _api.HitTest = (_, _) => root;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
        Assert.Equal(315, _api.Windows[member].X);
    }

    [Fact]
    public void PlainAltLeftDrag_MovedApartWindowsStaySeparate()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr far = (IntPtr)43;
        _api.AddWindow(far, 600, 100, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(far);
        _api.HitTest = (_, _) => root;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
        Assert.Equal(600, _api.Windows[far].X);
    }

    [Fact]
    public void CtrlAltLeftDrag_MovesOnlyTheGrabbedWindowOutOfTheCluster()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr member = (IntPtr)43;
        _api.AddWindow(member, 305, 100, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(member);
        _api.HitTest = (_, _) => root;
        _ctrlPressed = true;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        // Farther than the 20px snap threshold, so the lone window does not
        // get pulled back onto its neighbour on the way out.
        _input.RaiseWindowGestureMoved(200, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(150, _api.Windows[root].X);
        Assert.Equal(305, _api.Windows[member].X);
    }

    // ==================== Anti-overlap plow (step 12 rework) ====================

    [Fact]
    public void ShiftPressedMidDrag_ArmsTheAntiOverlapPlow()
    {
        IntPtr hWnd = AddTrackedWindow(100, 100, 200, 100);
        _api.HitTest = (_, _) => hWnd;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        Assert.Empty(_plowCalls); // Shift not down yet — no plow

        _shiftPressed = true;
        _input.RaiseWindowGestureMoved(170, 150);
        Assert.Equal(new[] { hWnd }, _plowCalls); // one live push per moved frame
        _input.RaiseWindowGestureEnded();
    }

    [Fact]
    public void ShiftHeldAtGrab_SingleWindowDragNeverArmsThePlow()
    {
        // Shift at grab time is the BFS cluster gesture; the plow only arms
        // when Shift goes down over an already-taken window.
        IntPtr hWnd = AddTrackedWindow(100, 100, 200, 100);
        _api.HitTest = (_, _) => hWnd;
        _shiftPressed = true;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Empty(_plowCalls);
    }

    [Fact]
    public void BookmarkJumpDuringClusterDragMovesAllMembersAlongWithCamera()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr member = (IntPtr)43;
        _api.AddWindow(member, 305, 100, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(member);
        _api.HitTest = (_, _) => root;
        _shiftPressed = true;
        Assert.True(_input.AltLeftDownFilter!(150, 150));

        _coordinator.MoveDraggedWindowWithCamera(
            new CameraPoint("Home", 0, 0, 1),
            new CameraPoint("Bookmark", 500, -250, 1));
        _canvas.SetView(500, -250, 1);
        _canvas.Commit();

        Assert.Equal(600, _canvas.Windows[root].X);
        Assert.Equal(805, _canvas.Windows[member].X);
        Assert.Equal(100, _canvas.WorldToScreen(_canvas.Windows[root]).X);
        Assert.Equal(305, _canvas.WorldToScreen(_canvas.Windows[member]).X);

        _input.RaiseWindowGestureEnded();
    }

    [Fact]
    public void AltLeftDrag_CameraBookmarkJumpKeepsDraggedWindowAtItsScreenPosition()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));

        _coordinator.MoveDraggedWindowWithCamera(
            new CameraPoint("Current", 0, 0, 1),
            new CameraPoint("Bookmark", 500, -250, 1));
        _canvas.SetView(500, -250, 1);
        _canvas.Commit();

        var world = _canvas.Windows[hWnd];
        var projected = _canvas.WorldToScreen(world);
        Assert.Equal(600, world.X);
        Assert.Equal(-150, world.Y);
        Assert.Equal(100, projected.X);
        Assert.Equal(100, projected.Y);
        Assert.Equal(100, _api.Windows[hWnd].X);
        Assert.Equal(100, _api.Windows[hWnd].Y);

        _input.RaiseWindowGestureEnded();
    }

    [Fact]
    public void AltLeftDrag_RejectsFixedWidget()
    {
        IntPtr hWnd = AddTrackedWindow();
        _metadata.Set(hWnd, WidgetMode.Fixed);

        Assert.False(_input.AltLeftDownFilter!(200, 200));
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(100, _api.Windows[hWnd].X);
    }

    [Fact]
    public void AltLeftDrag_RejectsPinnedWindow()
    {
        IntPtr hWnd = AddTrackedWindow();
        _canvas.SetPinnedToScreen(hWnd, true);

        Assert.False(_input.AltLeftDownFilter!(200, 200));
    }

    [Fact]
    public void AltLeftDrag_RejectsUntrackedWindow()
    {
        _api.HitTest = (_, _) => (IntPtr)999; // never registered on the canvas
        Assert.False(_input.AltLeftDownFilter!(200, 200));
    }

    [Fact]
    public void AltLeftDrag_RejectsWhenRuleExplicitlyPassesCombo()
    {
        IntPtr hWnd = AddTrackedWindow();
        _api.Processes[1] = ("photoshop", @"C:\Program Files\Adobe\Photoshop.exe");
        _rules.SetRules(new[]
        {
            new WindowRule { ProcessName = "photoshop", PassMouseCombos = new[] { "alt+left" } }
        });

        Assert.False(_input.AltLeftDownFilter!(200, 200));
        // A rule passing only alt+right must not block the alt+left gesture.
        _rules.SetRules(new[]
        {
            new WindowRule { ProcessName = "photoshop", PassMouseCombos = new[] { "alt+right" } }
        });
        Assert.True(_input.AltLeftDownFilter!(200, 200));
    }

    [Fact]
    public void AltLeftDrag_RejectsWhenRouterDisabled()
    {
        AddTrackedWindow();
        _input.Enabled = false;
        Assert.False(_input.AltLeftDownFilter!(200, 200));
    }

    [Fact]
    public void AltLeftDrag_SnapsToNeighbourWithGap()
    {
        IntPtr hWnd = AddTrackedWindow();                       // (100,100,400,300)
        _api.AddWindow((IntPtr)43, 600, 100, 400, 300, 1, ThickFrame);
        _wm.RegisterWindow((IntPtr)43);

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        // Right edge lands at 598, 2px from the neighbour's left edge (600):
        // the snap pulls it back to 600 - 5 = 595.
        _input.RaiseWindowGestureMoved(298, 200);
        Assert.Equal(195, _api.Windows[hWnd].X);
        Assert.Equal(400, _api.Windows[hWnd].W);

        _input.RaiseWindowGestureEnded();
    }

    [Fact]
    public void AltLeftDrag_TopEdgePoke_Maximizes()
    {
        IntPtr hWnd = AddTrackedWindow();

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        // The poke is mouse-driven: the cursor 5px from the monitor top
        // maximizes the window to the working area.
        _input.RaiseWindowGestureMoved(200, 5);
        Assert.Equal(0, _api.Windows[hWnd].X);
        Assert.Equal(0, _api.Windows[hWnd].Y);
        Assert.Equal(1920, _api.Windows[hWnd].W);
        Assert.Equal(1040, _api.Windows[hWnd].H);

        _input.RaiseWindowGestureEnded();
    }

    [Fact]
    public void AltLeftDrag_WindowTopReachingMonitorEdge_SnapsWithGapWhenCursorIsAway()
    {
        IntPtr hWnd = AddTrackedWindow();

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(200, 108);

        Assert.Equal(100, _api.Windows[hWnd].X);
        Assert.Equal(WindowSnap.GapPx, _api.Windows[hWnd].Y);
        Assert.Equal(400, _api.Windows[hWnd].W);
        Assert.Equal(300, _api.Windows[hWnd].H);

        _input.RaiseWindowGestureEnded();
    }

    [Fact]
    public void AltLeftDrag_LeftEdgeFlush()
    {
        IntPtr hWnd = AddTrackedWindow();

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        // Left edge at -10, within the threshold of the screen left: flush.
        _input.RaiseWindowGestureMoved(90, 200);
        Assert.Equal(0, _api.Windows[hWnd].X);
        Assert.Equal(400, _api.Windows[hWnd].W);

        _input.RaiseWindowGestureEnded();
    }

    // ==================== Manual cluster groups (step 11) ====================

    [Fact]
    public void ManualGroupDrag_WithoutShift_MovesFarApartMembersTogether()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr member = (IntPtr)43;
        _api.AddWindow(member, 5000, 5000, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(member);
        Assert.NotNull(_groups.CreateGroup(new[] { root, member }));
        _api.HitTest = (_, _) => root;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
        // The far-apart member travels by the same delta — the manual group
        // ignores the 5px BFS distance rule.
        Assert.Equal(5010, _api.Windows[member].X);
        Assert.Equal(5000, _api.Windows[member].Y);
        Assert.False(_wm.SuspendReconcile);
    }

    [Fact]
    public void ManualGroup_WithShiftHeld_FallsBackToBfsSingleWindow()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr member = (IntPtr)43;
        _api.AddWindow(member, 5000, 5000, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(member);
        _groups.CreateGroup(new[] { root, member });
        _api.HitTest = (_, _) => root;
        _shiftPressed = true;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
        // With Shift the classic BFS path rules: the far-apart member is not
        // a BFS neighbour, so the drag stays single-window.
        Assert.Equal(5000, _api.Windows[member].X);
    }

    [Fact]
    public void ManualGroup_UntrackedMember_LeavesTheDragSingleWindow()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr ghost = (IntPtr)77; // grouped, but never tracked on the canvas
        _groups.CreateGroup(new[] { root, ghost });
        _api.HitTest = (_, _) => root;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
    }

    [Fact]
    public void ManualGroup_SkipsPinnedMembers()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr pinned = (IntPtr)43;
        _api.AddWindow(pinned, 5000, 5000, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(pinned);
        _canvas.SetPinnedToScreen(pinned, true);
        IntPtr free = (IntPtr)44;
        _api.AddWindow(free, 6000, 5000, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(free);
        _groups.CreateGroup(new[] { root, pinned, free });
        _api.HitTest = (_, _) => root;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
        Assert.Equal(5000, _api.Windows[pinned].X); // pinned stays put
        Assert.Equal(6010, _api.Windows[free].X);   // the eligible member travels
    }

    [Fact]
    public void ManualGroup_SkipsFixedWidgetMembers()
    {
        IntPtr root = AddTrackedWindow(100, 100, 200, 100);
        IntPtr widget = (IntPtr)43;
        _api.AddWindow(widget, 5000, 5000, 200, 100, 1, ThickFrame);
        _wm.RegisterWindow(widget);
        _metadata.Set(widget, WidgetMode.Fixed);
        _groups.CreateGroup(new[] { root, widget });
        _api.HitTest = (_, _) => root;

        Assert.True(_input.AltLeftDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(110, _api.Windows[root].X);
        Assert.Equal(5000, _api.Windows[widget].X);
    }

    // ==================== Alt+RMB resize ====================

    [Fact]
    public void AltRightResize_ResizesWindow()
    {
        IntPtr hWnd = AddTrackedWindow();

        // Grab 50px inside the left edge at the vertical centre band: only the
        // left edge moves, and only by the cursor's delta.
        Assert.True(_input.AltRightDownFilter!(150, 250));
        Assert.True(_wm.SuspendReconcile);

        _input.RaiseWindowGestureMoved(200, 250);
        Assert.Equal(150, _api.Windows[hWnd].X);
        Assert.Equal(100, _api.Windows[hWnd].Y);
        Assert.Equal(350, _api.Windows[hWnd].W);
        Assert.Equal(300, _api.Windows[hWnd].H);

        _input.RaiseWindowGestureEnded();
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(350, _canvas.Windows[hWnd].W);
    }

    [Fact]
    public void AltRightResize_GrabLeftEdgeCenter_ResizesOnlyThatEdge()
    {
        IntPtr hWnd = AddTrackedWindow();

        // Grab the middle of the left edge: the left edge follows the cursor's
        // delta, the top and bottom edges stay put.
        Assert.True(_input.AltRightDownFilter!(100, 250));

        _input.RaiseWindowGestureMoved(200, 250);
        Assert.Equal(200, _api.Windows[hWnd].X);
        Assert.Equal(100, _api.Windows[hWnd].Y);
        Assert.Equal(300, _api.Windows[hWnd].W);
        Assert.Equal(300, _api.Windows[hWnd].H);

        _input.RaiseWindowGestureMoved(50, 250);
        Assert.Equal(50, _api.Windows[hWnd].X);
        Assert.Equal(450, _api.Windows[hWnd].W);
        Assert.Equal(300, _api.Windows[hWnd].H);
    }

    [Fact]
    public void AltRightResize_GrabTopLeftCorner_ResizesBothAxes()
    {
        IntPtr hWnd = AddTrackedWindow();

        Assert.True(_input.AltRightDownFilter!(100, 100));

        _input.RaiseWindowGestureMoved(150, 150);
        Assert.Equal(150, _api.Windows[hWnd].X);
        Assert.Equal(150, _api.Windows[hWnd].Y);
        Assert.Equal(350, _api.Windows[hWnd].W);
        Assert.Equal(250, _api.Windows[hWnd].H);
    }

    [Fact]
    public void AltRightResize_RightEdgeOntoNeighbour_SnapsWithGap()
    {
        IntPtr hWnd = AddTrackedWindow();                       // (100,100,400,300)
        _api.AddWindow((IntPtr)43, 600, 100, 400, 300, 1, ThickFrame);
        _wm.RegisterWindow((IntPtr)43);

        // Grab the middle of the right edge (Max-X, Centre-Y).
        Assert.True(_input.AltRightDownFilter!(500, 250));

        // Dragging the right edge to 580 leaves it 15px from the snap target
        // (600 - 5 = 595): within the 20px threshold, so it snaps to 595.
        _input.RaiseWindowGestureMoved(580, 250);
        Assert.Equal(100, _api.Windows[hWnd].X);
        Assert.Equal(495, _api.Windows[hWnd].W);

        _input.RaiseWindowGestureEnded();
    }

    [Fact]
    public void AltRightResize_ReleaseDoesNotReapplyRawRectOrSnap()
    {
        IntPtr hWnd = AddTrackedWindow();
        _api.AddWindow((IntPtr)43, 600, 100, 400, 300, 1, ThickFrame);
        _wm.RegisterWindow((IntPtr)43);

        Assert.True(_input.AltRightDownFilter!(500, 250));
        _input.RaiseWindowGestureMoved(580, 250);
        var appliedRect = _api.GetWindowRect(hWnd);
        int invalidationsDuringResize = _api.InvalidatedWindows.Count;

        _input.RaiseWindowGestureEnded();

        Assert.Equal((100, 100, 495, 300), appliedRect);
        Assert.Equal(appliedRect, _api.GetWindowRect(hWnd));
        Assert.Equal(invalidationsDuringResize, _api.InvalidatedWindows.Count);
    }

    [Fact]
    public void AltRightResize_RejectsNonResizableWindow()
    {
        AddTrackedWindow(style: 0); // no WS_THICKFRAME
        Assert.False(_input.AltRightDownFilter!(150, 150));
    }

    [Fact]
    public void AltRightResize_RejectsWhenRuleExplicitlyPassesCombo()
    {
        IntPtr hWnd = AddTrackedWindow();
        _api.Processes[1] = ("blender", @"C:\blender.exe");
        _rules.SetRules(new[]
        {
            new WindowRule { ProcessName = "blender", PassMouseCombos = new[] { "alt+right" } }
        });

        Assert.False(_input.AltRightDownFilter!(150, 150));
    }

    // ==================== Cancellation ====================

    [Fact]
    public void Esc_CancelsAndRestoresOriginalRect()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(250, 220);

        _input.RaiseEscPressed();
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(100, _api.Windows[hWnd].X);
        Assert.Equal(100, _api.Windows[hWnd].Y);
        Assert.Equal(100, _canvas.Windows[hWnd].X);
    }

    [Fact]
    public void GestureCompleted_FiresWithTarget_OnNormalEnd_Only()
    {
        IntPtr hWnd = AddTrackedWindow();
        int count = 0;
        IntPtr lastTarget = IntPtr.Zero;
        _coordinator.GestureCompleted += h => { count++; lastTarget = h; };

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(250, 220);
        _input.RaiseWindowGestureEnded();
        Assert.Equal(1, count);
        Assert.Equal(hWnd, lastTarget);

        // A cancelled gesture (Esc) must not announce completion.
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(300, 260);
        _input.RaiseEscPressed();
        Assert.Equal(1, count);
    }

    // ==================== Ctrl-drop stack requests (step 13) ====================

    [Fact]
    public void StackDropRequested_FiresOnCtrlDropOntoAnotherWindow()
    {
        IntPtr dragged = AddTrackedWindow(0, 0, 200, 200);
        IntPtr onto = (IntPtr)43;
        _api.AddWindow(onto, 120, 120, 200, 200, 1, ThickFrame);
        _wm.RegisterWindow(onto);
        _api.HitTest = (_, _) => dragged;
        _ctrlPressed = true;

        IntPtr dropDragged = IntPtr.Zero, dropOnto = IntPtr.Zero;
        _coordinator.StackDropRequested += (a, b) => { dropDragged = a; dropOnto = b; };

        // Grab inside the dragged window and release over the overlap with the
        // other window: the topmost non-dragged window under the cursor is the
        // drop target.
        Assert.True(_input.AltLeftDownFilter!(100, 100));
        _input.RaiseWindowGestureMoved(200, 200);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(dragged, dropDragged);
        Assert.Equal(onto, dropOnto);
    }

    [Fact]
    public void StackDropRequested_Fires_Before_GestureCompleted_OnCtrlDrop()
    {
        IntPtr dragged = AddTrackedWindow(0, 0, 200, 200);
        IntPtr onto = (IntPtr)43;
        _api.AddWindow(onto, 120, 120, 200, 200, 1, ThickFrame);
        _wm.RegisterWindow(onto);
        _api.HitTest = (_, _) => dragged;
        _ctrlPressed = true;

        // Landing listeners (anti-overlap, tab-stack rect sync) run on
        // GestureCompleted; the drop must resolve first so an identical-scale
        // overlap is recognized as a stack instead of pushed apart.
        var order = new List<string>();
        _coordinator.StackDropRequested += (_, _) => order.Add("drop");
        _coordinator.GestureCompleted += _ => order.Add("completed");

        Assert.True(_input.AltLeftDownFilter!(100, 100));
        _input.RaiseWindowGestureMoved(200, 200);
        _input.RaiseWindowGestureEnded();

        Assert.Equal(new[] { "drop", "completed" }, order);
    }

    [Fact]
    public void StackDropRequested_DoesNotFire_WithoutCtrl_OrOnResize_OrOnEmptyCanvas()
    {
        IntPtr dragged = AddTrackedWindow(0, 0, 200, 200);
        _api.AddWindow((IntPtr)43, 120, 120, 200, 200, 1, ThickFrame);
        _wm.RegisterWindow((IntPtr)43);
        _api.HitTest = (_, _) => dragged;

        int count = 0;
        _coordinator.StackDropRequested += (_, _) => count++;

        // No Ctrl: an ordinary drag never turns into a stack drop.
        Assert.True(_input.AltLeftDownFilter!(100, 100));
        _input.RaiseWindowGestureMoved(200, 200);
        _input.RaiseWindowGestureEnded();
        Assert.Equal(0, count);

        // Ctrl held but a resize gesture: resizing is not a drop.
        _ctrlPressed = true;
        Assert.True(_input.AltRightDownFilter!(150, 150));
        _input.RaiseWindowGestureMoved(160, 150);
        _input.RaiseWindowGestureEnded();
        Assert.Equal(0, count);

        // Ctrl + drag onto empty canvas: nothing to stack onto.
        Assert.True(_input.AltLeftDownFilter!(50, 50));
        _input.RaiseWindowGestureMoved(900, 900);
        _input.RaiseWindowGestureEnded();
        Assert.Equal(0, count);
    }

    [Fact]
    public void WindowRemoved_CancelsGesture()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(250, 220);

        _canvas.RemoveWindow(hWnd); // fires WindowRemoved -> cancel
        Assert.False(_wm.SuspendReconcile);
        Assert.False(_canvas.HasWindow(hWnd));
    }

    [Fact]
    public void FocusLoss_CancelsGesture()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(250, 220);

        _input.RaiseWindowFocused((IntPtr)777);
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(100, _api.Windows[hWnd].X);
    }

    [Fact]
    public void FocusOnGestureTarget_DoesNotCancel()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowFocused(hWnd);

        _input.RaiseWindowGestureMoved(250, 220);
        Assert.True(_wm.SuspendReconcile);
        Assert.Equal(150, _api.Windows[hWnd].X);
    }
}