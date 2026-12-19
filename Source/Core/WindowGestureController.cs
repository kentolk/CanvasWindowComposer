using System;

namespace CanvasDesktop;

/// <summary>
/// Which axis of an Alt+RMB resize the grab point landed on: the minimum
/// edge (left/top), the maximum edge (right/bottom), the centre band
/// (resize grows/shrinks symmetrically around the fixed centre), or
/// Pinned (the axis does not change at all — an edge grab resizes only its
/// own side even while the cursor also moves along the other axis).
/// </summary>
internal enum ResizeAxis { Min, Center, Max, Pinned }

/// <summary>
/// Pure gesture state machine for the global Alt+LMB window drag and
/// Alt+RMB window resize. No Win32/WinForms: the caller feeds screen-space
/// cursor positions and reads back the resulting screen rect.
/// </summary>
internal sealed class WindowGestureController
{
    private enum Mode { None, Drag, Resize }

    /// <summary>
    /// AltSnap's CenterFraction (default 24): the grab point is hit-tested
    /// per axis into nine boxes — the corner regions get (100-24)/2 = 38%
    /// of the window's size, the middle band 24%. A corner grab resizes both
    /// axes, a side grab one, and a dead-centre grab resizes from the centre.
    /// </summary>
    private const int CenterFraction = 24;

    private Mode _mode;
    private IntPtr _target;
    private WindowRect _original;
    private WindowRect _current;
    private int _startX, _startY;
    private ResizeAxis _axisX, _axisY;

    public bool IsActive => _mode != Mode.None;
    public IntPtr TargetHWnd => _target;
    public WindowRect CurrentRect => _current;

    /// <summary>Which axis of the last resize gesture the grab landed on.</summary>
    public ResizeAxis AxisX => _axisX;
    public ResizeAxis AxisY => _axisY;

    /// <summary>Starts a move gesture. Rejected for Fixed widgets.</summary>
    public bool BeginDrag(IntPtr hWnd, int startScreenX, int startScreenY, WindowRect windowRect, WidgetMode widgetMode)
    {
        if (widgetMode == WidgetMode.Fixed) return false;
        Begin(hWnd, startScreenX, startScreenY, windowRect);
        _mode = Mode.Drag;
        return true;
    }

    /// <summary>
    /// Starts a resize gesture. Rejected for Fixed widgets and non-resizable
    /// windows. The grab point is hit-tested per axis into AltSnap's nine-box
    /// layout: a corner grab (both axes on an outer band) resizes the two
    /// adjacent sides, an edge grab (one outer band, the other axis centred)
    /// resizes only the grabbed side — the perpendicular axis is pinned — and
    /// a centre-band grab resizes symmetrically around the centre.
    /// </summary>
    public bool BeginResize(IntPtr hWnd, int startScreenX, int startScreenY, WindowRect windowRect, bool resizable, WidgetMode widgetMode)
    {
        if (!resizable || widgetMode == WidgetMode.Fixed) return false;
        Begin(hWnd, startScreenX, startScreenY, windowRect);
        _mode = Mode.Resize;
        _axisX = AxisFor(startScreenX - windowRect.X, windowRect.W);
        _axisY = AxisFor(startScreenY - windowRect.Y, windowRect.H);
        // An edge grab means exactly one side: the centred perpendicular axis
        // must not grow symmetrically while the grabbed edge follows the cursor.
        if (_axisX != ResizeAxis.Center && _axisY == ResizeAxis.Center)
            _axisY = ResizeAxis.Pinned;
        else if (_axisY != ResizeAxis.Center && _axisX == ResizeAxis.Center)
            _axisX = ResizeAxis.Pinned;
        return true;
    }

    /// <summary>
    /// AltSnap SetEdgeAndOffsetCF: an offset below (size * 38) / 100 takes the
    /// minimum edge, below (size * 62) / 100 the centre band, above the maximum.
    /// </summary>
    private static ResizeAxis AxisFor(int offset, int size)
    {
        int side = (100 - CenterFraction) / 2;   // 38
        int centreEnd = 100 - side;              // 62
        if (offset < (size * side) / 100) return ResizeAxis.Min;
        if (offset < (size * centreEnd) / 100) return ResizeAxis.Center;
        return ResizeAxis.Max;
    }

    private void Begin(IntPtr hWnd, int startX, int startY, WindowRect windowRect)
    {
        _target = hWnd;
        _original = windowRect;
        _current = windowRect;
        _startX = startX;
        _startY = startY;
    }

    /// <summary>Screen rect after applying the cursor position; null when inactive.</summary>
    public WindowRect? Update(int screenX, int screenY)
    {
        if (_mode == Mode.None) return null;

        if (_mode == Mode.Drag)
        {
            _current = new WindowRect(
                _original.X + (screenX - _startX),
                _original.Y + (screenY - _startY),
                _original.W,
                _original.H);
        }
        else
        {
            // Delta, not absolute: the grabbed edge follows the cursor's movement
            // from the grab point, so it never jumps to the cursor on the first
            // move event (AltSnap-style).
            int dx = screenX - _startX;
            int dy = screenY - _startY;
            _current = new WindowRect(
                Resize(_original.X, _original.W, dx, _axisX, Canvas.MinWindowWidth),
                Resize(_original.Y, _original.H, dy, _axisY, Canvas.MinWindowHeight),
                ResizeSize(_original.W, dx, _axisX, Canvas.MinWindowWidth),
                ResizeSize(_original.H, dy, _axisY, Canvas.MinWindowHeight));
        }
        return _current;
    }

    /// <summary>Origin of an axis after a delta resize.</summary>
    private static int Resize(int origin, int extent, int delta, ResizeAxis axis, int min)
    {
        if (axis == ResizeAxis.Pinned) return origin;
        int size = ResizeSize(extent, delta, axis, min);
        return axis switch
        {
            ResizeAxis.Min => origin + extent - size,
            ResizeAxis.Max => origin,
            _ => origin + (extent - size) / 2, // Center: keep the centre fixed
        };
    }

    /// <summary>New extent of an axis after a delta resize.</summary>
    private static int ResizeSize(int extent, int delta, ResizeAxis axis, int min)
    {
        if (axis == ResizeAxis.Pinned) return extent;
        int size = axis switch
        {
            ResizeAxis.Min => extent - delta,
            ResizeAxis.Max => extent + delta,
            _ => extent + 2 * delta,
        };
        return Math.Max(min, size);
    }

    /// <summary>Commits the gesture and returns the final rect; default when inactive.</summary>
    public WindowRect End()
    {
        if (_mode == Mode.None) return default;
        WindowRect final = _current;
        _mode = Mode.None;
        _target = IntPtr.Zero;
        return final;
    }

    /// <summary>Aborts the gesture; the caller restores the original rect.</summary>
    public void Cancel()
    {
        _mode = Mode.None;
        _target = IntPtr.Zero;
        _current = default;
    }
}