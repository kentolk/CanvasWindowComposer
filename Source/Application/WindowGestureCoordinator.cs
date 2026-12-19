using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Routes the global Alt+LMB drag / Alt+RMB resize gestures from the input
/// router into the canvas and window manager. A gesture only starts for a
/// canvas-tracked, non-pinned window whose effective rule does not explicitly
/// pass the combo to the application; Fixed widgets and non-resizable windows
/// are rejected by <see cref="WindowGestureController"/> itself.
/// </summary>
internal sealed class WindowGestureCoordinator : IDisposable
{
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IInputRouter _input;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly WindowRulesStore? _rules;
    private readonly IWindowApi _win32;
    private readonly IScreens _screens;
    private readonly Func<bool> _isShiftPressed;
    private readonly Func<bool> _isCtrlPressed;
    private readonly ClusterGroupStore? _groups;
    private readonly Action<IntPtr>? _pushOverlapLive;
    private readonly WindowGestureController _controller = new();

    private IntPtr _target;
    private WindowRect _original;
    private WindowRect _lastApplied;
    private bool _resizing;
    private int _lastCursorX, _lastCursorY;
    private readonly HashSet<IntPtr> _clusterHwnds = new();
    private readonly Dictionary<IntPtr, WindowRect> _clusterOriginalRects = new();
    private IReadOnlyList<ClusterWindow> _gestureWindows = Array.Empty<ClusterWindow>();
    // Shift held AT grab time picks the BFS cluster gesture; the anti-overlap
    // plow only arms when Shift goes down mid-drag of an already-taken window.
    private bool _shiftAtGrab;

    public WindowGestureCoordinator(
        Canvas canvas,
        WindowManager wm,
        IInputRouter input,
        TrackedWindowMetadata? metadata,
        WindowRulesStore? rules,
        IWindowApi win32,
        IScreens screens,
        Func<bool>? isShiftPressed = null,
        ClusterGroupStore? groups = null,
        Func<bool>? isCtrlPressed = null,
        Action<IntPtr>? pushOverlapLive = null)
    {
        _canvas = canvas;
        _wm = wm;
        _input = input;
        _metadata = metadata;
        _rules = rules;
        _win32 = win32;
        _screens = screens;
        _groups = groups;
        _pushOverlapLive = pushOverlapLive;
        _isShiftPressed = isShiftPressed ?? (() => (PInvoke.GetAsyncKeyState(0x10) & 0x8000) != 0);
        _isCtrlPressed = isCtrlPressed ?? (() => (PInvoke.GetAsyncKeyState(0x11) & 0x8000) != 0);

        input.AltLeftDownFilter = OnAltLeftDown;
        input.AltRightDownFilter = OnAltRightDown;
        input.WindowGestureMoved += OnGestureMoved;
        input.WindowGestureEnded += OnGestureEnded;
        input.EscPressed += OnEscPressed;
        input.WindowFocused += OnWindowFocused;
        _canvas.WindowRemoved += OnWindowRemoved;
        _canvas.CameraChanged += OnCanvasCameraChanged;
    }

    public void Dispose()
    {
        CancelGesture();
        _input.AltLeftDownFilter = null;
        _input.AltRightDownFilter = null;
        _input.WindowGestureMoved -= OnGestureMoved;
        _input.WindowGestureEnded -= OnGestureEnded;
        _input.EscPressed -= OnEscPressed;
        _input.WindowFocused -= OnWindowFocused;
        _canvas.WindowRemoved -= OnWindowRemoved;
        _canvas.CameraChanged -= OnCanvasCameraChanged;
    }

    /// <summary>True while an Alt+LMB drag / Alt+RMB resize gesture is running.</summary>
    public bool IsGestureActive => _controller.IsActive;

    /// <summary>True while an Alt+LMB window-move drag (not an Alt+RMB resize) is running.</summary>
    public bool IsDragGesture => _controller.IsActive && !_resizing;

    /// <summary>Raised when a gesture begins (true) or ends (false). UI thread.</summary>
    public event Action<bool>? GestureActivityChanged;

    /// <summary>
    /// Raised after a gesture ends normally (Esc-cancel excluded) with the
    /// window it acted on — the step-12 anti-overlap push listens here.
    /// UI thread.
    /// </summary>
    public event Action<IntPtr>? GestureCompleted;

    /// <summary>
    /// Raised when a single-window Alt+LMB drag ends while Ctrl is held:
    /// (dragged, onto) where "onto" is the topmost window under the release
    /// cursor, excluding the dragged one. The step-13 tab stacks listen here
    /// and turn the drop into a stack membership change. UI thread.
    /// </summary>
    public event Action<IntPtr, IntPtr>? StackDropRequested;

