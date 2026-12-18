using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Ctrl+Alt+Arrow to glide the camera to the neighbouring window, Ctrl+Alt+G to
/// lay the canvas out in a grid.
///
/// Owns the frame timer that drives <see cref="CameraAnimator"/>. Panning
/// normally gets its smoothness from the overview overlay's live DWM thumbnails,
/// but a navigation jump has no overlay up, so this has to push real windows
/// itself every frame — via the async projection worker, which coalesces to the
/// latest batch and keeps the UI thread free.
/// </summary>
internal sealed class CanvasNavigator : IDisposable
{
    /// <summary>~60fps. The animation is short, so this timer runs in bursts.</summary>
    private const int FrameIntervalMs = 16;

    /// <summary>How often the edge watch samples the cursor and button state.</summary>
    private const int EdgePollMs = 50;

    /// <summary>
    /// How close to the edge counts. Deliberately tiny: the pointer stops at
    /// Right-1 when you shove it into the edge, so this catches a deliberate
    /// push without firing on a merely nearby cursor.
    /// </summary>
    private const int EdgeThresholdPx = 2;

    /// <summary>Hold time before the first advance, and the gap between repeats.</summary>
    private const long EdgeDwellMs = 400;
    private const long EdgeRepeatMs = 700;
    private const int KeyStateDownBit = 0x8000;

    /// <summary>
    /// How much of a monitor a window must cover for Ctrl+Alt+middle-click to
    /// centre it. Below this the window is off to one side rather than filling
    /// the view, and centring it would be a jump rather than a tidy-up.
    /// </summary>
    private const double MinCoverageToCenter = 0.7;


    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IScreens _screens;
    private readonly IInputRouter _input;
    private readonly IWindowApi _win32;
    private readonly IAppConfig _config;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly Func<bool>? _spatialNavigationAllowed;

    private readonly CameraAnimator _animator;
    private readonly WindowLayoutActions _layout;
    private readonly IClock _clock;
    private readonly BookmarkStore _bookmarks;
    private readonly Action<BookmarkPoint, BookmarkPoint>? _moveDraggedWindowWithCamera;
    private NavTarget? _spatialOrigin;
    private readonly Timer _frameTimer;
    private readonly Timer _edgeTimer;
    private readonly EdgeTrigger _edgeTrigger = new(EdgeDwellMs, EdgeRepeatMs);


    public CanvasNavigator(
        Canvas canvas,
        WindowManager wm,
        IInputRouter input,
        IWindowApi win32,
        IScreens screens,
        IAppConfig config,
        IClock? clock = null,
        TrackedWindowMetadata? metadata = null,
        BookmarkStore? bookmarks = null,
        Action<BookmarkPoint, BookmarkPoint>? moveDraggedWindowWithCamera = null,
        Func<bool>? spatialNavigationAllowed = null)
    {

        _canvas = canvas;
        _wm = wm;
        _screens = screens;
        _input = input;
        _win32 = win32;
        _config = config;
        _metadata = metadata;
        _spatialNavigationAllowed = spatialNavigationAllowed;
        _clock = clock ?? SystemClock.Instance;
        _bookmarks = bookmarks ?? new BookmarkStore();
        _moveDraggedWindowWithCamera = moveDraggedWindowWithCamera;
        _animator = new CameraAnimator(canvas, clock);
        _layout = new WindowLayoutActions(canvas, metadata);

        _frameTimer = new Timer { Interval = FrameIntervalMs };
        _frameTimer.Tick += OnFrame;

        _edgeTimer = new Timer { Interval = EdgePollMs };
        _edgeTimer.Tick += OnEdgeTick;
        ApplyEdgeConfig();
        config.Changed += OnConfigChanged;


        input.NavigateHotkey += OnNavigate;
        input.ArrangeGridHotkey += OnArrangeGrid;
        input.CenterRequested += OnCenterRequested;
        input.FitWindowHotkey += OnFitWindow;
        input.FillFreeSpaceRequested += OnFillFreeSpaceRequested;
        input.PseudoFullscreenHotkey += OnPseudoFullscreen;
        input.NudgeRequested += OnNudge;
        input.BookmarkJump += OnBookmarkJump;
        input.BookmarkSave += OnBookmarkSave;
        input.HomeToggle += OnHomeToggle;
        input.SpatialNavigateHotkey += OnSpatialNavigate;
        input.WindowFocused += OnSpatialFocusChanged;

        wm.WindowRegistered += OnWindowRegistered;
        canvas.WindowRemoved += OnSpatialWindowRemoved;
        canvas.PinnedChanged += OnSpatialWindowPinnedChanged;

    }

