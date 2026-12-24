using System;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Ctrl+Alt+Arrow shifts the camera a fixed step in the pressed direction,
/// Ctrl+Alt+WASD flies to the neighbour window that way (step fallback when
/// nothing is there), Ctrl+Alt+G lays the canvas out in a grid.
///
/// Owns the frame timer that drives <see cref="CameraAnimator"/> for the
/// centring flights (portal double-click, off-screen recentre). Panning
/// normally gets its smoothness from the overview overlay's live DWM thumbnails,
/// but a flight has no overlay up, so this has to push real windows
/// itself every frame — via the async projection worker, which coalesces to the
/// latest batch and keeps the UI thread free.
/// </summary>
internal sealed class CanvasNavigator : IDisposable
{
    /// <summary>~60fps. The animation is short, so this timer runs in bursts.</summary>
    private const int FrameIntervalMs = 16;

    /// <summary>How often the edge watch samples the cursor and button state.</summary>
    private const int EdgePollMs = 50;
    private const int MruPollMs = 100;

    /// <summary>
    /// How close to the edge counts. Deliberately tiny: the pointer stops at
    /// Right-1 when you shove it into the edge, so this catches a deliberate
    /// push without firing on a merely nearby cursor.
    /// </summary>
    private const int EdgeThresholdPx = 2;

    /// <summary>Hold time before the first advance, and the gap between repeats.</summary>
    private const long EdgeDwellMs = 400;
    private const long EdgeRepeatMs = 700;

    /// <summary>Screen pixels one directional navigation press moves the camera.</summary>
    private const double NavigateStepPx = 40;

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
    private readonly WindowPositionStore _positions;

    private readonly CameraAnimator _animator;
    private readonly WindowLayoutActions _layout;
    private readonly IClock _clock;
    private readonly Timer _frameTimer;
    private readonly Timer _edgeTimer;
    private readonly Timer _mruTimer;
    private readonly EdgeTrigger _edgeTrigger = new(EdgeDwellMs, EdgeRepeatMs);
    private bool _mruCycling;


    public CanvasNavigator(
        Canvas canvas,
        WindowManager wm,
        IInputRouter input,
        IWindowApi win32,
        IScreens screens,
        IAppConfig config,
        IClock? clock = null,
        TrackedWindowMetadata? metadata = null,
        WindowPositionStore? positions = null)
    {

        _canvas = canvas;
        _wm = wm;
        _screens = screens;
        _input = input;
        _win32 = win32;
        _config = config;
        _metadata = metadata;
        _positions = positions ?? new WindowPositionStore();
        _positions.Load();
        _clock = clock ?? SystemClock.Instance;
        _animator = new CameraAnimator(canvas, clock);
        _layout = new WindowLayoutActions(canvas, metadata);

        _frameTimer = new Timer { Interval = FrameIntervalMs };
        _frameTimer.Tick += OnFrame;

        _edgeTimer = new Timer { Interval = EdgePollMs };
        _edgeTimer.Tick += OnEdgeTick;
        _mruTimer = new Timer { Interval = MruPollMs };
        _mruTimer.Tick += OnMruTick;
        ApplyEdgeConfig();
        config.Changed += OnConfigChanged;


        input.NavigateHotkey += OnNavigate;
        input.NavigateToWindowHotkey += OnNavigateToWindow;
        input.ArrangeGridHotkey += OnArrangeGrid;
        input.CenterRequested += OnCenterRequested;
        input.FitWindowHotkey += OnFitWindow;
        input.FillFreeSpaceRequested += OnFillFreeSpaceRequested;
        input.NudgeRequested += OnNudge;
        input.MruSwitcherHotkey += OnMruSwitcherHotkey;
        input.SnapStopRequested += OnSnapStopRequested;

        wm.WindowRegistered += OnWindowRegistered;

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
        try
        {
            _canvas.SetCamera(camX, camY);

            // ApplyLayout, not Commit: the grid is a layout change, so the cell sizes
            // have to reach the real windows. Commit projects move-only.
            _wm.ApplyLayout();
        }
        finally
        {
            _wm.SuspendReconcile = false;
        }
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
        FitWindow(target);
    }