    private bool OnAltLeftDown(int x, int y) => TryBegin(resize: false, x, y);
    private bool OnAltRightDown(int x, int y) => TryBegin(resize: true, x, y);

    /// <summary>
    /// Returns true when the gesture was accepted (the hook must consume the
    /// button-down); false lets the click reach the application untouched.
    /// </summary>
    private bool TryBegin(bool resize, int x, int y)
    {
        if (!_input.Enabled) return false;
        if (_controller.IsActive) return false;

        IntPtr hWnd = _wm.WindowAt(x, y);
        if (hWnd == IntPtr.Zero || !_canvas.HasWindow(hWnd)) return false;
        if (_canvas.IsPinnedToScreen(hWnd)) return false;
        if (RulesExplicitlyPassMouse(hWnd, resize ? "alt+right" : "alt+left")) return false;

        var (rx, ry, rw, rh) = _win32.GetWindowRect(hWnd);
        var rect = new WindowRect(rx, ry, rw, rh);
        WidgetMode widget = _metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None;
        bool resizable = (_win32.GetWindowStyle(hWnd) & (int)WINDOW_STYLE.WS_THICKFRAME) != 0;

        bool begun = resize
            ? _controller.BeginResize(hWnd, x, y, rect, resizable, widget)
            : _controller.BeginDrag(hWnd, x, y, rect, widget);
        if (!begun) return false;

        _target = hWnd;
        _original = rect;
        _lastApplied = rect;
        _resizing = resize;
        _shiftAtGrab = _isShiftPressed();
        _clusterHwnds.Clear();
        _clusterOriginalRects.Clear();
        _gestureWindows = CurrentScreenWindows();
        if (_isCtrlPressed())
        {
            // Ctrl+Alt+gesture drags the grabbed window alone — the way to
            // pull one window out of its cluster without dissolving anything.
            _clusterHwnds.Add(hWnd);
        }
        else if (_isShiftPressed())
        {
            foreach (IntPtr member in SnapCluster.FindCluster(_gestureWindows, hWnd))
                _clusterHwnds.Add(member);
        }
        else if (!TryAddManualGroup(hWnd))
        {
            // No manual group: windows snapped to this one travel with it —
            // snap-to-neighbour IS the cluster of two (user report step 11).
            // Moved apart, the pair is no longer a cluster.
            foreach (IntPtr member in SnapCluster.FindCluster(_gestureWindows, hWnd))
                _clusterHwnds.Add(member);
        }
        if (_clusterHwnds.Count == 0)
            _clusterHwnds.Add(hWnd);
        foreach (var window in _gestureWindows)
            if (_clusterHwnds.Contains(window.HWnd))
                _clusterOriginalRects[window.HWnd] = window.Rect;
        _wm.SuspendReconcile = true;
        PublishClusterVisuals(Array.Empty<SnapGuide>());
        GestureActivityChanged?.Invoke(true);
        return true;
    }

    /// <summary>
    /// Screen-space rects of the other tracked windows — the snap targets for
    /// the dragged one. Minimized windows have no meaningful rect and are skipped.
    /// </summary>
    private List<WindowRect> NeighbourRects(IntPtr target)
    {
        var list = new List<WindowRect>();
        foreach (var window in _gestureWindows)
        {
            if (window.HWnd == target || _clusterHwnds.Contains(window.HWnd)) continue;
            if (window.State != WindowState.Normal || window.PinnedToScreen || window.WidgetMode == WidgetMode.Fixed) continue;
            list.Add(window.Rect);
        }
        return list;
    }

    private bool RulesExplicitlyPassMouse(IntPtr hWnd, string combo)
    {
        if (_rules is null || _rules.Rules.Count == 0) return false;
        uint pid = _win32.GetWindowProcessId(hWnd);
        var (procName, exe) = _win32.GetProcessInfo(pid);
        string title = _win32.GetWindowTitle(hWnd);
        var effective = WindowRuleMatcher.ResolveEffective(_rules.Rules, procName, exe, title);
        return InputPassPolicy.ExplicitlyPassesMouse(effective, combo);
    }

