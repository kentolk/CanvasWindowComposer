using System;
using System.Collections.Generic;

namespace CanvasDesktop;

internal sealed record EdgePanConfig(
    bool Enabled = false,
    int EdgeThicknessPx = 4,
    double SpeedPxPerSec = 900,
    int InterMonitorDelayMs = 200);

/// <summary>
/// Converts cursor proximity to a display edge into screen-space canvas pan
/// deltas. Inter-monitor seams are delayed so crossing between displays does
/// not immediately scroll the canvas.
/// </summary>
internal sealed class EdgePanController
{
    private const double MaxDeltaMs = 50;

    private readonly EdgePanConfig _config;
    private bool _hasLastTick;
    private long _lastTickMs;
    private long? _leftSeamSince;
    private long? _rightSeamSince;
    private long? _topSeamSince;
    private long? _bottomSeamSince;
    private double _xAccumulator;
    private double _yAccumulator;
    private int _xDirection;
    private int _yDirection;

    public EdgePanController(EdgePanConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (config.EdgeThicknessPx < 0)
            throw new ArgumentOutOfRangeException(nameof(config), "Edge thickness cannot be negative.");
        if (!double.IsFinite(config.SpeedPxPerSec) || config.SpeedPxPerSec < 0)
            throw new ArgumentOutOfRangeException(nameof(config), "Pan speed must be finite and non-negative.");
        if (config.InterMonitorDelayMs < 0)
            throw new ArgumentOutOfRangeException(nameof(config), "Inter-monitor delay cannot be negative.");
    }

    /// <summary>
    /// Returns screen-space deltas for <see cref="Canvas.Pan"/>. A positive
    /// delta moves the visible canvas right/down; therefore right/bottom edges
    /// produce negative deltas to reveal content beyond those edges.
    /// </summary>
    public (int dx, int dy) Tick(
        int cursorX,
        int cursorY,
        IReadOnlyList<ScreenRect> monitors,
        long nowMs,
        bool isDraggingWindow)
    {
        ArgumentNullException.ThrowIfNull(monitors);
        double dtMs = GetDeltaTime(nowMs);

        if ((!_config.Enabled && !isDraggingWindow) ||
            _config.EdgeThicknessPx == 0 ||
            _config.SpeedPxPerSec == 0 ||
            monitors.Count == 0)
        {
            ResetActiveState();
            return (0, 0);
        }

        ScreenRect? current = FindMonitorAt(cursorX, cursorY, monitors);
        if (current is not ScreenRect monitor)
        {
            ResetActiveState();
            return (0, 0);
        }

        int horizontal = GetHorizontalEdge(cursorX, monitor);
        int vertical = GetVerticalEdge(cursorY, monitor);

        bool leftSeam = horizontal < 0 && TouchesLeftMonitor(cursorY, monitor, monitors);
        bool rightSeam = horizontal > 0 && TouchesRightMonitor(cursorY, monitor, monitors);
        bool topSeam = vertical < 0 && TouchesTopMonitor(cursorX, monitor, monitors);
        bool bottomSeam = vertical > 0 && TouchesBottomMonitor(cursorX, monitor, monitors);

        bool panLeft = IsReady(horizontal < 0, leftSeam, nowMs, ref _leftSeamSince);
        bool panRight = IsReady(horizontal > 0, rightSeam, nowMs, ref _rightSeamSince);
        bool panUp = IsReady(vertical < 0, topSeam, nowMs, ref _topSeamSince);
        bool panDown = IsReady(vertical > 0, bottomSeam, nowMs, ref _bottomSeamSince);

        int xDirection = panLeft ? 1 : panRight ? -1 : 0;
        int yDirection = panUp ? 1 : panDown ? -1 : 0;

        double x = Accumulate(ref _xAccumulator, ref _xDirection, xDirection, dtMs);
        double y = Accumulate(ref _yAccumulator, ref _yDirection, yDirection, dtMs);
        return (ToIntDelta(x, ref _xAccumulator), ToIntDelta(y, ref _yAccumulator));
    }

    public void Reset()
    {
        _hasLastTick = false;
        ResetActiveState();
    }

    private double GetDeltaTime(long nowMs)
    {
        if (!_hasLastTick)
        {
            _hasLastTick = true;
            _lastTickMs = nowMs;
            return 0;
        }

        double elapsed = (double)nowMs - _lastTickMs;
        _lastTickMs = nowMs;
        return Math.Clamp(elapsed, 0, MaxDeltaMs);
    }

    private void ResetActiveState()
    {
        _leftSeamSince = null;
        _rightSeamSince = null;
        _topSeamSince = null;
        _bottomSeamSince = null;
        _xAccumulator = 0;
        _yAccumulator = 0;
        _xDirection = 0;
        _yDirection = 0;
    }