    /// <summary>
    /// Raised after a fit (Alt+M hotkey or IPC 'fit') completed, with the
    /// window it acted on — the step-12 anti-overlap push listens here.
    /// UI thread.
    /// </summary>
    public event Action<IntPtr>? FitApplied;

    /// <summary>
    /// Alt+M's fit toggle aimed at an explicit window — the same instance the
    /// hotkey uses, so the saved-rect toggle state is shared (step 25 IPC
    /// 'fit'). Untracked windows are left alone; pinned/minimized ones are
    /// skipped inside <see cref="WindowLayoutActions"/>.
    /// </summary>
    public void FitWindow(IntPtr hWnd)
    {
        if (!_canvas.HasWindow(hWnd)) return;
        ApplyLayoutAction(() => _layout.ToggleFit(_screens, hWnd));
        FitApplied?.Invoke(hWnd);
    }

    /// <summary>
    /// Shift+Alt+MMB's stretch-or-teleport toggle aimed at an explicit window
    /// (step 25 IPC 'fill'); repeating it restores the prior rectangle.
    /// </summary>
    public void FillWindow(IntPtr hWnd)
    {
        if (!_canvas.HasWindow(hWnd)) return;
        ApplyLayoutAction(() => _layout.StretchOrTeleport(_screens, hWnd));
    }

    /// <summary>
    /// Nudge a tracked window by the fixed 40px step (step 25 IPC 'nudge' —
    /// the same action Shift+Ctrl+Alt+Arrow runs).
    /// </summary>
    public void NudgeWindow(IntPtr hWnd, NavDirection direction)
    {
        if (!_canvas.HasWindow(hWnd)) return;
        ApplyLayoutAction(() => WindowLayoutActions.NudgeWindow(_canvas, hWnd, direction));
    }

    /// <summary>
    /// Shift+Alt+middle-click: stretch the window under the cursor into the
    /// largest free rect on its monitor, or teleport it to the nearest
    /// neighbour-adjacent spot (taking that neighbour's size) when the free
    /// rect is smaller than 400x300; repeating the gesture restores its prior
    /// rectangle. Untracked windows are left alone — the action is a canvas
    /// layout change, and an untracked window has no canvas state to change.
    /// </summary>
    private void OnFillFreeSpaceRequested(int screenX, int screenY)
    {
        IntPtr target = _wm.WindowAt(screenX, screenY);
        if (target == IntPtr.Zero) return;
        FillWindow(target);
    }

    /// <summary>
    /// Shift+Ctrl+Alt+Arrow: nudge the front-most tracked window by 40 screen
    /// pixels in the pressed direction.
    /// </summary>
    private void OnNudge(NavDirection direction)
    {
        IntPtr target = WindowLayoutActions.FrontMostTracked(_canvas);
        if (target == IntPtr.Zero) return;
        NudgeWindow(target, direction);
    }

