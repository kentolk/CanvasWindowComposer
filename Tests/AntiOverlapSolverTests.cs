using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

public class AntiOverlapSolverTests
{
    private static IntPtr H(int n) => (IntPtr)n;

    private static WorldRect R(double x, double y, double w = 100, double h = 100) =>
        new() { X = x, Y = y, W = w, H = h };

    private static bool Intersects(WorldRect a, WorldRect b) =>
        a.X < b.X + b.W && a.X + a.W > b.X &&
        a.Y < b.Y + b.H && a.Y + a.H > b.Y;

    // ==================== Basic push ====================

    [Fact]
    public void LandingOnNeighbour_PushesItToTheExactGap()
    {
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = R(50, 0),   // overlaps the right half of window 1
        };

        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5);

        Assert.NotNull(moved);
        Assert.Single(moved!);
        Assert.True(moved.ContainsKey(H(2)));
        Assert.False(moved.ContainsKey(H(1)));   // the landing window never moves

        // Window 2's centre is right of window 1's: pushed right until the
        // separation is exactly the gap.
        Assert.Equal(105, moved[H(2)].X, 6);
        Assert.Equal(0, moved[H(2)].Y, 6);
        Assert.Equal(5, moved[H(2)].X - (windows[H(1)].X + windows[H(1)].W), 6);
        Assert.False(Intersects(moved[H(2)], windows[H(1)]));
    }

    [Fact]
    public void Push_DirectionPointsAwayFromTheObstacleCentre()
    {
        // Window 2 sits left of window 1 — the push must go further left.
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(100, 0),
            [H(2)] = R(60, 0),
        };

        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5);

        Assert.NotNull(moved);
        // overlapX = 60, so the shift is -(60 + 5): window 2 lands at -5.
        Assert.Equal(-5, moved![H(2)].X, 6);
        Assert.Equal(5, windows[H(1)].X - (moved[H(2)].X + moved[H(2)].W), 6);
    }

    [Fact]
    public void ShortestAxis_Wins_TheOtherAxisStaysPut()
    {
        // X overlap is 10 (shift 15), Y overlap is 20 (shift 25) — X is
        // shorter, so only X moves.
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = R(90, -80),
        };

        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5);

        Assert.NotNull(moved);
        Assert.Equal(105, moved![H(2)].X, 6);
        Assert.Equal(-80, moved[H(2)].Y, 6);   // untouched
        Assert.False(Intersects(moved[H(2)], windows[H(1)]));
    }

    [Fact]
    public void AxisTie_GoesToX()
    {
        // Equal overlaps on both axes (40 each) — the tie must break
        // deterministically in favour of X.
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0, 100, 100),
            [H(2)] = R(60, 60, 100, 100),
        };

        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5);

        Assert.NotNull(moved);
        Assert.Equal(105, moved![H(2)].X, 6);   // 60 + 40 + 5
        Assert.Equal(60, moved[H(2)].Y, 6);     // Y did not move
    }

    // ==================== Cascade ====================

    [Fact]
    public void Cascade_PushesNeighboursUpToTheCap()
    {
        // A chain: 1 lands on 2; pushing 2 into 3 pushes 3 into 4; the cap
        // (3 neighbours) stops before 4 moves.
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = R(90, 0),
            [H(3)] = R(190, 0),
            [H(4)] = R(280, 0),
            [H(5)] = R(370, 0),
        };

        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5);

        Assert.NotNull(moved);
        Assert.Equal(3, moved!.Count);
        Assert.True(moved.ContainsKey(H(2)));
        Assert.True(moved.ContainsKey(H(3)));
        Assert.True(moved.ContainsKey(H(4)));
        Assert.False(moved.ContainsKey(H(5)));   // beyond the cap
        Assert.Equal(105, moved[H(2)].X, 6);
        Assert.Equal(210, moved[H(3)].X, 6);
        Assert.Equal(315, moved[H(4)].X, 6);
    }

    [Fact]
    public void Cascade_WithCapOne_MovesOnlyTheFirstNeighbour()
    {
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = R(90, 0),
            [H(3)] = R(190, 0),
        };

        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5, maxCascade: 1);

        Assert.NotNull(moved);
        Assert.Single(moved!);
        Assert.True(moved.ContainsKey(H(2)));
        Assert.Equal(105, moved[H(2)].X, 6);
    }

    // ==================== Ignored windows ====================

    [Fact]
    public void PinnedMinimizedAndMaximizedWindows_AreNeitherPushedNorObstacles()
    {
        var pinned = R(50, 0);
        pinned.PinnedToScreen = true;
        var minimized = R(60, 0);
        minimized.State = WindowState.Minimized;
        var maximized = R(70, 0);
        maximized.State = WindowState.Maximized;
        var zeroSized = R(80, 0, 0, 100);

        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = pinned,
            [H(3)] = minimized,
            [H(4)] = maximized,
            [H(5)] = zeroSized,
        };

        // Nothing pushable overlaps the root — the result is null, and none
        // of the ignored windows is reported as moved.
        Assert.Null(AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5));
    }

    [Fact]
    public void PinnedRoot_IsRefused()
    {
        var pinnedRoot = R(0, 0);
        pinnedRoot.PinnedToScreen = true;
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = pinnedRoot,
            [H(2)] = R(50, 0),
        };

        Assert.Null(AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5));
    }

    // ==================== Degenerate inputs ====================

    [Fact]
    public void NegativeCoordinates_WorkLikePositiveOnes()
    {
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(-500, -500),
            [H(2)] = R(-480, -500),
        };

        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5);

        Assert.NotNull(moved);
        // overlapX = 80 -> shift 85 right: -480 + 85 = -395.
        Assert.Equal(-395, moved![H(2)].X, 6);
        Assert.Equal(5, moved[H(2)].X - (windows[H(1)].X + windows[H(1)].W), 6);
    }

    [Fact]
    public void EmptyOrDisjointWindows_ReturnNull()
    {
        Assert.Null(AntiOverlapSolver.ComputePushes(
            new Dictionary<IntPtr, WorldRect>(), H(1), gap: 5));

        var disjoint = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = R(500, 500),
        };
        Assert.Null(AntiOverlapSolver.ComputePushes(disjoint, H(1), gap: 5));
    }

    [Fact]
    public void UnknownRoot_ReturnsNull()
    {
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = R(50, 0),
        };
        Assert.Null(AntiOverlapSolver.ComputePushes(windows, H(99), gap: 5));
    }

    [Fact]
    public void NegativeGapAndCap_AreClampedNotCrashed()
    {
        var windows = new Dictionary<IntPtr, WorldRect>
        {
            [H(1)] = R(0, 0),
            [H(2)] = R(50, 0),
        };

        // gap 0: the neighbour only needs to stop overlapping.
        var moved = AntiOverlapSolver.ComputePushes(windows, H(1), gap: -5);
        Assert.NotNull(moved);
        Assert.Equal(100, moved![H(2)].X, 6);

        // cap 0: nothing is allowed to move.
        Assert.Null(AntiOverlapSolver.ComputePushes(windows, H(1), gap: 5, maxCascade: -3));
    }
}

