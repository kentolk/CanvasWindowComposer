using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

internal enum WindowState { Normal, Minimized, Maximized }

internal struct WorldRect
{
    public double X, Y, W, H;
    public WindowState State;
    public long ZOrder;
    public bool PinnedToScreen;
}

/// <summary>Screen-space projection of a <see cref="WorldRect"/>.</summary>
internal readonly record struct WindowRect(int X, int Y, int W, int H);

internal struct CanvasState
{
    public double CamX, CamY, Zoom;
    public Dictionary<IntPtr, WorldRect> Windows;
}

/// <summary>
/// Pure model: camera + world map + projections.
/// No Win32 knowledge — WindowManager consumes this to apply state.
/// </summary>
internal sealed class Canvas
{
    internal const int MinWindowWidth = 200;
    internal const int MinWindowHeight = 100;

    private double _camX, _camY;
    private double _zoom = 1.0;
    private long _foregroundCounter;
    private List<IntPtr> _mruCycle = new();
    private int _mruCycleIndex;
    private bool _mruCycling;
    private TrackedWindowMetadata? _mruMetadata;
    private IReadOnlyList<SnapGuide> _activeSnapGuides = Array.Empty<SnapGuide>();
    private IReadOnlyList<WorldRect> _activeClusterRects = Array.Empty<WorldRect>();

    private readonly Dictionary<IntPtr, WorldRect> _windows = new();

    public double CamX => _camX;
    public double CamY => _camY;
    public double Zoom => _zoom;
    public IReadOnlyDictionary<IntPtr, WorldRect> Windows => _windows;

