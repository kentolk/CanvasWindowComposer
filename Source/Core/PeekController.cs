using System;

namespace CanvasDesktop;

/// <summary>
/// Lifecycle of a hold-to-peek gesture (step 16). Pure state machine — the
/// caller owns the camera, the polling timer and the animations; this decides
/// whether a press was a short tap or a hold, and when the gesture ends.
///
/// Deliberately conservative: it never changes the foreground window, never
/// writes <c>PreviousBeforeHome</c> and never touches the MRU history — a peek
/// is a temporary look, not a navigation event.
/// </summary>
internal enum PeekPhase
{
    Idle,
    /// <summary>Key is down, the hold threshold has not been reached yet.</summary>
    Holding,
    /// <summary>Threshold reached; the preview flight is running or done.</summary>
    Peeking,
    /// <summary>Key released after a peek; the camera is flying back.</summary>
    Returning,
}

internal sealed class PeekController
{
    /// <summary>How long the key must stay down before a press becomes a peek.</summary>
    public const int DefaultHoldDelayMs = 220;

    private readonly IClock _clock;

    private long _holdDelayMs = DefaultHoldDelayMs;
    private long _pressTick;

    /// <summary>Raised on the tick where a hold crosses the threshold.</summary>
    public event Action? HoldThresholdReached;

    public PeekPhase Phase { get; private set; } = PeekPhase.Idle;

    public double SavedCameraX { get; private set; }
    public double SavedCameraY { get; private set; }
    public double SavedCameraZoom { get; private set; } = 1.0;
    public IntPtr SavedHWnd { get; private set; }

    public PeekController(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    /// <summary>Hold delay in milliseconds; non-positive values are ignored.</summary>
    public long HoldDelayMs
    {
        get { return _holdDelayMs; }
        set { if (value > 0) _holdDelayMs = value; }
    }

    public bool IsGestureActive
    {
        get { return Phase != PeekPhase.Idle; }
    }

    /// <summary>
    /// Start a gesture: snapshot the camera and the foreground window so the
    /// caller can restore them. A press while another gesture is active is a
    /// nested press and gets ignored (returns false, snapshot untouched).
    /// </summary>
    public bool BeginHold(double camX, double camY, double zoom, IntPtr activeHWnd)
    {
        if (Phase != PeekPhase.Idle) return false;
        SavedCameraX = camX;
        SavedCameraY = camY;
        SavedCameraZoom = zoom;
        SavedHWnd = activeHWnd;
        Phase = PeekPhase.Holding;
        _pressTick = _clock.TickCount64;
        return true;
    }

    /// <summary>
    /// Advance the hold. Returns true on the tick that crosses the threshold
    /// (phase moves to <see cref="PeekPhase.Peeking"/> and the event fires);
    /// false while still below the threshold or in any other phase.
    /// </summary>
    public bool Tick()
    {
        if (Phase != PeekPhase.Holding) return false;
        if (_clock.TickCount64 - _pressTick < _holdDelayMs) return false;
        Phase = PeekPhase.Peeking;
        HoldThresholdReached?.Invoke();
        return true;
    }

    /// <summary>
    /// The key was released. Returns true when the press never crossed the
    /// threshold — a short tap the caller should treat as its normal action
    /// (bookmark jump). Returns false when a peek was active; the caller then
    /// flies the camera back and calls <see cref="EndPeek"/> on arrival.
    /// </summary>
    public bool Release()
    {
        switch (Phase)
        {
            case PeekPhase.Holding:
                Phase = PeekPhase.Idle;
                return true;
            case PeekPhase.Peeking:
                Phase = PeekPhase.Returning;
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// The user intervened (wheel / pan / click) while the gesture was live:
    /// the preview becomes the permanent camera position. Nothing is
    /// restored — the camera simply stays where the peek left it.
    /// </summary>
    public void CommitPeek()
    {
        Phase = PeekPhase.Idle;
    }

    /// <summary>
    /// Abort the gesture (Esc / Dispose). The caller restores
    /// <see cref="SavedCameraX"/>/<see cref="SavedCameraY"/>/<see cref="SavedCameraZoom"/>.
    /// </summary>
    public void CancelPeek()
    {
        Phase = PeekPhase.Idle;
    }

    /// <summary>The auto-return flight arrived; the gesture is fully over.</summary>
    public void EndPeek()
    {
        Phase = PeekPhase.Idle;
    }
}