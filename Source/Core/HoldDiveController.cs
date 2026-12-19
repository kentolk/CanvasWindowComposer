using System;

namespace CanvasDesktop;

/// <summary>
/// The hold-and-dive gesture lifecycle (step 15).
///
/// Idle        — nothing in flight.
/// WaitingHold — the activation key went down; the hold timer is running.
/// Diving      — the key has been held past the threshold; a release now
///               commits the dive instead of toggling.
/// Committing  — released after the threshold; the consumer is committing.
/// Cancelled   — Esc / focus loss / timeout abandoned the gesture; the next
///               key-down starts a fresh hold.
/// </summary>
internal enum HoldDivePhase
{
    Idle,
    WaitingHold,
    Diving,
    Committing,
    Cancelled
}

/// <summary>
/// Pure finite automaton for hold-and-dive: a short tap of the activation key
/// is the plain overview toggle, a hold past <see cref="HoldThresholdMs"/>
/// arms the dive, and a release after that commits it. Windows key
/// auto-repeat (the repeat flag on KeyDown) never re-arms the timer. Passive
/// like <see cref="CameraAnimator"/>: the consumer feeds key events and ticks
/// the timer; the events tell it what to do.
/// </summary>
internal sealed class HoldDiveController
{
    /// <summary>
    /// Hold longer than this and the release commits a dive. Was 180ms: a
    /// normal Alt+Q press (not an intentional hold) already crosses it, so
    /// every tap read as a dive. 300ms separates a press from a hold.
    /// </summary>
    public const long HoldThresholdMs = 300;

    /// <summary>
    /// Safety timeout: a key held past this long without release abandons the
    /// gesture, so a stuck key can never strand the consumer in Diving.
    /// </summary>
    public const long MaxHoldMs = 5000;

    private readonly IClock _clock;
    private long _pressTick;

    public HoldDiveController(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    public HoldDivePhase Phase { get; private set; } = HoldDivePhase.Idle;

    /// <summary>True while the gesture owns the key (hold, dive, or commit).</summary>
    public bool IsActive => Phase is HoldDivePhase.WaitingHold or HoldDivePhase.Diving or HoldDivePhase.Committing;

    /// <summary>WaitingHold became Diving — the hold crossed the threshold.</summary>
    public event Action? HoldThresholdReached;

    /// <summary>The key was released before the threshold — a plain tap.</summary>
    public event Action? TapReleased;

    /// <summary>The key was released after the threshold — commit the dive.</summary>
    public event Action? DiveCommitted;

    /// <summary>Esc / focus loss / timeout — restore the pre-gesture state.</summary>
    public event Action? DiveCancelled;

    /// <summary>
    /// Feed a KeyDown. Auto-repeat (the Win32 repeat flag) is ignored: the
    /// hold timer must keep running from the FIRST press, not restart. A
    /// second non-repeat press while the gesture is active is ignored too —
    /// the key is already held.
    /// </summary>
    public void OnKeyDown(bool isRepeat)
    {
        if (isRepeat) return;
        if (IsActive) return;

        Phase = HoldDivePhase.WaitingHold;
        _pressTick = _clock.TickCount64;
    }

    /// <summary>
    /// Feed the physical key release. Before the threshold it is a tap (the
    /// legacy overview toggle); after it, the dive commits.
    /// </summary>
    public void OnKeyUp()
    {
        switch (Phase)
        {
            case HoldDivePhase.WaitingHold:
                Phase = HoldDivePhase.Idle;
                TapReleased?.Invoke();
                break;
            case HoldDivePhase.Diving:
                Phase = HoldDivePhase.Committing;
                DiveCommitted?.Invoke();
                break;
        }
    }

    /// <summary>
    /// Advance the hold/timeout timers. Call from the consumer's poll tick
    /// while the gesture is active.
    /// </summary>
    public void Tick()
    {
        long elapsed = _clock.TickCount64 - _pressTick;

        if (Phase == HoldDivePhase.WaitingHold && elapsed >= HoldThresholdMs)
        {
            Phase = HoldDivePhase.Diving;
            HoldThresholdReached?.Invoke();
            return;
        }

        if (IsActive && elapsed >= MaxHoldMs)
            Cancel();
    }

    /// <summary>Abandon the gesture (Esc, Alt+Tab, Alt released, timeout).</summary>
    public void Cancel()
    {
        if (Phase is not (HoldDivePhase.WaitingHold or HoldDivePhase.Diving)) return;

        Phase = HoldDivePhase.Cancelled;
        DiveCancelled?.Invoke();
    }

    /// <summary>The consumer finished committing the dive; go back to Idle.</summary>
    public void Complete()
    {
        if (Phase == HoldDivePhase.Committing)
            Phase = HoldDivePhase.Idle;
    }
}