using System;

namespace CanvasDesktop;

/// <summary>One interpolated overview camera state produced by a zoom animation.</summary>
internal readonly record struct ZoomFrame(double X, double Y, double Zoom);

/// <summary>
/// Smooth cursor-anchored zoom (step 8.3): interpolates the zoom toward a
/// target while keeping the same world point pinned under the cursor. The
/// camera math mirrors <see cref="OverviewCamera.ZoomToCursor"/> —
/// X = anchorWorld - cursorVirtual / zoom — so every intermediate frame
/// leaves the anchor exactly where the wheel would have left it. Passive
/// like <see cref="CameraAnimator"/>: the caller ticks it and applies the
/// frames; the animation retargets cleanly mid-flight.
/// </summary>
internal sealed class ZoomAnimationAnchor
{
    public const long DefaultDurationMs = 140;

    private readonly IClock _clock;
    private double _startZoom;
    private double _targetZoom;
    private double _anchorWorldX;
    private double _anchorWorldY;
    private int _cursorVirtualX;
    private int _cursorVirtualY;
    private double _minZoom;
    private double _maxZoom;
    private long _startTick;
    private long _durationMs;
    private bool _animating;

    public ZoomAnimationAnchor(IClock? clock = null)
    {
        _clock = clock ?? SystemClock.Instance;
    }

    public bool IsAnimating => _animating;

    /// <summary>
    /// Begin interpolating from <paramref name="currentZoom"/> toward
    /// <paramref name="targetZoom"/> (both clamped to the min/max range)
    /// while (<paramref name="anchorWorldX"/>, <paramref name="anchorWorldY"/>)
    /// stays pinned under the cursor's virtual-screen position. Calling it
    /// mid-flight restarts the run from wherever the zoom has reached.
    /// </summary>
    public void Start(
        double currentZoom, double targetZoom,
        double anchorWorldX, double anchorWorldY,
        int cursorVirtualX, int cursorVirtualY,
        double minZoom, double maxZoom,
        long durationMs = DefaultDurationMs)
    {
        double start = Math.Clamp(currentZoom, minZoom, maxZoom);
        double target = Math.Clamp(targetZoom, minZoom, maxZoom);
        if (Math.Abs(target - start) < 1e-9)
        {
            _animating = false;
            return;
        }

        _startZoom = start;
        _targetZoom = target;
        _anchorWorldX = anchorWorldX;
        _anchorWorldY = anchorWorldY;
        _cursorVirtualX = cursorVirtualX;
        _cursorVirtualY = cursorVirtualY;
        _minZoom = minZoom;
        _maxZoom = maxZoom;
        _startTick = _clock.TickCount64;
        _durationMs = Math.Max(1, durationMs);
        _animating = true;
    }

    /// <summary>
    /// Advance one frame. Returns null when no animation is running; the
    /// final call returns the exactly-targeted frame and stops the animation.
    /// </summary>
    public ZoomFrame? Tick()
    {
        if (!_animating) return null;

        long elapsed = _clock.TickCount64 - _startTick;
        double t = Math.Clamp(elapsed / (double)_durationMs, 0.0, 1.0);
        double eased = EaseOutCubic(t);

        // Geometric interpolation: equal zoom ratios feel like equal wheel
        // deltas, so the run reads linear to the wheel.
        double zoom = Math.Clamp(
            _startZoom * Math.Pow(_targetZoom / _startZoom, eased),
            _minZoom, _maxZoom);
        if (t >= 1.0)
        {
            zoom = _targetZoom;
            _animating = false;
        }

        return new ZoomFrame(
            _anchorWorldX - _cursorVirtualX / zoom,
            _anchorWorldY - _cursorVirtualY / zoom,
            zoom);
    }

    /// <summary>Stop mid-flight; the camera keeps whatever it last reached.</summary>
    public void Cancel() => _animating = false;

    private static double EaseOutCubic(double t) => 1.0 - Math.Pow(1.0 - t, 3.0);
}