    private void OnGestureMoved(int x, int y)
    {
        if (!_controller.IsActive) return;
        _lastCursorX = x;
        _lastCursorY = y;
        var rect = _controller.Update(x, y);
        if (rect is null) return;

        if (_clusterHwnds.Count > 1 && !_resizing)
        {
            ApplyClusterMove(rect.Value);
            return;
        }

        if (_clusterHwnds.Count > 1 && _resizing)
        {
            ApplyClusterResize(rect.Value);
            return;
        }

        List<WindowRect> neighbours = NeighbourRects(_target);
        if (_resizing)
        {
            rect = WindowSnap.SnapResize(rect.Value, neighbours, _screens,
                _controller.AxisX, _controller.AxisY);
            SetActiveVisuals(Array.Empty<SnapGuide>());
        }
        else
        {
            var snap = SnapCluster.ComputeSnap(rect.Value, new[] { _target }, ExternalNeighbours());
            var snapped = WindowSnap.SnapDragged(snap.Rect, neighbours, _screens, x, y);
            rect = snapped;
            SetActiveVisuals(snapped == snap.Rect ? snap.Guides : Array.Empty<SnapGuide>());
        }

        // Natural throttle: only push to the real window when the rect changed.
        if (rect.Value.X == _lastApplied.X && rect.Value.Y == _lastApplied.Y &&
            rect.Value.W == _lastApplied.W && rect.Value.H == _lastApplied.H)
            return;

        // A drag normally commits move-only, but a snap that changes the size
        // (the top-edge poke maximizing) has to resize the real window too.
        bool sizeChanged = rect.Value.W != _lastApplied.W || rect.Value.H != _lastApplied.H;
        _lastApplied = rect.Value;
        _canvas.SetWindowFromScreen(_target, rect.Value.X, rect.Value.Y, rect.Value.W, rect.Value.H);
        CommitRealWindow(_target, _resizing || sizeChanged);

        // Anti-overlap plow (step 12 rework): Shift pressed mid-drag of an
        // already-taken single window pushes the overlapping neighbours aside
        // while the drag runs. Shift held AT grab time is the BFS cluster
        // gesture and never arms this.
        if (!_resizing && _clusterHwnds.Count <= 1 && !_shiftAtGrab &&
            _isShiftPressed() && _pushOverlapLive is not null)
            _pushOverlapLive(_target);
    }

    /// <summary>
    /// Manual groups (step 11): a grouped window drags as a group even without
    /// Shift. Members must still be canvas-tracked, non-pinned, non-Fixed and
    /// in Normal state; a group that offers fewer than two eligible members
    /// (including the grabbed root) falls back to the single-window drag and
    /// leaves <see cref="_clusterHwnds"/> empty for the caller to clean up.
    /// </summary>
    private bool TryAddManualGroup(IntPtr hWnd)
    {
        if (_groups is null) return false;
        var group = _groups.GroupOf(hWnd);
        if (group is null) return false;

        _clusterHwnds.Add(hWnd);
        foreach (IntPtr member in group.Members)
        {
            if (_clusterHwnds.Contains(member)) continue;
            if (!_canvas.HasWindow(member)) continue;
            if (_canvas.IsPinnedToScreen(member)) continue;
            if ((_metadata?.GetWidgetMode(member) ?? WidgetMode.None) == WidgetMode.Fixed) continue;
            var window = _gestureWindows.FirstOrDefault(w => w.HWnd == member);
            if (window.HWnd == IntPtr.Zero || window.State != WindowState.Normal) continue;
            _clusterHwnds.Add(member);
        }
        return _clusterHwnds.Count >= 2;
    }

    private IReadOnlyList<ClusterWindow> ExternalNeighbours()
    {
        return _gestureWindows.Where(window =>
            !_clusterHwnds.Contains(window.HWnd) &&
            window.State == WindowState.Normal &&
            !window.PinnedToScreen &&
            window.WidgetMode != WidgetMode.Fixed).ToArray();
    }

    private IReadOnlyList<ClusterWindow> CurrentScreenWindows()
    {
        var windows = SnapCluster.FromCanvas(_canvas, _metadata, screenCoordinates: true);
        var result = new List<ClusterWindow>(windows.Count);
        foreach (var window in windows)
        {
            if (window.State == WindowState.Normal && !window.PinnedToScreen)
            {
                var (x, y, w, h) = _win32.GetWindowRect(window.HWnd);
                if (w > 0 && h > 0)
                    result.Add(window with { Rect = new WindowRect(x, y, w, h) });
                else
                    result.Add(window);
            }
            else
            {
                result.Add(window);
            }
        }
        return result;
    }

    private void ApplyClusterMove(WindowRect movedRoot)
    {
        WindowRect originalBounds = BoundsOf(_clusterOriginalRects.Values);
        int dx = movedRoot.X - _original.X;
        int dy = movedRoot.Y - _original.Y;
        var proposedBounds = new WindowRect(
            originalBounds.X + dx,
            originalBounds.Y + dy,
            originalBounds.W,
            originalBounds.H);
        var snap = SnapCluster.ComputeSnap(proposedBounds, _clusterHwnds, ExternalNeighbours());
        int snapDx = snap.Rect.X - proposedBounds.X;
        int snapDy = snap.Rect.Y - proposedBounds.Y;
        ApplyClusterTranslation(dx + snapDx, dy + snapDy);
        SetActiveVisuals(snap.Guides);
    }

