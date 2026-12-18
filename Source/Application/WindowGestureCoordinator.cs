using System;
using System.Collections.Generic;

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
    private readonly WindowGestureController _controller = new();

    private IntPtr _target;
    private WindowRect _original;
    private WindowRect _lastApplied;
    private bool _resizing;
    private int _lastCursorX, _lastCursorY;

    public WindowGestureCoordinator(
        Canvas canvas,
        WindowManager wm,
        IInputRouter input,
        TrackedWindowMetadata? metadata,
        WindowRulesStore? rules,
        IWindowApi win32,
        IScreens screens)
    {
        _canvas = canvas;
        _wm = wm;
        _input = input;
        _metadata = metadata;
        _rules = rules;
        _win32 = win32;
        _screens = screens;

        input.AltLeftDownFilter = OnAltLeftDown;
        input.AltRightDownFilter = OnAltRightDown;
        input.WindowGestureMoved += OnGestureMoved;
        input.WindowGestureEnded += OnGestureEnded;
        input.EscPressed += OnEscPressed;
        input.WindowFocused += OnWindowFocused;
        _canvas.WindowRemoved += OnWindowRemoved;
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
    }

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
        _wm.SuspendReconcile = true;
        return true;
    }

    /// <summary>
    /// Screen-space rects of the other tracked windows — the snap targets for
    /// the dragged one. Minimized windows have no meaningful rect and are skipped.
    /// </summary>
    private List<WindowRect> NeighbourRects(IntPtr target)
    {
        var list = new List<WindowRect>();
        foreach (var (hWnd, world) in _canvas.Windows)
        {
            if (hWnd == target) continue;
            if (world.State != WindowState.Normal) continue;
            list.Add(_canvas.WorldToScreen(world));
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

        // Live snap: while dragging, edges click to neighbours with a 5px gap,
        // flush to the screen edges, and a mouse poke against a monitor's top
        // edge maximizes; while resizing, the grabbed edge clicks to the facing
        // neighbour edges (5px gap) and the monitor edges (flush).
        rect = _resizing
            ? WindowSnap.SnapResize(rect.Value, NeighbourRects(_target), _screens,
                _controller.AxisX, _controller.AxisY)
            : WindowSnap.SnapDragged(rect.Value, NeighbourRects(_target), _screens, x, y);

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
    }

    private void OnGestureEnded()
    {
        if (!_controller.IsActive) return;
        IntPtr target = _target;
        bool wasResizing = _resizing;
        var final = _controller.End();
        _target = IntPtr.Zero;
        _resizing = false;

        // The controller's final rect is the free-move one; the snap is what the
        // user saw during the drag, so re-apply it here and keep it on release.
        if (!wasResizing)
            final = WindowSnap.SnapDragged(final, NeighbourRects(target), _screens, _lastCursorX, _lastCursorY);

        _canvas.SetWindowFromScreen(target, final.X, final.Y, final.W, final.H);
        CommitRealWindow(target, wasResizing || final.W != _original.W || final.H != _original.H);
        _wm.SuspendReconcile = false;
    }

    private void CancelGesture()
    {
        if (!_controller.IsActive) return;
        IntPtr target = _target;
        bool wasResizing = _resizing;
        _controller.Cancel();
        _target = IntPtr.Zero;
        _resizing = false;

        // The window may have died mid-gesture (WindowRemoved already fired);
        // in that case there is nothing left to restore.
        if (_canvas.HasWindow(target))
        {
            _canvas.SetWindowFromScreen(target, _original.X, _original.Y, _original.W, _original.H);
            CommitRealWindow(target, wasResizing);
        }
        _wm.SuspendReconcile = false;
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

    /// <summary>
    /// Move the active drag target with a camera jump so it remains at the same
    /// screen position. Resizes and inactive gestures are intentionally ignored.
    /// </summary>
    public void MoveDraggedWindowWithCameraDelta(BookmarkPoint current, BookmarkPoint destination)
    {
        if (!_controller.IsActive || _resizing || !_canvas.Windows.TryGetValue(_target, out var world))
            return;

        world = BookmarkStore.ComputeMoveWindowToBookmark(world, current, destination);
        _canvas.SetWindow(_target, world.X, world.Y, world.W, world.H);
    }
}