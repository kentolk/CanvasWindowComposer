using System;

namespace CanvasDesktop;

/// <summary>
/// Pure gesture state machine for the global Alt+LMB window drag and
/// Alt+RMB window resize. No Win32/WinForms: the caller feeds screen-space
/// cursor positions and reads back the resulting screen rect.
/// </summary>
internal sealed class WindowGestureController
{
    private enum Mode { None, Drag, Resize }

    /// <summary>
    /// The edge or corner an Alt+RMB grab landed on. Grabbing the middle of a
    /// side resizes that side alone; a corner grab resizes both axes.
    /// </summary>
    private enum ResizeZone { Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

    /// <summary>How close to an edge the grab point must be to take that edge.</summary>
    private const int ZoneThresholdPx = 12;

    private Mode _mode;
    private IntPtr _target;
    private WindowRect _original;
    private WindowRect _current;
    private int _startX, _startY;
    private ResizeZone _zone;

    public bool IsActive => _mode != Mode.None;
    public IntPtr TargetHWnd => _target;
    public WindowRect CurrentRect => _current;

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
    /// windows. The grabbed edge or corner is hit-tested from the grab point:
    /// the middle of a side takes that side alone, a corner takes both axes,
    /// and an interior grab takes the nearest edge.
    /// </summary>
    public bool BeginResize(IntPtr hWnd, int startScreenX, int startScreenY, WindowRect windowRect, bool resizable, WidgetMode widgetMode)
    {
        if (!resizable || widgetMode == WidgetMode.Fixed) return false;
        Begin(hWnd, startScreenX, startScreenY, windowRect);
        _mode = Mode.Resize;
        _zone = HitTestZone(startScreenX, startScreenY, windowRect);
        return true;
    }

    private static ResizeZone HitTestZone(int x, int y, WindowRect windowRect)
    {
        int left = x - windowRect.X;
        int right = windowRect.X + windowRect.W - x;
        int top = y - windowRect.Y;
        int bottom = windowRect.Y + windowRect.H - y;

        bool nearLeft = left <= ZoneThresholdPx;
        bool nearRight = right <= ZoneThresholdPx;
        bool nearTop = top <= ZoneThresholdPx;
        bool nearBottom = bottom <= ZoneThresholdPx;

        if (nearLeft && nearTop) return ResizeZone.TopLeft;
        if (nearLeft && nearBottom) return ResizeZone.BottomLeft;
        if (nearRight && nearTop) return ResizeZone.TopRight;
        if (nearRight && nearBottom) return ResizeZone.BottomRight;
        if (nearLeft) return ResizeZone.Left;
        if (nearRight) return ResizeZone.Right;
        if (nearTop) return ResizeZone.Top;
        if (nearBottom) return ResizeZone.Bottom;

        // Interior grab: take the nearest edge.
        int min = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        if (min == left) return ResizeZone.Left;
        if (min == right) return ResizeZone.Right;
        if (min == top) return ResizeZone.Top;
        return ResizeZone.Bottom;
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
            int x = _original.X, y = _original.Y, w = _original.W, h = _original.H;

            switch (_zone)
            {
                case ResizeZone.Left:
                    w = Math.Max(Canvas.MinWindowWidth, _original.W - dx);
                    x = _original.X + _original.W - w;
                    break;
                case ResizeZone.Right:
                    w = Math.Max(Canvas.MinWindowWidth, _original.W + dx);
                    break;
                case ResizeZone.Top:
                    h = Math.Max(Canvas.MinWindowHeight, _original.H - dy);
                    y = _original.Y + _original.H - h;
                    break;
                case ResizeZone.Bottom:
                    h = Math.Max(Canvas.MinWindowHeight, _original.H + dy);
                    break;
                case ResizeZone.TopLeft:
                    w = Math.Max(Canvas.MinWindowWidth, _original.W - dx);
                    x = _original.X + _original.W - w;
                    h = Math.Max(Canvas.MinWindowHeight, _original.H - dy);
                    y = _original.Y + _original.H - h;
                    break;
                case ResizeZone.TopRight:
                    w = Math.Max(Canvas.MinWindowWidth, _original.W + dx);
                    h = Math.Max(Canvas.MinWindowHeight, _original.H - dy);
                    y = _original.Y + _original.H - h;
                    break;
                case ResizeZone.BottomLeft:
                    w = Math.Max(Canvas.MinWindowWidth, _original.W - dx);
                    x = _original.X + _original.W - w;
                    h = Math.Max(Canvas.MinWindowHeight, _original.H + dy);
                    break;
                case ResizeZone.BottomRight:
                    w = Math.Max(Canvas.MinWindowWidth, _original.W + dx);
                    h = Math.Max(Canvas.MinWindowHeight, _original.H + dy);
                    break;
            }
            _current = new WindowRect(x, y, w, h);
        }
        return _current;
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