    private void ApplyClusterResize(WindowRect resizedRoot)
    {
        resizedRoot = WindowSnap.SnapResize(
            resizedRoot,
            NeighbourRects(_target),
            _screens,
            _controller.AxisX,
            _controller.AxisY);
        var resized = SnapCluster.ResizeClusterProportional(
            _clusterOriginalRects,
            _target,
            resizedRoot.W,
            resizedRoot.H);
        int dx = resizedRoot.X - _original.X;
        int dy = resizedRoot.Y - _original.Y;
        foreach (var (hWnd, rect) in resized)
        {
            if (!_canvas.HasWindow(hWnd)) continue;
            var moved = new WindowRect(rect.X + dx, rect.Y + dy, rect.W, rect.H);
            _canvas.SetWindowFromScreen(hWnd, moved.X, moved.Y, moved.W, moved.H);
            CommitRealWindow(hWnd, resize: true);
        }
        _lastApplied = resizedRoot;
        PublishClusterVisuals(Array.Empty<SnapGuide>());
    }

    private void ApplyClusterTranslation(int dx, int dy)
    {
        foreach (var (hWnd, rect) in ClusterGroupStore.TranslateGroup(_clusterOriginalRects, dx, dy))
        {
            if (!_canvas.HasWindow(hWnd)) continue;
            _canvas.SetWindowFromScreen(hWnd, rect.X, rect.Y, rect.W, rect.H);
            CommitRealWindow(hWnd);
        }
        _lastApplied = new WindowRect(_original.X + dx, _original.Y + dy, _original.W, _original.H);
    }