public sealed class AntiOverlapServiceTests : IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeClock _clock = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowManager _wm;
    private readonly AntiOverlapService _service;
    private int _nextHandle = 40;

    public AntiOverlapServiceTests()
    {
        _config.EnableAntiOverlap = true;
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock, useAsyncProjection: false);
        _service = new AntiOverlapService(_canvas, _wm, _config, _metadata);
    }

    public void Dispose()
    {
        _service.Dispose();
        _wm.Dispose();
    }

    private IntPtr AddWindow(int x = 100, int y = 100, int w = 400, int h = 300)
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        _api.AddWindow(hWnd, x, y, w, h, pid: 1, manageable: true, title: "Test");
        return hWnd;
    }

    [Fact]
    public void FlagOff_DoesNothing()
    {
        _config.EnableAntiOverlap = false;
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr neighbour = AddWindow(50, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(neighbour, 50, 0, 100, 100);

        _service.NotifyLanded(root);

        Assert.Equal(50, _canvas.Windows[neighbour].X, 6);
        Assert.False(_service.CanUndo);
    }

    [Fact]
    public void NotifyLanded_PushesTheOverlappingNeighbour()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr neighbour = AddWindow(50, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(neighbour, 50, 0, 100, 100);

        _service.NotifyLanded(root);

        Assert.Equal(105, _canvas.Windows[neighbour].X, 6);
        Assert.True(_service.CanUndo);
    }

    [Fact]
    public void Push_DuringASuspendedGesture_KeepsTheSuspensionArmed()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr neighbour = AddWindow(50, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(neighbour, 50, 0, 100, 100);

        // The live Shift-plow hook fires mid-drag, when the gesture owns the
        // suspension; the push (and its undo) must not disarm it, or the
        // drag's own LOCATIONCHANGE feedback leaks into reconcile.
        _wm.SuspendReconcile = true;
        _service.NotifyLanded(root);

        Assert.Equal(105, _canvas.Windows[neighbour].X, 6);
        Assert.True(_wm.SuspendReconcile);

        _service.UndoLastPush();

        Assert.Equal(50, _canvas.Windows[neighbour].X, 6);
        Assert.True(_wm.SuspendReconcile);
    }

    [Fact]
    public void PinnedNeighbour_IsNotPushed()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr pinned = AddWindow(50, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(pinned, 50, 0, 100, 100);
        _canvas.SetPinnedToScreen(pinned, true);

        _service.NotifyLanded(root);

        Assert.Equal(50, _canvas.Windows[pinned].X, 6);
        Assert.False(_service.CanUndo);
    }

    [Fact]
    public void SkipWindowPredicate_KeepsOwnedWindowsOutOfTheSolver()
    {
        // Step 13: tab-stack members share one rect by design — the skip
        // predicate keeps them out of the candidate set entirely.
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr stacked = AddWindow(50, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(stacked, 50, 0, 100, 100);

        using var svc = new AntiOverlapService(_canvas, _wm, _config,
            skipWindow: h => h == stacked);
        svc.NotifyLanded(root);

        Assert.Equal(50, _canvas.Windows[stacked].X);
        Assert.Equal(0, _canvas.Windows[root].X);
    }

    [Fact]
    public void FixedWidgetNeighbour_IsNotPushed()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr fixedWidget = AddWindow(50, 0, 100, 100);
        _metadata.Set(fixedWidget, WidgetMode.Fixed);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(fixedWidget, 50, 0, 100, 100);

        _service.NotifyLanded(root);

        Assert.Equal(50, _canvas.Windows[fixedWidget].X, 6);
        Assert.False(_service.CanUndo);
    }

    [Fact]
    public void WindowRegistration_TriggersThePushForTheNewWindow()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        _wm.RegisterWindow(root);

        // The new window lands on top of the existing one: it is the root of
        // the push, so the existing window moves away.
        IntPtr fresh = AddWindow(50, 0, 100, 100);
        _wm.RegisterWindow(fresh);

        Assert.Equal(-55, _canvas.Windows[root].X, 6);
        Assert.True(_service.CanUndo);
    }

    [Fact]
    public void UndoLastPush_RestoresThePrePushRects()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr neighbour = AddWindow(50, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(neighbour, 50, 0, 100, 100);

        _service.NotifyLanded(root);
        Assert.Equal(105, _canvas.Windows[neighbour].X, 6);

        _service.UndoLastPush();
        Assert.Equal(50, _canvas.Windows[neighbour].X, 6);
        Assert.False(_service.CanUndo);

        // The snapshot is consumed: a second undo changes nothing.
        _service.UndoLastPush();
        Assert.Equal(50, _canvas.Windows[neighbour].X, 6);
    }

    [Fact]
    public void Undo_OnlyRevertsTheLatestPush_AndOnlyMovedWindows()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr a = AddWindow(90, 0, 100, 100);
        IntPtr b = AddWindow(1000, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(a, 90, 0, 100, 100);
        _canvas.SetWindow(b, 1000, 0, 100, 100);

        // First push: A moves out from under the root; B is far away and
        // stays untouched.
        _service.NotifyLanded(root);
        Assert.Equal(105, _canvas.Windows[a].X, 6);
        Assert.Equal(1000, _canvas.Windows[b].X, 6);

        // The user drags A and B next to each other by hand, then lands A
        // again: only B moves and the snapshot now covers B alone.
        _canvas.SetWindow(a, 190, 0, 100, 100);
        _canvas.SetWindow(b, 280, 0, 100, 100);
        _service.NotifyLanded(a);
        Assert.Equal(295, _canvas.Windows[b].X, 6);

        _service.UndoLastPush();
        Assert.Equal(280, _canvas.Windows[b].X, 6);   // B is back
        Assert.Equal(190, _canvas.Windows[a].X, 6);   // A is NOT clobbered
    }

    [Fact]
    public void Dispose_StopsResponding()
    {
        IntPtr root = AddWindow(0, 0, 100, 100);
        IntPtr neighbour = AddWindow(50, 0, 100, 100);
        _canvas.SetWindow(root, 0, 0, 100, 100);
        _canvas.SetWindow(neighbour, 50, 0, 100, 100);
        _service.Dispose();

        _service.NotifyLanded(root);

        Assert.Equal(50, _canvas.Windows[neighbour].X, 6);
    }
}