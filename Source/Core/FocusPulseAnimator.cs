using System;

namespace CanvasDesktop;

/// <summary>
/// Pure timing core of the opt-in focus pulse (step 19): a smooth sine
/// ease-in over a short rise and a sine ease-out over the longer fall, plus
/// a per-window cooldown so a fast Alt+Tab or FocusFollowsMouse switch
/// (step 9.1) cannot strobe the overlay.
/// </summary>
internal sealed class FocusPulseAnimator
{
    public const int DefaultDurationMs = 500;
    public const int DefaultFadeInMs = 160;
    public const double DefaultMaxAlpha = 0.25;
    public const int DefaultCooldownMs = 600;

    private readonly int _durationMs;
    private readonly int _fadeInMs;
    private readonly double _maxAlpha;
    private readonly int _cooldownMs;

    private IntPtr _currentHWnd;
    private long _startTime;
    private IntPtr _lastHWnd = IntPtr.Zero;
    private long _lastTriggerMs;

    public FocusPulseAnimator(
        int durationMs = DefaultDurationMs,
        int fadeInMs = DefaultFadeInMs,
        double maxAlpha = DefaultMaxAlpha,
        int cooldownMs = DefaultCooldownMs)
    {
        _durationMs = Math.Max(2, durationMs);
        // The fall must keep at least 1ms, and the rise never outgrows it.
        _fadeInMs = Math.Clamp(fadeInMs, 1, _durationMs - 1);
        _maxAlpha = Math.Clamp(maxAlpha, 0.0, 1.0);
        _cooldownMs = Math.Max(0, cooldownMs);
    }

    public IntPtr CurrentHWnd => _currentHWnd;
    public bool IsActive => _currentHWnd != IntPtr.Zero;
    public double MaxAlpha => _maxAlpha;

    /// <summary>
    /// Starts a pulse for <paramref name="hWnd"/>. Refused (false) for the
    /// zero handle and for a re-focus of the window that pulsed last within
    /// the cooldown — re-pulsing the same window is what strobes.
    /// </summary>
    public bool Trigger(IntPtr hWnd, long nowMs)
    {
        if (hWnd == IntPtr.Zero) return false;
        if (hWnd == _lastHWnd && nowMs - _lastTriggerMs < _cooldownMs) return false;
        _lastHWnd = hWnd;
        _lastTriggerMs = nowMs;
        _currentHWnd = hWnd;
        _startTime = nowMs;
        return true;
    }

    /// <summary>
    /// Alpha of the pulse at <paramref name="nowMs"/> (clamped to
    /// [0, MaxAlpha]); once the pulse has run its course this completes it
    /// and returns 0. The curve is (1 - cos(pi * phase)) / 2 over each
    /// phase, so both ends are smooth — no instant jumps anywhere.
    /// </summary>
    public double Tick(long nowMs)
    {
        if (_currentHWnd == IntPtr.Zero) return 0;
        double elapsed = Math.Max(0, nowMs - _startTime);
        if (elapsed >= _durationMs)
        {
            _currentHWnd = IntPtr.Zero;
            return 0;
        }

        double phase = elapsed <= _fadeInMs
            ? elapsed / _fadeInMs
            : 1 - (elapsed - _fadeInMs) / (double)(_durationMs - _fadeInMs);
        double eased = (1 - Math.Cos(Math.PI * phase)) / 2;
        return Math.Clamp(_maxAlpha * eased, 0, _maxAlpha);
    }

    /// <summary>Stops the pulse mid-flight (pause / flag off / dispose).</summary>
    public void Cancel() => _currentHWnd = IntPtr.Zero;
}