    private void OnSnapStopRequested(NavDirection direction)
    {
        IntPtr target = WindowLayoutActions.FrontMostTracked(_canvas);
        if (target == IntPtr.Zero || !_canvas.HasWindow(target))
            return;

        var windows = SnapCluster.FromCanvas(_canvas, _metadata, screenCoordinates: true)
            .Select(window =>
            {
                if (window.State != WindowState.Normal || window.PinnedToScreen)
                    return window;
                var (x, y, w, h) = _win32.GetWindowRect(window.HWnd);
                return w > 0 && h > 0
                    ? window with { Rect = new WindowRect(x, y, w, h) }
                    : window;
            })
            .ToArray();
        var stop = SnapCluster.FindNextSnapStop(windows, target, direction);
        if (stop is not WindowRect rect)
            return;

        _wm.SuspendReconcile = true;
        try
        {
            _canvas.SetWindowFromScreen(target, rect.X, rect.Y, rect.W, rect.H);
            _wm.ReprojectWindow(target);
        }
        finally
        {
            _wm.SuspendReconcile = false;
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
        try
        {
            action();
            _wm.ApplyLayout();
        }
        finally
        {
            _wm.SuspendReconcile = false;
        }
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
        bool held = KeyState.IsDown((int)VIRTUAL_KEY.VK_LBUTTON);

        if (_edgeTrigger.Update(held, edge, _clock.TickCount64) && edge.HasValue)
            Navigate(edge.Value);
    }

    private void OnMruSwitcherHotkey()
    {
        if (!_config.EnableMruSwitcher || _mruCycling)
            return;

        _canvas.BeginMruCycle(_metadata);
        _mruCycling = _canvas.CurrentMruSelection.HasValue;
        if (!_mruCycling)
        {
            _canvas.CancelMruCycle();
            return;
        }

        PreviewMruSelection(_canvas.StepMruCycle(forward: true, _metadata));
        _mruTimer.Start();
    }

    private void OnMruTick(object? sender, EventArgs e)
    {
        if (!_mruCycling)
        {
            _mruTimer.Stop();
            return;
        }

        if (!_config.EnableMruSwitcher)
        {
            CancelMruCycle();
            return;
        }

        if (KeyState.IsDown((int)VIRTUAL_KEY.VK_SPACE))
        {
            PreviewMruSelection(_canvas.StepMruCycle(forward: true, _metadata));
            return;
        }

        IntPtr? selected = _canvas.CommitMruCycle();
        _mruCycling = false;
        _mruTimer.Stop();
        if (selected is IntPtr hWnd && _canvas.HasWindow(hWnd))
            PInvoke.SetForegroundWindow((HWND)hWnd);
    }

    private void PreviewMruSelection(IntPtr? selection)
    {
        if (selection is not IntPtr hWnd || !_canvas.Windows.TryGetValue(hWnd, out var world))
            return;

        CanvasNavigation.CenterOnWindow(_canvas, _screens, world);
        _canvas.Commit();
    }

    private void CancelMruCycle()
    {
        _canvas.CancelMruCycle();
        _mruCycling = false;
        _mruTimer.Stop();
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
        try
        {
            _canvas.SetWindow(hWnd, cellX, cellY, work.Width, work.Height);

            // Follow the newcomer. Windows gives a new window focus, and leaving the
            // camera behind would park it in a cell the user cannot see — the
            // opposite of what opening a window is supposed to do.
            _canvas.SetCamera(cellX, cellY);
            _canvas.Commit();
            _wm.ApplyLayout(only: hWnd);
        }
        finally
        {
            _wm.SuspendReconcile = false;
        }
    }


    private void OnNavigate(NavDirection direction)
    {
        Navigate(direction);
    }

    private void OnNavigateToWindow(NavDirection direction)
    {
        NavigateToWindow(direction);
    }

    /// <summary>
    /// Ctrl+Alt+WASD: glide the camera to the neighbour window in
    /// <paramref name="direction"/> (the same spatial pick edge navigation
    /// uses — forward half-plane, alignment cone, nearest by score). With no
    /// window that way the press degrades to the plain camera step instead of
    /// doing nothing.
    /// </summary>
    public void NavigateToWindow(NavDirection direction)
    {
        NavTarget? target = CanvasNavigation.FindNextTarget(_canvas, _screens, direction, _metadata,
            _positions.Anchors);
        if (target is { IsAnchor: false } t && t.HWnd != IntPtr.Zero)
        {
            FlyToWindow(t.HWnd);
            return;
        }

        // Anchors join the directional pick: the canvas points saved from the
        // tray are first-class navigation waypoints next to the windows.
        if (target is { IsAnchor: true } anchor)
        {
            StartFlight(anchor.X, anchor.Y);
            return;
        }

        Navigate(direction);
    }

    /// <summary>
    /// Directional navigation (Ctrl+Alt+arrows / WASD): move the camera by a
    /// fixed step of screen pixels in <paramref name="direction"/> and commit,
    /// so windows land on their new projection synchronously. Not a window-to-
    /// window glide - the user asked for "shift the camera 40px that way", and a
    /// glide to the nearest window overshoots or does nothing when there is no
    /// window in the cone.
    /// </summary>
    public void Navigate(NavDirection direction)
    {
        double step = NavigateStepPx / _canvas.Zoom;
        double dx = direction switch
        {
            NavDirection.Right => step,
            NavDirection.Left => -step,
            _ => 0
        };
        double dy = direction switch
        {
            NavDirection.Down => step,
            NavDirection.Up => -step,
            _ => 0
        };
        if (dx == 0 && dy == 0) return;

        // Same reconcile-suspension the animated glide used: our own
        // reprojection raises LOCATIONCHANGE, which feeds back through
        // ReconcileWindow and reads the worker's lag as a user drag.
        _wm.SuspendReconcile = true;
        try
        {
            _canvas.SetCamera(_canvas.CamX + dx, _canvas.CamY + dy);
            _canvas.Commit();
        }
        finally
        {
            // Flipping this back runs a catch-up reconcile, so anything the user
            // genuinely moved during the step is still picked up.
            _wm.SuspendReconcile = false;
        }
    }

    /// <summary>
    /// Glide the camera to centre a specific tracked window (portal
    /// double-click, step 18). Same flight machinery as <see cref="Navigate"/>,
    /// including the reconcile suspension. Pinned windows are skipped — they
    /// do not travel with the camera, so centring on one would drag everything
    /// else across the view.
    /// </summary>
    public void FlyToWindow(IntPtr hWnd)
    {
        if (!_canvas.Windows.TryGetValue(hWnd, out var world)) return;
        if (world.PinnedToScreen) return;

        (double destX, double destY) = CanvasNavigation.CameraToCenterOn(_canvas, _screens, world);
        StartFlight(destX, destY);
    }

    /// <summary>Flight length, zero under ReduceMotion — the flight lands without ticking.</summary>
    private long MotionDurationMs => _config.ReduceMotion ? 0 : CameraAnimator.DefaultDurationMs;

    /// <summary>
    /// Start a camera glide to (x, y) — a window centring or a saved anchor
    /// reached through Ctrl+Alt+WASD. Under ReduceMotion the camera snaps
    /// inside this call and lands at once; there is no flight to tick.
    /// </summary>
    private void StartFlight(double x, double y)
    {
        _wm.SuspendReconcile = true;
        if (MotionDurationMs <= 0)
        {
            _canvas.SetCamera(x, y);
            LandFlight();
            return;
        }

        _animator.AnimateTo(x, y, MotionDurationMs);
        _frameTimer.Start();
    }

    private void LandFlight()
    {
        _frameTimer.Stop();
        // One synchronous commit at the end so windows are at their final
        // positions before the next paint, matching how a pan ends.
        _canvas.Commit();

        // Flipping this back runs a catch-up reconcile, so anything the user
        // genuinely moved during the glide is still picked up.
        _wm.SuspendReconcile = false;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        // Stray tick (the timer stops one message late): nothing in flight.
        // Landing from one would flip SuspendReconcile back under another
        // component's flight (teleport/peek) and resume reconcile mid-air.
        if (!_animator.IsAnimating)
        {
            _frameTimer.Stop();
            return;
        }

        if (_animator.Tick())
        {
            // Async + transient: hand the batch to the projection worker rather
            // than blocking the UI thread mid-animation.
            _wm.Reproject(isAsync: true, isTransient: true);
            return;
        }

        LandFlight();
    }


    public void Dispose()
    {
        _input.NavigateHotkey -= OnNavigate;
        _input.NavigateToWindowHotkey -= OnNavigateToWindow;
        _input.ArrangeGridHotkey -= OnArrangeGrid;
        _input.CenterRequested -= OnCenterRequested;
        _input.FitWindowHotkey -= OnFitWindow;
        _input.FillFreeSpaceRequested -= OnFillFreeSpaceRequested;
        _input.NudgeRequested -= OnNudge;
        _input.MruSwitcherHotkey -= OnMruSwitcherHotkey;
        _input.SnapStopRequested -= OnSnapStopRequested;

        _layout.Dispose();
        _wm.WindowRegistered -= OnWindowRegistered;
        _config.Changed -= OnConfigChanged;
        _frameTimer.Stop();
        _frameTimer.Dispose();
        _edgeTimer.Stop();
        _edgeTimer.Dispose();
        CancelMruCycle();
        _mruTimer.Dispose();

    }
}