    /// <summary>Lay out the grid and frame the window that was most recently in front.</summary>
    public void ArrangeGrid()
    {
        var work = _screens.PrimaryWorkingArea;
        // Read per-arrange rather than cached, so editing GridColumns in
        // config.ini applies on the next Ctrl+Alt+G with no restart.
        var cells = GridArranger.Arrange(_canvas, _config.GridColumns, work.Width, work.Height, _wm.IsGridEligible);


        if (cells.Count == 0) return;

        var front = GridArranger.FrontMostCell(_canvas, cells);
        var (camX, camY) = GridArranger.CameraForCell(front, work.Width, work.Height);

        // Snap rather than glide: everything moved at once, so an eased camera
        // on top would just muddy an already-large visual change.
        _animator.Cancel();
        _frameTimer.Stop();
        _wm.SuspendReconcile = true;
        _canvas.SetCamera(camX, camY);


        // ApplyLayout, not Commit: the grid is a layout change, so the cell sizes
        // have to reach the real windows. Commit projects move-only.
        _wm.ApplyLayout();
        _wm.SuspendReconcile = false;
    }


    private void OnArrangeGrid()
    {
        ArrangeGrid();
    }

    /// <summary>
    /// Alt+M: fit the OS-focused window to its monitor's working area. No
    /// focus means no target — the action does nothing rather than guessing a
    /// window by ZOrder stamp. The camera is never touched, so repeated
    /// presses only toggle the focused window's rect.
    /// </summary>
    private void OnFitWindow()
    {
        IntPtr target = _win32.GetForegroundWindow();
        if (target == IntPtr.Zero) return;
        if (!_canvas.HasWindow(target)) return;
        ApplyLayoutAction(() => _layout.ToggleFit(_screens, target));
    }

    /// <summary>
    /// Shift+Alt+middle-click: stretch the window under the cursor into the
    /// largest free rect on its monitor, or teleport it to the nearest
    /// neighbour-adjacent spot (taking that neighbour's size) when the free
    /// rect is smaller than 400x300. Untracked windows are left alone — the
    /// action is a canvas layout change, and an untracked window has no canvas
    /// state to change.
    /// </summary>
    private void OnFillFreeSpaceRequested(int screenX, int screenY)
    {
        IntPtr target = _wm.WindowAt(screenX, screenY);
        if (target == IntPtr.Zero) return;
        ApplyLayoutAction(() => _layout.StretchOrTeleport(_screens, target));
    }

    /// <summary>
    /// Ctrl+Alt+F: pseudo-fullscreen the front-most tracked window — it covers
    /// the monitor's full bounds until the next camera change auto-exits it.
    /// Same front-most signal as Alt+M: the canvas ZOrder stamp.
    /// </summary>
    private void OnPseudoFullscreen()
    {
        IntPtr target = WindowLayoutActions.FrontMostTracked(_canvas);
        if (target == IntPtr.Zero) return;
        ApplyLayoutAction(() => _layout.TogglePseudoFullscreen(_screens, target));
    }

    /// <summary>
    /// Shift+Ctrl+Alt+Arrow: nudge the front-most tracked window by 40 screen
    /// pixels in the pressed direction.
    /// </summary>
    private void OnNudge(NavDirection direction)
    {
        IntPtr target = WindowLayoutActions.FrontMostTracked(_canvas);
        if (target == IntPtr.Zero) return;
        ApplyLayoutAction(() => WindowLayoutActions.NudgeWindow(_canvas, target, direction));
    }