    private static WindowRect BoundsOf(IEnumerable<WindowRect> rects)
    {
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var rect in rects)
        {
            left = Math.Min(left, rect.X);
            top = Math.Min(top, rect.Y);
            right = Math.Max(right, rect.X + rect.W);
            bottom = Math.Max(bottom, rect.Y + rect.H);
        }
        return new WindowRect(left, top, right - left, bottom - top);
    }

    private void SetActiveVisuals(IReadOnlyList<SnapGuide> guides)
    {
        PublishClusterVisuals(guides);
    }

    private void PublishClusterVisuals(IReadOnlyList<SnapGuide> guides)
    {
        var worldRects = new List<WorldRect>(_clusterHwnds.Count);
        foreach (IntPtr hWnd in _clusterHwnds)
            if (_canvas.Windows.TryGetValue(hWnd, out var world))
                worldRects.Add(world);

        var worldGuides = new List<SnapGuide>(guides.Count);
        foreach (var guide in guides)
        {
            worldGuides.Add(guide.IsVertical
                ? guide with
                {
                    Position = _canvas.CamX + guide.Position / _canvas.Zoom,
                    Start = _canvas.CamY + guide.Start / _canvas.Zoom,
                    End = _canvas.CamY + guide.End / _canvas.Zoom
                }
                : guide with
                {
                    Position = _canvas.CamY + guide.Position / _canvas.Zoom,
                    Start = _canvas.CamX + guide.Start / _canvas.Zoom,
                    End = _canvas.CamX + guide.End / _canvas.Zoom
                });
        }
        _canvas.SetSnapVisuals(worldGuides, worldRects);
    }

    private void OnGestureEnded()
    {
        if (!_controller.IsActive) return;
        IntPtr target = _target;
        bool wasResizing = _resizing;
        // Captured before FinishGesture clears the cluster set.
        bool singleWindowDrag = _clusterHwnds.Count <= 1;
        var final = _controller.End();

        if (_clusterHwnds.Count > 1)
        {
            if (!wasResizing)
                ApplyClusterMove(final);
            FinishGesture();
            GestureCompleted?.Invoke(target);
            return;
        }

        _target = IntPtr.Zero;
        _resizing = false;

        // Drag snaps are finalized on release. Resize geometry (including any
        // edge snap) was already applied on each mouse-move event; replaying the
        // raw controller rect here would undo that geometry and resize twice.
        if (!wasResizing)
        {
            var snap = SnapCluster.ComputeSnap(final, new[] { target }, ExternalNeighbours());
            final = WindowSnap.SnapDragged(
                snap.Rect, NeighbourRects(target), _screens, _lastCursorX, _lastCursorY);
            SetActiveVisuals(final == snap.Rect ? snap.Guides : Array.Empty<SnapGuide>());

            _canvas.SetWindowFromScreen(target, final.X, final.Y, final.W, final.H);
            CommitRealWindow(target, final.W != _original.W || final.H != _original.H);
        }

        FinishGesture();
        // Resolve the Ctrl-drop BEFORE the landing announcement: the stack must
        // already exist so anti-overlap skips its members (an identical-scale
        // drop is a full overlap otherwise) and the landing sync applies the
        // shared rect to the fresh stack.
        if (singleWindowDrag && !wasResizing && _isCtrlPressed())
            TryRaiseStackDrop(target);
        GestureCompleted?.Invoke(target);
    }

    /// <summary>
    /// Ctrl-drop resolution (step 13): the topmost non-minimized canvas window
    /// under the release cursor, excluding <paramref name="excluded"/>. Zero
    /// when nothing else is under the cursor — the service then no-ops.
    /// </summary>
    private void TryRaiseStackDrop(IntPtr excluded)
    {
        if (excluded == IntPtr.Zero) return;
        var (wx, wy) = _canvas.ScreenToWorld(_lastCursorX, _lastCursorY);
        IntPtr onto = IntPtr.Zero;
        long bestZ = long.MinValue;
        foreach (var (hWnd, world) in _canvas.Windows)
        {
            if (hWnd == excluded) continue;
            if (world.State == WindowState.Minimized) continue;
            if (wx < world.X || wx > world.X + world.W) continue;
            if (wy < world.Y || wy > world.Y + world.H) continue;
            if (world.ZOrder <= bestZ) continue;
            bestZ = world.ZOrder;
            onto = hWnd;
        }
        if (onto == IntPtr.Zero) return;
        StackDropRequested?.Invoke(excluded, onto);
    }

    private void CancelGesture()
    {
        if (!_controller.IsActive) return;
        IntPtr target = _target;
        bool wasResizing = _resizing;
        _controller.Cancel();

        // The window may have died mid-gesture (WindowRemoved already fired);
        // in that case there is nothing left to restore.
        if (_clusterHwnds.Count > 1)
        {
            foreach (var (hWnd, rect) in _clusterOriginalRects)
            {
                if (!_canvas.HasWindow(hWnd)) continue;
                _canvas.SetWindowFromScreen(hWnd, rect.X, rect.Y, rect.W, rect.H);
                CommitRealWindow(hWnd, wasResizing);
            }
        }
        else if (_canvas.HasWindow(target))
        {
            _canvas.SetWindowFromScreen(target, _original.X, _original.Y, _original.W, _original.H);
            CommitRealWindow(target, wasResizing);
        }
        FinishGesture();
    }

    private void FinishGesture()
    {
        _target = IntPtr.Zero;
        _resizing = false;
        _clusterHwnds.Clear();
        _clusterOriginalRects.Clear();
        _gestureWindows = Array.Empty<ClusterWindow>();
        _canvas.SetSnapVisuals(Array.Empty<SnapGuide>(), Array.Empty<WorldRect>());
        _wm.SuspendReconcile = false;
        GestureActivityChanged?.Invoke(false);
    }

    private void CommitRealWindow(IntPtr hWnd, bool resize = false)
    {
        if (resize)
            _wm.ApplyLayout(only: hWnd);   // position + size
        else
            _wm.ReprojectWindow(hWnd);     // move-only, never resize
    }

    private void OnEscPressed() => CancelGesture();

    private void OnWindowFocused(IntPtr hWnd)
    {
        if (_controller.IsActive && hWnd != _target) CancelGesture();
    }

    private void OnWindowRemoved(IntPtr hWnd)
    {
        if (_controller.IsActive && hWnd == _target) CancelGesture();
    }

    private void OnCanvasCameraChanged()
    {
        if (_controller.IsActive)
            _gestureWindows = CurrentScreenWindows();
    }

    public void MoveDraggedWindowWithCamera(CameraPoint current, CameraPoint destination)
    {
        if (!_controller.IsActive || _resizing || !_canvas.Windows.TryGetValue(_target, out var world))
            return;

        var movedRoot = WindowPositionStore.ComputeMoveWindowToBookmark(world, current, destination);
        double dx = movedRoot.X - world.X;
        double dy = movedRoot.Y - world.Y;
        foreach (IntPtr hWnd in _clusterHwnds)
        {
            if (!_canvas.Windows.TryGetValue(hWnd, out var member))
                continue;
            _canvas.SetWindow(hWnd, member.X + dx, member.Y + dy, member.W, member.H);
        }
    }
}