    /// <summary>
    /// Detached copy of the world map for long-running readers (timer ticks
    /// that do per-window P/Invoke). Enumerating the live dictionary instead
    /// lets a concurrent registration/removal bump the version mid-loop and
    /// kill the enumeration with "Collection was modified". Returns null when
    /// a concurrent mutation interrupts even the copy — the caller skips its
    /// pass; the next tick re-evaluates.
    /// </summary>
    public KeyValuePair<IntPtr, WorldRect>[]? SnapshotWindows()
    {
        try
        {
            return _windows.ToArray();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // ==================== PROJECTIONS ====================

    public (int x, int y) WorldToScreen(double wx, double wy)
    {
        return (
            (int)((wx - _camX) * _zoom),
            (int)((wy - _camY) * _zoom)
        );
    }

    public (int w, int h) WorldToScreenSize(double ww, double wh)
    {
        return (
            Math.Max(MinWindowWidth, (int)Math.Ceiling(ww * _zoom)),
            Math.Max(MinWindowHeight, (int)Math.Ceiling(wh * _zoom))
        );
    }

    /// <summary>Project a world rect to its on-screen position + size in one shot.</summary>
    public WindowRect WorldToScreen(WorldRect world)
    {
        var (x, y) = WorldToScreen(world.X, world.Y);
        var (w, h) = WorldToScreenSize(world.W, world.H);
        return new WindowRect(x, y, w, h);
    }

    public (double x, double y) ScreenToWorld(int sx, int sy)
    {
        return (
            sx / _zoom + _camX,
            sy / _zoom + _camY
        );
    }

    public (double w, double h) ScreenToWorldSize(int sw, int sh)
    {
        return (sw / _zoom, sh / _zoom);
    }

    // ==================== CAMERA ====================

    /// <summary>Raised when the camera moves.</summary>
    public event Action? CameraChanged;

    /// <summary>Raised when a window is collapsed or expanded.</summary>
    public event Action<IntPtr>? CollapseChanged;

    /// <summary>Raised when a window is maximized or restored from maximize.</summary>
    public event Action<IntPtr>? MaximizeChanged;

    /// <summary>Raised when a window is pinned to the physical screen or returned to the canvas.</summary>
    public event Action<IntPtr>? PinnedChanged;

    /// <summary>Raised when a window is stamped as the new foreground via <see cref="BringToForeground"/>.</summary>
    public event Action<IntPtr>? FrontChanged;

    /// <summary>Raised when the caller explicitly commits canvas state to the system.</summary>
    public event Action? Committed;

    /// <summary>
    /// Raised when a tracked window leaves the canvas — closed, or gone stale.
    /// Fires only for windows that were actually present, which is what makes it
    /// usable as a "a real window just vanished" signal; the raw
    /// EVENT_OBJECT_DESTROY stream includes every tooltip and flyout on the
    /// system.
    /// </summary>
    public event Action<IntPtr>? WindowRemoved;
    public event Action? SnapVisualsChanged;

    public IReadOnlyList<SnapGuide> ActiveSnapGuides => _activeSnapGuides;
    public IReadOnlyList<WorldRect> ActiveClusterRects => _activeClusterRects;

    public void SetSnapVisuals(IReadOnlyList<SnapGuide> guides, IReadOnlyList<WorldRect> clusterRects)
    {
        _activeSnapGuides = new List<SnapGuide>(guides);
        _activeClusterRects = new List<WorldRect>(clusterRects);
        SnapVisualsChanged?.Invoke();
    }


    /// <summary>Propagate current canvas state to the system (reproject real windows).</summary>
    public void Commit()
    {
        Committed?.Invoke();
    }

    public void SetCamera(double camX, double camY)
    {
        _camX = camX;
        _camY = camY;
        CameraChanged?.Invoke();
    }

    /// <summary>
    /// Set camera position and zoom in one step, raising <see cref="CameraChanged"/>
    /// once. Zoom is clamped to the same range the overview uses.
    /// </summary>
    public void SetView(double camX, double camY, double zoom)
    {
        _camX = camX;
        _camY = camY;
        _zoom = Math.Clamp(zoom, OverviewCamera.ZoomMin, OverviewCamera.ZoomMax);
        CameraChanged?.Invoke();
    }

    public void Pan(int screenDx, int screenDy)
    {
        _camX -= screenDx / _zoom;
        _camY -= screenDy / _zoom;
        CameraChanged?.Invoke();
    }

    /// <summary>Center the camera on a world-space rectangle.</summary>
    public void CenterOn(double worldX, double worldY, double worldW, double worldH, int screenW, int screenH)
    {
        _camX = worldX + worldW / 2 - screenW / (2 * _zoom);
        _camY = worldY + worldH / 2 - screenH / (2 * _zoom);
        CameraChanged?.Invoke();
    }

    /// <summary>Save current camera + world map state.</summary>
    public CanvasState SaveState()
    {
        return new CanvasState
        {
            CamX = _camX,
            CamY = _camY,
            Zoom = _zoom,
            Windows = new Dictionary<IntPtr, WorldRect>(_windows)
        };
    }

    /// <summary>Restore camera + world map from saved state.</summary>
    public void LoadState(CanvasState state)
    {
        _camX = state.CamX;
        _camY = state.CamY;
        _zoom = state.Zoom;
        _windows.Clear();
        if (state.Windows != null)
        {
            foreach (var (k, v) in state.Windows)
                _windows[k] = v;
        }
        CameraChanged?.Invoke();
    }

    public void ResetCamera()
    {
        _camX = 0;
        _camY = 0;
        _zoom = 1.0;
    }

    // ==================== WORLD MAP ====================

    /// <summary>Register a window at the given world position, or update position of an existing one.</summary>
    public void SetWindow(IntPtr hWnd, double wx, double wy, double ww, double wh)
    {
        if (_windows.TryGetValue(hWnd, out var existing))
        {
            existing.X = wx; existing.Y = wy; existing.W = ww; existing.H = wh;
            _windows[hWnd] = existing;
        }
        else
        {
            _windows[hWnd] = new WorldRect { X = wx, Y = wy, W = ww, H = wh, ZOrder = ++_foregroundCounter };
        }
    }

    /// <summary>Register a window from its current screen position, or update position of an existing one.</summary>
    public void SetWindowFromScreen(IntPtr hWnd, int sx, int sy, int sw, int sh)
    {
        var (wx, wy) = ScreenToWorld(sx, sy);
        var (ww, wh) = ScreenToWorldSize(sw, sh);
        SetWindow(hWnd, wx, wy, ww, wh);
    }

    /// <summary>
    /// Compute the bounding box of all windows in world space.
    /// Returns (minX, minY, maxX, maxY) or null if no windows.
    /// </summary>
    public (double minX, double minY, double maxX, double maxY)? GetWorldExtents()
    {
        if (_windows.Count == 0) return null;

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;

        foreach (var (hWnd, r) in _windows)
        {
            // Pinned windows count towards the frame: the minimap draws them, so
            // leaving them out of the extents would push them outside the map
            // area and clip them straight back out of sight.
            if (r.State != WindowState.Normal) continue;
            any = true;

            if (r.X < minX) minX = r.X;
            if (r.Y < minY) minY = r.Y;
            if (r.X + r.W > maxX) maxX = r.X + r.W;
            if (r.Y + r.H > maxY) maxY = r.Y + r.H;
        }

        return any ? (minX, minY, maxX, maxY) : null;
    }

    /// <summary>
    /// Get the camera viewport in world space.
    /// screenW/screenH are the monitor dimensions.
    /// </summary>
    public (double x, double y, double w, double h) GetViewport(int screenW, int screenH)
    {
        var (wx, wy) = ScreenToWorld(0, 0);
        return (wx, wy, screenW / _zoom, screenH / _zoom);
    }

    public bool HasWindow(IntPtr hWnd) => _windows.ContainsKey(hWnd);

    public IntPtr? CurrentMruSelection
    {
        get
        {
            if (!_mruCycling) return null;
            PruneMruCycle();
            return _mruCycle.Count == 0 ? null : _mruCycle[_mruCycleIndex];
        }
    }

    public IntPtr? BeginMruCycle(TrackedWindowMetadata? metadata = null)
    {
        _mruMetadata = metadata;
        _mruCycle = new List<IntPtr>();
        foreach (var (hWnd, world) in _windows)
        {
            if (IsMruEligible(hWnd, world, metadata))
                _mruCycle.Add(hWnd);
        }
        _mruCycle.Sort((left, right) => _windows[right].ZOrder.CompareTo(_windows[left].ZOrder));
        _mruCycleIndex = 0;
        _mruCycling = true;
        return CurrentMruSelection;
    }

    public IntPtr? StepMruCycle(bool forward, TrackedWindowMetadata? metadata = null)
    {
        if (!_mruCycling)
            BeginMruCycle(metadata);

        if (metadata is not null)
            _mruMetadata = metadata;
        PruneMruCycle();
        if (_mruCycle.Count == 0)
            return null;

        _mruCycleIndex = ((_mruCycleIndex + (forward ? 1 : -1)) % _mruCycle.Count + _mruCycle.Count) % _mruCycle.Count;
        return CurrentMruSelection;
    }

    public IntPtr? CommitMruCycle()
    {
        IntPtr? selected = CurrentMruSelection;
        EndMruCycle();
        return selected;
    }

    public void CancelMruCycle() => EndMruCycle();

    private static bool IsMruEligible(IntPtr hWnd, WorldRect world, TrackedWindowMetadata? metadata) =>
        world.State != WindowState.Minimized &&
        !world.PinnedToScreen &&
        (metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None) == WidgetMode.None &&
        !(metadata?.IsExcludedFromNavigation(hWnd) ?? false);

    private void EndMruCycle()
    {
        _mruCycle.Clear();
        _mruCycleIndex = 0;
        _mruCycling = false;
        _mruMetadata = null;
    }

    private void PruneMruCycle()
    {
        _mruCycle.RemoveAll(hWnd =>
            !_windows.TryGetValue(hWnd, out var world) || !IsMruEligible(hWnd, world, _mruMetadata));
        if (_mruCycle.Count == 0)
            _mruCycleIndex = 0;
        else
            _mruCycleIndex %= _mruCycle.Count;
    }

    public void RemoveWindow(IntPtr hWnd)
    {
        if (_windows.Remove(hWnd))
        {
            _mruCycle.Remove(hWnd);
            if (_mruCycle.Count != 0)
                _mruCycleIndex %= _mruCycle.Count;
            WindowRemoved?.Invoke(hWnd);
        }
    }


    public void ClearWindows()
    {
        _windows.Clear();
    }

    // ==================== WINDOW STATE ====================

    public WindowState GetWindowState(IntPtr hWnd)
    {
        return _windows.TryGetValue(hWnd, out var r) ? r.State : WindowState.Normal;
    }

    public bool IsCollapsed(IntPtr hWnd)
    {
        return GetWindowState(hWnd) == WindowState.Minimized;
    }

    public bool IsMaximized(IntPtr hWnd)
    {
        return GetWindowState(hWnd) == WindowState.Maximized;
    }

    public bool IsPinnedToScreen(IntPtr hWnd)
    {
        return _windows.TryGetValue(hWnd, out var r) && r.PinnedToScreen;
    }

    public void SetPinnedToScreen(IntPtr hWnd, bool pinned)
    {
        if (!_windows.TryGetValue(hWnd, out var r)) return;
        if (r.PinnedToScreen == pinned) return;

        r.PinnedToScreen = pinned;
        _windows[hWnd] = r;
        if (pinned)
            PruneMruCycle();
        PinnedChanged?.Invoke(hWnd);
    }

    public void CollapseWindow(IntPtr hWnd)
    {
        SetWindowState(hWnd, WindowState.Minimized);
    }

    public void ExpandWindow(IntPtr hWnd)
    {
        if (GetWindowState(hWnd) == WindowState.Minimized)
            SetWindowState(hWnd, WindowState.Normal);
    }

    public void MaximizeWindow(IntPtr hWnd)
    {
        SetWindowState(hWnd, WindowState.Maximized);
    }

    public void UnmaximizeWindow(IntPtr hWnd)
    {
        if (GetWindowState(hWnd) == WindowState.Maximized)
            SetWindowState(hWnd, WindowState.Normal);
    }

    private void SetWindowState(IntPtr hWnd, WindowState state)
    {
        if (!_windows.TryGetValue(hWnd, out var r)) return;
        WindowState old = r.State;
        if (old == state) return;

        r.State = state;
        // Stamp the sentinel before the write-back. WorldRect is a struct,
        // so mutating r after storing it into the dictionary changes only the
        // local copy and the minimized window keeps a stale foreground stamp.
        if (state == WindowState.Minimized)
            r.ZOrder = -1;
        _windows[hWnd] = r;
        if (state == WindowState.Minimized)
            PruneMruCycle();

        if (old == WindowState.Minimized || state == WindowState.Minimized)
            CollapseChanged?.Invoke(hWnd);
        if (old == WindowState.Maximized || state == WindowState.Maximized)
            MaximizeChanged?.Invoke(hWnd);
    }

    /// <summary>Stamp <paramref name="hWnd"/> with a fresh foreground counter. No-op if untracked.</summary>
    public void BringToForeground(IntPtr hWnd)
    {
        if (!_windows.TryGetValue(hWnd, out var r)) return;
        r.ZOrder = ++_foregroundCounter;
        _windows[hWnd] = r;
        FrontChanged?.Invoke(hWnd);
    }

}