    private static ScreenRect? FindMonitorAt(int x, int y, IReadOnlyList<ScreenRect> monitors)
    {
        foreach (ScreenRect monitor in monitors)
        {
            if (monitor.Width <= 0 || monitor.Height <= 0)
                continue;

            long right = (long)monitor.X + monitor.Width;
            long bottom = (long)monitor.Y + monitor.Height;
            if (x >= monitor.X && x < right && y >= monitor.Y && y < bottom)
                return monitor;
        }

        return null;
    }

    private int GetHorizontalEdge(int cursorX, ScreenRect monitor)
    {
        long left = monitor.X;
        long right = left + monitor.Width;
        int thickness = EffectiveThickness(monitor.Width);
        bool atLeft = cursorX < left + thickness;
        bool atRight = cursorX >= right - thickness;

        if (atLeft && atRight)
            return cursorX - left <= right - 1 - cursorX ? -1 : 1;
        if (atLeft) return -1;
        if (atRight) return 1;
        return 0;
    }

    private int GetVerticalEdge(int cursorY, ScreenRect monitor)
    {
        long top = monitor.Y;
        long bottom = top + monitor.Height;
        int thickness = EffectiveThickness(monitor.Height);
        bool atTop = cursorY < top + thickness;
        bool atBottom = cursorY >= bottom - thickness;

        if (atTop && atBottom)
            return cursorY - top <= bottom - 1 - cursorY ? -1 : 1;
        if (atTop) return -1;
        if (atBottom) return 1;
        return 0;
    }

    private int EffectiveThickness(int dimension) =>
        Math.Min(_config.EdgeThicknessPx, Math.Max(1, dimension / 2 + dimension % 2));

    private static bool TouchesLeftMonitor(int cursorY, ScreenRect monitor, IReadOnlyList<ScreenRect> monitors)
    {
        foreach (ScreenRect other in monitors)
        {
            if (other.Width > 0 && other.Height > 0 &&
                (long)other.X + other.Width == monitor.X &&
                cursorY >= other.Y && (long)cursorY < (long)other.Y + other.Height)
                return true;
        }
        return false;
    }

    private static bool TouchesRightMonitor(int cursorY, ScreenRect monitor, IReadOnlyList<ScreenRect> monitors)
    {
        long right = (long)monitor.X + monitor.Width;
        foreach (ScreenRect other in monitors)
        {
            if (other.Width > 0 && other.Height > 0 &&
                other.X == right &&
                cursorY >= other.Y && (long)cursorY < (long)other.Y + other.Height)
                return true;
        }
        return false;
    }

    private static bool TouchesTopMonitor(int cursorX, ScreenRect monitor, IReadOnlyList<ScreenRect> monitors)
    {
        foreach (ScreenRect other in monitors)
        {
            if (other.Width > 0 && other.Height > 0 &&
                (long)other.Y + other.Height == monitor.Y &&
                cursorX >= other.X && (long)cursorX < (long)other.X + other.Width)
                return true;
        }
        return false;
    }

    private static bool TouchesBottomMonitor(int cursorX, ScreenRect monitor, IReadOnlyList<ScreenRect> monitors)
    {
        long bottom = (long)monitor.Y + monitor.Height;
        foreach (ScreenRect other in monitors)
        {
            if (other.Width > 0 && other.Height > 0 &&
                other.Y == bottom &&
                cursorX >= other.X && (long)cursorX < (long)other.X + other.Width)
                return true;
        }
        return false;
    }

    private bool IsReady(bool atEdge, bool atSeam, long nowMs, ref long? seamSince)
    {
        if (!atEdge)
        {
            seamSince = null;
            return false;
        }

        if (!atSeam)
        {
            seamSince = null;
            return true;
        }

        seamSince ??= nowMs;
        return (double)nowMs - seamSince.Value >= _config.InterMonitorDelayMs;
    }

    private double Accumulate(ref double accumulator, ref int previousDirection, int direction, double dtMs)
    {
        if (direction == 0)
        {
            accumulator = 0;
            previousDirection = 0;
            return 0;
        }

        if (previousDirection != direction)
            accumulator = 0;
        previousDirection = direction;
        accumulator += direction * _config.SpeedPxPerSec * dtMs / 1000;
        return accumulator;
    }

    private static int ToIntDelta(double value, ref double accumulator)
    {
        if (value >= int.MaxValue)
        {
            accumulator = 0;
            return int.MaxValue;
        }
        if (value <= int.MinValue)
        {
            accumulator = 0;
            return int.MinValue;
        }

        int delta = (int)value;
        accumulator = value - delta;
        return delta;
    }
}
