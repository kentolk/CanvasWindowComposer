using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Wires the pure <see cref="EdgePanController"/> into the running app. A
/// ~120 Hz UI timer pans the canvas when the cursor is held against a screen
/// edge (cursor-pan mode, opt-in via Ctrl+Alt+E / EnableCursorPan) or while a
/// window is being dragged past an edge (drag-past-edge scrolling, always
/// available). The timer only runs while one of those two modes is active, so
/// an idle desktop pays nothing.
///
/// During a drag every pan tick also shifts the dragged cluster by the camera
/// delta (<see cref="WindowGestureCoordinator.MoveDraggedWindowWithCamera"/>),
/// so the window stays glued to the cursor while the canvas scrolls beneath
/// it. Reconcile is suspended only while the service itself causes the pan;
/// an active gesture owns its own suspension and the service never releases
/// it. The top-edge poke (#11) is screen-space and cursor-driven inside the
/// gesture, so panning never interferes with it.
/// </summary>
internal sealed class EdgePanService : IDisposable
{
    /// <summary>~120 Hz. Ticks are cheap and speed is time-based, so a coarser
    /// realised interval yields coarser steps, never a slower pan.</summary>
    private const int TickIntervalMs = 8;

    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IScreens _screens;
    private readonly IAppConfig _config;
    private readonly IInputRouter _input;
    private readonly WindowGestureCoordinator _gestures;
    private readonly IClock _clock;
    private readonly Func<(int X, int Y)> _readCursor;
    private readonly Timer _timer;

    private EdgePanController _controller;
    private bool _timerResolutionStarted;
    private bool _suspensionOwned;
    private bool _wasPanning;
    private bool _paused;
    private bool _disposed;

    public EdgePanService(
        Canvas canvas,
        WindowManager wm,
        IScreens screens,
        IAppConfig config,
        IInputRouter input,
        WindowGestureCoordinator gestures,
        IClock? clock = null,
        Func<(int X, int Y)>? cursorReader = null)
    {
        _canvas = canvas;
        _wm = wm;
        _screens = screens;
        _config = config;
        _input = input;
        _gestures = gestures;
        _clock = clock ?? SystemClock.Instance;
        _readCursor = cursorReader ?? ReadScreenCursor;
        _controller = CreateController();

        _timer = new Timer { Interval = TickIntervalMs };
        _timer.Tick += OnTimerTick;

        config.Changed += OnConfigChanged;
        gestures.GestureActivityChanged += OnGestureActivityChanged;

        ApplyConfig();
    }

    /// <summary>True while the pan timer runs — gating visibility for tests.</summary>
    public bool IsTimerRunning => _timer.Enabled;

    /// <summary>True while a game/focus-mode rule has the automatic pan paused.</summary>
    public bool IsPaused => _paused;

    /// <summary>
    /// Pauses or resumes the AUTOMATIC edge pan (step 23 "pause-effects" /
    /// "resume-effects" actions). User gestures keep working either way —
    /// only the cursor-pan timer waits. FocusPulseService.SetPaused is the
    /// parallel hook for the step-19 pulse (wired by AutomationService).
    /// </summary>
    public void SetPaused(bool paused)
    {
        if (_disposed || _paused == paused) return;
        _paused = paused;
        UpdateTimer();
    }

    /// <summary>Re-reads the config and starts/stops the timer to match.</summary>
    public void ApplyConfig()
    {
        if (_disposed) return;
        _controller = CreateController();
        UpdateTimer();
    }

    /// <summary>Advances the pan by one tick. Also driven directly by tests.</summary>
    public void Tick()
    {
        if (_disposed) return;

        if (!_input.Enabled || ((_paused || !_config.EnableCursorPan) && !_gestures.IsGestureActive))
        {
            StopTimer();
            return;
        }

        bool dragging = _gestures.IsDragGesture;
        var (cursorX, cursorY) = _readCursor();
        var (dx, dy) = _controller.Tick(cursorX, cursorY, _screens.AllBounds, _clock.TickCount64, dragging);
        bool panning = dx != 0 || dy != 0;

        if (panning)
        {
            if (!_wm.SuspendReconcile && !_gestures.IsGestureActive)
            {
                _wm.SuspendReconcile = true;
                _suspensionOwned = true;
            }
            if (dragging)
                MoveDraggedClusterWithCamera(dx, dy);
            _canvas.Pan(dx, dy);
            _wasPanning = true;
        }
        else if (_wasPanning)
        {
            // Pan finished: land the windows exactly on the final camera first,
            // so the reconcile catch-up reads true positions instead of lagged
            // transient ones.
            _wasPanning = false;
            _canvas.Commit();
            ReleaseSuspension();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _config.Changed -= OnConfigChanged;
        _gestures.GestureActivityChanged -= OnGestureActivityChanged;
        StopTimer();
        _timer.Dispose();
    }

    private void OnTimerTick(object? sender, EventArgs e) => Tick();

    private void OnConfigChanged() => ApplyConfig();

    private void OnGestureActivityChanged(bool active) => UpdateTimer();

    private EdgePanController CreateController() =>
        new EdgePanController(new EdgePanConfig(Enabled: _config.EnableCursorPan));

    private void UpdateTimer()
    {
        bool shouldRun = !_disposed && _input.Enabled &&
            ((!_paused && _config.EnableCursorPan) || _gestures.IsGestureActive);

        if (shouldRun && !_timer.Enabled)
        {
            _timer.Start();
            BeginTimerResolution();
        }
        else if (!shouldRun && _timer.Enabled)
        {
            StopTimer();
        }
    }

    private void StopTimer()
    {
        if (_timer.Enabled)
            _timer.Stop();
        EndTimerResolution();
        ReleaseSuspension();
    }

    /// <summary>
    /// Releases a suspension this service took. A running gesture owns
    /// reconcile until it finishes, so the flag is only cleared then.
    /// </summary>
    private void ReleaseSuspension()
    {
        if (!_suspensionOwned) return;
        _suspensionOwned = false;
        if (!_gestures.IsGestureActive)
            _wm.SuspendReconcile = false;
    }

    /// <summary>
    /// Shifts the dragged cluster by the pan's camera delta so its screen
    /// projection — and the real window under the cursor — stays exactly where
    /// it was while the canvas scrolls.
    /// </summary>
    private void MoveDraggedClusterWithCamera(int dx, int dy)
    {
        double zoom = _canvas.Zoom;
        var current = new CameraPoint("", _canvas.CamX, _canvas.CamY, zoom);
        var destination = new CameraPoint("", _canvas.CamX - dx / zoom, _canvas.CamY - dy / zoom, zoom);
        _gestures.MoveDraggedWindowWithCamera(current, destination);
    }

    // winmm timer resolution — not in the CsWin32 metadata set, so declared
    // by hand like Mmcss/Program. Raised only while the pan timer runs.
    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint period);

    private void BeginTimerResolution()
    {
        if (_timerResolutionStarted) return;
        timeBeginPeriod(1);
        _timerResolutionStarted = true;
    }

    private void EndTimerResolution()
    {
        if (!_timerResolutionStarted) return;
        timeEndPeriod(1);
        _timerResolutionStarted = false;
    }

    private static (int X, int Y) ReadScreenCursor()
    {
        PInvoke.GetCursorPos(out var point);
        return (point.X, point.Y);
    }
}