    private void OnBookmarkJump(int slot)
    {
        BookmarkPoint? point = _bookmarks.GetBookmark(slot.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (point is not null)
            JumpToPoint(point, moveDraggedWindow: true);
    }

    private void OnBookmarkSave(int slot)
    {
        _bookmarks.SaveBookmark(
            slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"Bookmark {slot}",
            _canvas.CamX,
            _canvas.CamY,
            _canvas.Zoom);
    }

    private void OnHomeToggle()
    {
        JumpToPoint(_bookmarks.ToggleHome(_canvas.CamX, _canvas.CamY, _canvas.Zoom),
            moveDraggedWindow: true);
    }

    private void OnSpatialNavigate(NavDirection direction)
    {
        if (_spatialNavigationAllowed is not null && !_spatialNavigationAllowed())
            return;

        NavTarget origin = GetSpatialOrigin();
        var targets = new List<NavTarget>(_canvas.Windows.Count + _bookmarks.Anchors.Count);
        foreach (var (hWnd, world) in _canvas.Windows)
        {
            WidgetMode widgetMode = _metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None;
            targets.Add(new NavTarget(
                hWnd, null, world.X, world.Y, world.W, world.H, false,
                world.State == WindowState.Minimized,
                world.PinnedToScreen,
                widgetMode,
                _metadata?.IsExcludedFromNavigation(hWnd) ?? false));
        }

        foreach (var anchor in _bookmarks.Anchors)
            targets.Add(new NavTarget(IntPtr.Zero, anchor.Id, anchor.X, anchor.Y, 0, 0, true));

        NavTarget? next = SpatialNavigation.FindNextInDirection(origin, targets, direction);
        if (next is not NavTarget target)
            return;

        _spatialOrigin = target;
        if (target.IsAnchor)
        {
            var view = _screens.PrimaryWorkingArea;
            double viewW = view.Width / _canvas.Zoom;
            double viewH = view.Height / _canvas.Zoom;
            JumpToPoint(new BookmarkPoint("Anchor", target.X - viewW / 2, target.Y - viewH / 2, _canvas.Zoom));
            return;
        }

        if (_canvas.Windows.TryGetValue(target.HWnd, out var worldTarget))
        {
            var (camX, camY) = CanvasNavigation.CameraToCenterOn(_canvas, _screens, worldTarget);
            JumpToPoint(new BookmarkPoint("Window", camX, camY, _canvas.Zoom));
        }
    }

    private NavTarget GetSpatialOrigin()
    {
        if (_spatialOrigin is NavTarget previous)
        {
            if (previous.IsAnchor &&
                _bookmarks.Anchors.Any(anchor => anchor.Id == previous.AnchorId))
                return previous;
            if (!previous.IsAnchor && _canvas.Windows.TryGetValue(previous.HWnd, out var previousWorld))
            {
                var previousTarget = ToNavTarget(previous.HWnd, previousWorld);
                if (!previousTarget.IsMinimized && !previousTarget.PinnedToScreen &&
                    previousTarget.WidgetMode == WidgetMode.None && !previousTarget.ExcludedFromNavigation)
                    return previousTarget;
            }
            _spatialOrigin = null;
        }

        IntPtr foreground = _win32.GetForegroundWindow();
        if (_canvas.Windows.TryGetValue(foreground, out var focusedWorld))
        {
            var target = ToNavTarget(foreground, focusedWorld);
            if (!target.IsMinimized && !target.PinnedToScreen &&
                target.WidgetMode == WidgetMode.None && !target.ExcludedFromNavigation)
                return target;
        }

        var view = _screens.PrimaryWorkingArea;
        return new NavTarget(
            IntPtr.Zero, null,
            _canvas.CamX + view.Width / (2 * _canvas.Zoom),
            _canvas.CamY + view.Height / (2 * _canvas.Zoom),
            0, 0, false);
    }

    private NavTarget ToNavTarget(IntPtr hWnd, WorldRect world) =>
        new(hWnd, null, world.X, world.Y, world.W, world.H, false,
            world.State == WindowState.Minimized,
            world.PinnedToScreen,
            _metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None,
            _metadata?.IsExcludedFromNavigation(hWnd) ?? false);

    private void OnSpatialFocusChanged(IntPtr hWnd)
    {
        _spatialOrigin = null;
    }

    public void PreviewMruSelection(IntPtr hWnd)
    {
        if (!_canvas.Windows.TryGetValue(hWnd, out var world) ||
            world.PinnedToScreen || world.State == WindowState.Minimized)
            return;

        var (camX, camY) = CanvasNavigation.CameraToCenterOn(_canvas, _screens, world);
        JumpToPoint(new BookmarkPoint("MRU", camX, camY, _canvas.Zoom));
    }

    private void OnSpatialWindowRemoved(IntPtr hWnd)
    {
        if (_spatialOrigin is NavTarget target && !target.IsAnchor && target.HWnd == hWnd)
            _spatialOrigin = null;
    }

    private void OnSpatialWindowPinnedChanged(IntPtr hWnd)
    {
        OnSpatialWindowRemoved(hWnd);
    }

    private void JumpToPoint(BookmarkPoint destination, bool moveDraggedWindow = false)
    {
        var current = new BookmarkPoint("Current", _canvas.CamX, _canvas.CamY, _canvas.Zoom);
        bool wasSuspendingReconcile = _wm.SuspendReconcile;
        _animator.Cancel();
        _frameTimer.Stop();
        _wm.SuspendReconcile = true;

        try
        {
            if (moveDraggedWindow)
                _moveDraggedWindowWithCamera?.Invoke(current, destination);

            _canvas.SetView(destination.X, destination.Y, destination.Zoom);
            _canvas.Commit();
        }
        finally
        {
            _wm.SuspendReconcile = wasSuspendingReconcile;
        }
    }

    /// <summary>
    /// Run a canvas layout change and push it to the real windows, with
    /// reconcile suspended for the duration — the same consumer pattern
    /// <see cref="ArrangeGrid"/> uses. FitWindow also moves the camera, so
    /// the full ApplyLayout (not only:) reprojects every window to its new
    /// screen position.
    /// </summary>
    private void ApplyLayoutAction(Action action)
    {
        _wm.SuspendReconcile = true;
        action();
        _wm.ApplyLayout();
        _wm.SuspendReconcile = false;
    }


    /// <summary>
    /// Ctrl+Alt+middle-click: centre the canvas on the window under the cursor,
    /// but only when that window already fills most of the screen.
    ///
    /// The coverage gate is what makes this worth a gesture rather than a plain
    /// "centre what I clicked". The case it serves is a window that fills the
    /// view but hangs off an edge, where squaring it up is obviously what you
    /// meant. A window sitting off to one side is left alone: you clicked the
    /// part you could see, and hauling the view across to it is the behaviour
    /// this replaced.
    /// </summary>
    private void OnCenterRequested(int screenX, int screenY)
    {
        IntPtr hWnd = _wm.WindowAt(screenX, screenY);
        if (hWnd == IntPtr.Zero) return;
        if (!_canvas.Windows.TryGetValue(hWnd, out var world)) return;

        // Pinned windows do not move with the camera, so centring on one would
        // drag every other window across while it sat still.
        if (world.PinnedToScreen) return;

        var r = _canvas.WorldToScreen(world);
        if (CanvasNavigation.ScreenCoverage(r, _screens) < MinCoverageToCenter) return;

        CanvasNavigation.CenterOnWindow(_canvas, _screens, world);
        _canvas.Commit();
    }

    private void OnConfigChanged()
    {
        ApplyEdgeConfig();
    }

    private void ApplyEdgeConfig()
    {
        if (_config.EnableDragEdgeNavigation)
        {
            _edgeTimer.Start();
        }
        else
        {
            _edgeTimer.Stop();
            _edgeTrigger.Reset();
        }
    }

    /// <summary>
    /// Poll for "left button held against a screen edge". There is no way to ask
    /// the system whether a drag-and-drop is in progress — DoDragDrop is a modal
    /// loop inside the source process — so this is the best signal available,
    /// and the dwell in <see cref="EdgeTrigger"/> is what keeps it from firing
    /// on an incidental hold.
    /// </summary>
    private void OnEdgeTick(object? sender, EventArgs e)
    {
        // Don't fight an animation already in flight.
        if (_animator.IsAnimating) return;

        NavDirection? edge = EdgeUnderCursor();
        bool held = (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_LBUTTON) & KeyStateDownBit) != 0;

        if (_edgeTrigger.Update(held, edge, _clock.TickCount64) && edge.HasValue)
            Navigate(edge.Value);
    }

