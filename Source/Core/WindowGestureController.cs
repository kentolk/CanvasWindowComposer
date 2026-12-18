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

    private Mode _mode;
    private IntPtr _target;
    private WindowRect _original;
    private WindowRect _current;
    private int _startX, _startY;
    // Resize: the corner held fixed while the cursor drives the opposite one.
    private int _anchorX, _anchorY;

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
    /// windows. The anchor corner is the one opposite the cursor's quadrant
    /// relative to the window centre (driftwm-style): grabbing the top-left
    /// corner pins the bottom-right one, and so on.
    /// </summary>
    public bool BeginResize(IntPtr hWnd, int startScreenX, int startScreenY, WindowRect windowRect, bool resizable, WidgetMode widgetMode)
    {
        if (!resizable || widgetMode == WidgetMode.Fixed) return false;
        Begin(hWnd, startScreenX, startScreenY, windowRect);
        _mode = Mode.Resize;

        bool leftOfCentre = startScreenX < windowRect.X + windowRect.W / 2;
        bool aboveCentre = startScreenY < windowRect.Y + windowRect.H / 2;
        _anchorX = leftOfCentre ? windowRect.X + windowRect.W : windowRect.X;
        _anchorY = aboveCentre ? windowRect.Y + windowRect.H : windowRect.Y;
        return true;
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
            int w = Math.Max(Canvas.MinWindowWidth, Math.Abs(screenX - _anchorX));
            int h = Math.Max(Canvas.MinWindowHeight, Math.Abs(screenY - _anchorY));
            int x = screenX < _anchorX ? _anchorX - w : _anchorX;
            int y = screenY < _anchorY ? _anchorY - h : _anchorY;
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