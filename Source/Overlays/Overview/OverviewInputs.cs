using System;

namespace CanvasDesktop;

/// <summary>
/// Wires an <see cref="IOverviewController"/> to its input/canvas signals
/// (drag, hotkey, button, pan/zoom drains, camera sync, pan-surface registration).
/// Lives in its own class so the binding logic can be exercised against a
/// fake controller without instantiating the real form-bound OverviewManager.
/// </summary>
internal sealed class OverviewInputs : IDisposable
{
    private readonly IOverviewController _overview;
    private readonly IInputRouter _input;
    private readonly Canvas _canvas;

    public OverviewInputs(IOverviewController overview, IInputRouter input, Canvas canvas)
    {
        _overview = overview;
        _input = input;
        _canvas = canvas;

        canvas.CameraChanged       += OnCanvasCameraChanged;
        overview.BeforeModeChanged += OnOverviewModeChanged;
        input.DragStarted          += OnDragStarted;
        input.ButtonDown           += OnMouseButtonDown;
        input.OverviewHotkey       += OnOverviewHotkey;
        input.InputAvailable       += OnCanvasInput;
        input.EscPressed           += OnEscPressed;
    }

    public void Dispose()
    {
        _canvas.CameraChanged       -= OnCanvasCameraChanged;
        _overview.BeforeModeChanged -= OnOverviewModeChanged;
        _input.DragStarted          -= OnDragStarted;
        _input.ButtonDown           -= OnMouseButtonDown;
        _input.OverviewHotkey       -= OnOverviewHotkey;
        _input.InputAvailable       -= OnCanvasInput;
        _input.EscPressed           -= OnEscPressed;
    }

    private void OnCanvasCameraChanged()
    {
        _overview.SyncCamera();
    }

    private void OnOverviewModeChanged(OverviewMode from, OverviewMode to)
    {
        if (to == OverviewMode.Panning)
            _input.SetExtraPanSurfaces(_overview.MonitorHandles);
        else
            _input.ClearExtraPanSurfaces();

        // Panning overlay is WS_EX_TRANSPARENT; without a low-level block a
        // middle click during panning would reach whatever app is under the
        // cursor (Chrome closes tabs, etc.).
        if (to == OverviewMode.Panning)
            _input.EnableMiddleButtonBlock();
        else if (from == OverviewMode.Panning)
            _input.DisableMiddleButtonBlock();

        // Esc closes Zooming via a global hotkey rather than form KeyDown:
        // only _passes[0] gets Activate() and keyboard focus can drift in
        // multi-monitor setups, so the form-level handler isn't reliable.
        // Panning is by design — Esc is left alone there.
        if (to == OverviewMode.Zooming)
            _input.EnableEscHotkey();
        else if (from == OverviewMode.Zooming)
            _input.DisableEscHotkey();
    }

    private void OnEscPressed()
    {
        // Esc first abandons an in-flight hold-and-dive gesture (step 15);
        // only when nothing is held does it close the zooming overview.
        if (_overview.IsHoldDiveActive)
        {
            _overview.CancelHoldAndDive();
            return;
        }

        if (_overview.CurrentMode == OverviewMode.Zooming)
            _overview.TransitionTo(OverviewMode.Hidden);
    }

    private void OnDragStarted()
    {
        _overview.TransitionTo(OverviewMode.Panning);
    }

    private void OnMouseButtonDown()
    {
        // A non-pan click while the panning overview is up — close it so the
        // click interacts with the underlying window normally.
        if (_overview.CurrentMode == OverviewMode.Panning)
            _overview.TransitionTo(OverviewMode.Hidden);
    }

    private long _lastToggleTick;

    private void OnOverviewHotkey()
    {
        // Hold-and-dive (step 15) consumes the press when enabled; the
        // controller decides tap-vs-hold on release. Off = legacy toggle.
        if (_overview.TryBeginHoldAndDive())
            return;

        // The hotkey carries MOD_NOREPEAT, so WM_HOTKEY fires once per
        // physical press - yet holding Alt+Q was reported to churn overview
        // <-> desktop visibly. Per-instance debounce caps the toggle rate
        // whatever re-fires this path.
        long now = Environment.TickCount64;
        if (now - _lastToggleTick < 200) return;
        _lastToggleTick = now;

        if (_overview.CurrentMode == OverviewMode.Zooming)
            _overview.TransitionTo(OverviewMode.Hidden);
        else
            _overview.TransitionTo(OverviewMode.Zooming);
    }

    private void OnCanvasInput()
    {
        if (_input.TryDrainPanDelta(out int dx, out int dy))
        {
            _canvas.Pan(dx, dy);
            _overview.RecordPanDelta(dx, dy);
        }

        if (_input.TryDrainDragEnded())
            _overview.ReleaseInertia();

        if (_input.TryDrainZoom())
        {
            if (_overview.CurrentMode == OverviewMode.Zooming)
                _overview.TransitionTo(OverviewMode.Hidden);
            else
                _overview.TransitionTo(OverviewMode.Zooming);
        }
    }
}