    /// <summary>Which edge of its monitor the cursor is pressed against, if any.</summary>
    private NavDirection? EdgeUnderCursor()
    {
        PInvoke.GetCursorPos(out var pt);

        foreach (var bounds in _screens.AllBounds)
        {
            if (pt.X < bounds.X || pt.X >= bounds.Right) continue;
            if (pt.Y < bounds.Y || pt.Y >= bounds.Bottom) continue;

            if (pt.X >= bounds.Right - EdgeThresholdPx) return NavDirection.Right;
            if (pt.X < bounds.X + EdgeThresholdPx) return NavDirection.Left;
            if (pt.Y >= bounds.Bottom - EdgeThresholdPx) return NavDirection.Down;
            if (pt.Y < bounds.Y + EdgeThresholdPx) return NavDirection.Up;
            return null;
        }
        return null;
    }


    /// <summary>
    /// A window just opened. If everything else is already sitting on the grid,
    /// drop the newcomer into the first free cell instead of leaving it wherever
    /// its app placed it — otherwise a tidy layout degrades the moment you open
    /// anything. Deliberately conditional: on a hand-arranged canvas this does
    /// nothing, so it never fights a layout you positioned yourself.
    /// </summary>
    private void OnWindowRegistered(IntPtr hWnd)
    {
        if (!_config.AutoGridNewWindows) return;

        // A dialog belongs beside the window that opened it, not alone in a
        // screen-sized cell on the other side of the canvas.
        if (!_wm.IsGridEligible(hWnd)) return;

        var work = _screens.PrimaryWorkingArea;
        int columns = _config.GridColumns;
        if (!GridArranger.IsArranged(_canvas, columns, work.Width, work.Height,
                exclude: hWnd, eligible: _wm.IsGridEligible))
            return;

        var cell = GridArranger.FirstFreeCell(_canvas, columns, work.Width, work.Height, hWnd,
            eligible: _wm.IsGridEligible);

        var (cellX, cellY) = GridArranger.CameraForCell(cell, work.Width, work.Height);

        _wm.SuspendReconcile = true;
        _canvas.SetWindow(hWnd, cellX, cellY, work.Width, work.Height);

        // Follow the newcomer. Windows gives a new window focus, and leaving the
        // camera behind would park it in a cell the user cannot see — the
        // opposite of what opening a window is supposed to do.
        _canvas.SetCamera(cellX, cellY);
        _canvas.Commit();
        _wm.ApplyLayout(only: hWnd);
        _wm.SuspendReconcile = false;
    }


    private void OnNavigate(NavDirection direction)
    {
        Navigate(direction);
    }

    /// <summary>Glide the camera to the neighbouring window in <paramref name="direction"/>.</summary>
    public void Navigate(NavDirection direction)
    {

        if (CanvasNavigation.FindNeighbour(_canvas, _screens, direction) is not IntPtr target)
            return;
        if (!_canvas.Windows.TryGetValue(target, out var world))
            return;

        var (destX, destY) = CanvasNavigation.CameraToCenterOn(_canvas, _screens, world);

        // Our own per-frame reprojection raises LOCATIONCHANGE, which feeds back
        // through ReconcileWindow. The projection worker coalesces frames, so
        // _lastScreen can already hold a newer position than the window has
        // actually reached - reconcile reads that lag as a user drag and
        // rewrites the world coordinates, by a different amount per window. That
        // is what pulled grid cells out of alignment while navigating. The
        // overview suspends reconcile while panning for exactly this reason.
        _wm.SuspendReconcile = true;
        _animator.AnimateTo(destX, destY);
        _frameTimer.Start();

    }

    private void OnFrame(object? sender, EventArgs e)
    {
        bool running = _animator.Tick();

        if (running)
        {
            // Async + transient: hand the batch to the projection worker rather
            // than blocking the UI thread mid-animation.
            _wm.Reproject(isAsync: true, isTransient: true);
            return;
        }

        _frameTimer.Stop();
        // One synchronous commit at the end so windows are at their final
        // positions before the next paint, matching how a pan ends.
        _canvas.Commit();

        // Flipping this back runs a catch-up reconcile, so anything the user
        // genuinely moved during the glide is still picked up.
        _wm.SuspendReconcile = false;
    }


    public void Dispose()
    {
        _input.NavigateHotkey -= OnNavigate;
        _input.ArrangeGridHotkey -= OnArrangeGrid;
        _input.CenterRequested -= OnCenterRequested;
        _input.FitWindowHotkey -= OnFitWindow;
        _input.FillFreeSpaceRequested -= OnFillFreeSpaceRequested;
        _input.PseudoFullscreenHotkey -= OnPseudoFullscreen;
        _input.NudgeRequested -= OnNudge;
        _input.BookmarkJump -= OnBookmarkJump;
        _input.BookmarkSave -= OnBookmarkSave;
        _input.HomeToggle -= OnHomeToggle;
        _input.SpatialNavigateHotkey -= OnSpatialNavigate;
        _input.WindowFocused -= OnSpatialFocusChanged;

        _layout.Dispose();
        _wm.WindowRegistered -= OnWindowRegistered;
        _canvas.WindowRemoved -= OnSpatialWindowRemoved;
        _canvas.PinnedChanged -= OnSpatialWindowPinnedChanged;
        _config.Changed -= OnConfigChanged;
        _frameTimer.Stop();
        _frameTimer.Dispose();
        _edgeTimer.Stop();
        _edgeTimer.Dispose();

    }
}
