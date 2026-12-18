using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Toggle-style layout actions: FitWindow (Alt+M) snaps a window to the
/// working area of its monitor; StretchOrTeleport (Shift+Alt+middle click)
/// grows a window into the largest free rectangle or teleports it beside a
/// neighbour, restoring its original rect on the next press;
/// PseudoFullscreen (Ctrl+Alt+F) covers the monitor's full bounds and
/// auto-exits on the next camera change. NudgeWindow shifts a window by a
/// fixed screen-space step. Each toggle remembers the WorldRect a window
/// had before its first toggle, so toggling again restores it. Pure model
/// code — the consumer (<see cref="CanvasNavigator"/>) pushes the result to
/// real windows.
/// </summary>
internal sealed class WindowLayoutActions : IDisposable
{
    /// <summary>
    /// Default clearance kept between a filled window and its neighbours.
    /// </summary>
    public const double DefaultGapPx = 5.0;

    /// <summary>
    /// Default screen-space step of <see cref="NudgeWindow"/>.
    /// </summary>
    public const double DefaultNudgeStepPx = 40.0;

    private readonly Canvas _canvas;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly Dictionary<IntPtr, WorldRect> _savedFit = new();
    private readonly Dictionary<IntPtr, WorldRect> _savedFill = new();
    private readonly Dictionary<IntPtr, WorldRect> _savedStretchOrTeleport = new();
    private readonly Dictionary<IntPtr, WorldRect> _savedPfs = new();
    private IntPtr _pseudoFullscreenHwnd;

    public WindowLayoutActions(Canvas canvas, TrackedWindowMetadata? metadata = null)
    {
        _canvas = canvas;
        _metadata = metadata;
        canvas.WindowRemoved += OnWindowRemoved;
        canvas.CameraChanged += OnCameraChanged;
    }

    private void OnWindowRemoved(IntPtr hWnd)
    {
        _savedFit.Remove(hWnd);
        _savedFill.Remove(hWnd);
        _savedStretchOrTeleport.Remove(hWnd);
        _savedPfs.Remove(hWnd);
        if (_pseudoFullscreenHwnd == hWnd) _pseudoFullscreenHwnd = IntPtr.Zero;
    }

    /// <summary>
    /// The tracked window with the highest ZOrder stamp — the best available
    /// "front-most" signal for the Alt+M target. Zero when nothing is tracked.
    /// </summary>
    public static IntPtr FrontMostTracked(Canvas canvas)
    {
        IntPtr best = IntPtr.Zero;
        long bestZ = long.MinValue;
        foreach (var (hWnd, r) in canvas.Windows)
        {
            if (r.ZOrder > bestZ)
            {
                bestZ = r.ZOrder;
                best = hWnd;
            }
        }
        return best;
    }

    /// <summary>
    /// Fit toggle: the first press saves the window's WorldRect and snaps it
    /// to the working area of the monitor it is on; the second press restores
    /// the saved rect. The camera and zoom are never touched — the world rect
    /// is the camera-inverse projection of the working area, so the window's
    /// screen projection lands on that monitor at whatever zoom is current.
    /// </summary>
    public void ToggleFit(IScreens screens, IntPtr hWnd)
    {
        if (!IsEligibleTarget(hWnd)) return;

        if (_savedFit.TryGetValue(hWnd, out var original))
        {
            _savedFit.Remove(hWnd);
            _canvas.SetWindow(hWnd, original.X, original.Y, original.W, original.H);
            return;
        }

        var current = _canvas.Windows[hWnd];
        _savedFit[hWnd] = current;

        var (sx, sy) = _canvas.WorldToScreen(current.X, current.Y);
        var monitor = WorkingAreaFor(screens, sx, sy);

        var (wx, wy) = _canvas.ScreenToWorld(monitor.X, monitor.Y);
        var (ww, wh) = _canvas.ScreenToWorldSize(monitor.Width, monitor.Height);
        _canvas.SetWindow(hWnd, wx, wy, ww, wh);
    }

    /// <summary>
    /// Fill toggle: the first press saves the window's WorldRect and grows it
    /// into the largest free rectangle on its monitor — bounded by the working
    /// area and by neighbour windows (ordinary, non-pinned, non-widget-fixed),
    /// each kept <paramref name="gap"/> pixels away. The second press restores
    /// the saved rect.
    /// </summary>
    public void ToggleFillFreeSpace(IScreens screens, IntPtr hWnd, double gap = DefaultGapPx)
    {
        if (!IsEligibleTarget(hWnd)) return;

        if (_savedFill.TryGetValue(hWnd, out var original))
        {
            _savedFill.Remove(hWnd);
            _canvas.SetWindow(hWnd, original.X, original.Y, original.W, original.H);
            return;
        }

        var current = _canvas.Windows[hWnd];
        _savedFill[hWnd] = current;

        var (sx, sy) = _canvas.WorldToScreen(current.X, current.Y);
        var monitor = WorkingAreaFor(screens, sx, sy);

        var (fx, fy, fw, fh) = ComputeFreeRect(hWnd, monitor, gap);

        // The free rect is in screen space; the world rect is the camera-
        // inverse projection of it, so the window lands on the free rect
        // whatever the current zoom is.
        double zoom = _canvas.Zoom;
        _canvas.SetWindow(hWnd,
            _canvas.CamX + fx / zoom,
            _canvas.CamY + fy / zoom,
            fw / zoom,
            fh / zoom);
    }

    /// <summary>
    /// Minimum free-rect size that makes Shift+Alt+middle-click stretch the
    /// window into the free space instead of teleporting it elsewhere.
    /// </summary>
    public const int MinimumFreeSpaceWidthPx = 400;
    public const int MinimumFreeSpaceHeightPx = 300;

    /// <summary>
    /// Shift+Alt+middle-click: stretch the window into the largest free rect
    /// on its monitor (working area minus neighbours, each kept
    /// <see cref="WindowSnap.GapPx"/> away) when that rect is at least
    /// MinimumFreeSpaceWidthPx×MinimumFreeSpaceHeightPx; otherwise teleport it
    /// to the nearest neighbour-adjacent spot in space (GapPx away, possibly
    /// off-screen) and take that neighbour's size. Repeating the action restores
    /// the original rectangle.
    /// </summary>
    public void StretchOrTeleport(IScreens screens, IntPtr hWnd)
    {
        if (!IsEligibleTarget(hWnd)) return;

        if (_savedStretchOrTeleport.TryGetValue(hWnd, out var original))
        {
            _savedStretchOrTeleport.Remove(hWnd);
            _canvas.SetWindow(hWnd, original.X, original.Y, original.W, original.H);
            return;
        }

        var screen = _canvas.WorldToScreen(_canvas.Windows[hWnd]);
        var neighbours = EligibleNeighbourRects(hWnd);

        var monitor = WorkingAreaFor(screens, screen.X + screen.W / 2, screen.Y + screen.H / 2);
        var (fx, fy, fw, fh) = ComputeFreeRect(hWnd, monitor, WindowSnap.GapPx);

        WindowRect target;
        if (fw >= MinimumFreeSpaceWidthPx && fh >= MinimumFreeSpaceHeightPx)
            target = new WindowRect((int)fx, (int)fy, (int)fw, (int)fh);
        else
            target = NearestNeighbourPlacement(screen, neighbours, WindowSnap.GapPx);

        var (wx, wy) = _canvas.ScreenToWorld(target.X, target.Y);
        var (ww, wh) = _canvas.ScreenToWorldSize(target.W, target.H);
        _savedStretchOrTeleport[hWnd] = _canvas.Windows[hWnd];
        _canvas.SetWindow(hWnd, wx, wy, ww, wh);
    }

    /// <summary>
    /// Screen-space rects of the other windows that count as layout obstacles:
    /// ordinary (not minimized), not pinned, not fixed widgets.
    /// </summary>
    private List<WindowRect> EligibleNeighbourRects(IntPtr target)
    {
        var list = new List<WindowRect>();
        foreach (var (hWnd, world) in _canvas.Windows)
        {
            if (hWnd == target) continue;
            if (world.State != WindowState.Normal) continue;
            if (world.PinnedToScreen) continue;
            if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) continue;
            list.Add(_canvas.WorldToScreen(world));
        }
        return list;
    }

    /// <summary>
    /// The neighbour-adjacent placement (right, left, below, above each
    /// neighbour, gap away) whose centre is nearest the target's centre. Its
    /// size is the neighbour's size — that is what "resize like the window it
    /// was snapped to" means here.
    /// </summary>
    private static WindowRect NearestNeighbourPlacement(WindowRect target, IReadOnlyList<WindowRect> neighbours, int gap)
    {
        WindowRect best = default;
        double bestDist = double.MaxValue;
        foreach (var n in neighbours)
        {
            foreach (var candidate in new[]
            {
                new WindowRect(n.X + n.W + gap, n.Y, n.W, n.H),
                new WindowRect(n.X - gap - n.W, n.Y, n.W, n.H),
                new WindowRect(n.X, n.Y + n.H + gap, n.W, n.H),
                new WindowRect(n.X, n.Y - gap - n.H, n.W, n.H),
            })
            {
                double cx = candidate.X + candidate.W / 2.0 - (target.X + target.W / 2.0);
                double cy = candidate.Y + candidate.H / 2.0 - (target.Y + target.H / 2.0);
                double dist = cx * cx + cy * cy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = candidate;
                }
            }
        }
        return best;
    }

    /// <summary>
    /// Pseudo-fullscreen toggle: the first press saves the window's WorldRect
    /// and expands it over the FULL bounds of the monitor it is on — not just
    /// the working area, so the taskbar strip is covered too. The world rect is
    /// the camera-inverse projection of the monitor bounds, so the window's
    /// screen projection lands on that monitor at any zoom; the camera itself
    /// does not move. Any later camera change (pan, zoom, jump) shifts the
    /// projection off the monitor, so <see cref="OnCameraChanged"/> auto-exits
    /// pseudo-fullscreen and restores the saved rect. The second press restores
    /// it immediately. Only one window is pseudo-fullscreen at a time.
    /// </summary>
    public void TogglePseudoFullscreen(IScreens screens, IntPtr hWnd)
    {
        if (!IsEligibleTarget(hWnd)) return;
        if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) return;

        if (_pseudoFullscreenHwnd == hWnd)
        {
            RestorePseudoFullscreen();
            return;
        }

        // Single-window invariant: leaving the previous one expanded would
        // strand it over a monitor with no way back except a camera change.
        if (_pseudoFullscreenHwnd != IntPtr.Zero)
            RestorePseudoFullscreen();

        var current = _canvas.Windows[hWnd];
        _savedPfs[hWnd] = current;
        _pseudoFullscreenHwnd = hWnd;

        var (sx, sy) = _canvas.WorldToScreen(current.X, current.Y);
        var bounds = BoundsFor(screens, sx, sy);

        // World rect = inverse projection of the monitor bounds at the current
        // camera/zoom, so the window projects onto the full monitor.
        var (wx, wy) = _canvas.ScreenToWorld(bounds.X, bounds.Y);
        var (ww, wh) = _canvas.ScreenToWorldSize(bounds.Width, bounds.Height);
        _canvas.SetWindow(hWnd, wx, wy, ww, wh);
    }

    /// <summary>
    /// Shift a tracked window by <paramref name="stepPx"/> screen pixels —
    /// stepPx / zoom in world units — in <paramref name="direction"/>. No-op
    /// for untracked windows.
    /// </summary>
    public static void NudgeWindow(Canvas canvas, IntPtr hWnd, NavDirection direction, double stepPx = DefaultNudgeStepPx)
    {
        if (!canvas.HasWindow(hWnd)) return;

        double step = stepPx / canvas.Zoom;
        var r = canvas.Windows[hWnd];
        switch (direction)
        {
            case NavDirection.Left:  r.X -= step; break;
            case NavDirection.Right: r.X += step; break;
            case NavDirection.Up:    r.Y -= step; break;
            case NavDirection.Down:  r.Y += step; break;
        }
        canvas.SetWindow(hWnd, r.X, r.Y, r.W, r.H);
    }

    /// <summary>
    /// Auto-exit: any camera change moves the pseudo-fullscreen window's
    /// projection off the monitor, so restore the saved rect and commit it to
    /// the real windows. Toggle itself never changes the camera, so it cannot
    /// trigger this — the "not by Toggle itself" exclusion is structural.
    /// </summary>
    private void OnCameraChanged()
    {
        if (_pseudoFullscreenHwnd == IntPtr.Zero) return;
        RestorePseudoFullscreen();
        _canvas.Commit();
    }

    private void RestorePseudoFullscreen()
    {
        if (_pseudoFullscreenHwnd == IntPtr.Zero) return;
        if (_savedPfs.TryGetValue(_pseudoFullscreenHwnd, out var original))
            _canvas.SetWindow(_pseudoFullscreenHwnd, original.X, original.Y, original.W, original.H);
        _savedPfs.Remove(_pseudoFullscreenHwnd);
        _pseudoFullscreenHwnd = IntPtr.Zero;
    }

    /// <summary>
    /// A window the layout actions may act on: tracked, ordinary (not
    /// minimized), and not pinned. Pinned windows deliberately do not move
    /// with the camera, so fitting one would desync the model from the screen.
    /// </summary>
    private bool IsEligibleTarget(IntPtr hWnd)
    {
        if (!_canvas.HasWindow(hWnd)) return false;
        var r = _canvas.Windows[hWnd];
        return r.State == WindowState.Normal && !r.PinnedToScreen;
    }

    /// <summary>
    /// The working area of the monitor containing the screen point, or the
    /// one whose centre is nearest when the point is outside every monitor.
    /// </summary>
    private static ScreenRect WorkingAreaFor(IScreens screens, int screenX, int screenY)
        => ContainingOrNearest(screens.AllWorkingAreas, screenX, screenY);

    /// <summary>
    /// The full bounds of the monitor containing the screen point, or the
    /// one whose centre is nearest when the point is outside every monitor.
    /// </summary>
    private static ScreenRect BoundsFor(IScreens screens, int screenX, int screenY)
        => ContainingOrNearest(screens.AllBounds, screenX, screenY);

    private static ScreenRect ContainingOrNearest(IReadOnlyList<ScreenRect> monitors, int screenX, int screenY)
    {
        foreach (var m in monitors)
        {
            if (screenX >= m.X && screenX < m.Right &&
                screenY >= m.Y && screenY < m.Bottom)
                return m;
        }

        ScreenRect best = default;
        double bestDist = double.MaxValue;
        foreach (var m in monitors)
        {
            double cx = m.X + m.Width / 2.0 - screenX;
            double cy = m.Y + m.Height / 2.0 - screenY;
            double dist = cx * cx + cy * cy;
            if (dist < bestDist)
            {
                bestDist = dist;
                best = m;
            }
        }
        return best;
    }

    /// <summary>
    /// The largest free rectangle inside <paramref name="monitor"/>'s working
    /// area, in screen space, grown away from every neighbour window.
    ///
    /// Each neighbour that overlaps the running free rect pushes exactly one
    /// of its edges inward (the edge on the neighbour's side of the rect's
    /// centre), so edges only ever move inward and no neighbour ends up
    /// overlapping the result. A neighbour whose centre coincides with the
    /// rect's centre on both axes pushes the top edge down — degenerate, but
    /// deterministic. The result is then floored at the canvas minimum size;
    /// when neighbours leave less room than that, the floor wins and may
    /// overlap them — there is no free rectangle to honour.
    /// </summary>
    private (double x, double y, double w, double h) ComputeFreeRect(
        IntPtr target, ScreenRect monitor, double gap)
    {
        double fx = monitor.X, fy = monitor.Y;
        double fw = monitor.Width, fh = monitor.Height;

        foreach (var obs in EligibleNeighbourRects(target))
        {
            double ex0 = obs.X - gap, ey0 = obs.Y - gap;
            double ex1 = obs.X + obs.W + gap, ey1 = obs.Y + obs.H + gap;

            if (ex1 <= fx || ex0 >= fx + fw || ey1 <= fy || ey0 >= fy + fh)
                continue;

            double ocx = (ex0 + ex1) / 2, ocy = (ey0 + ey1) / 2;
            double fcx = fx + fw / 2, fcy = fy + fh / 2;

            // The neighbour pushes the edge on the axis where its centre sits
            // farther from the free rect's centre — the side it clearly is on.
            // A push moves one edge inward and holds the opposite edge, so the
            // free rect only ever shrinks and every neighbour stays excluded.
            // Ties go to the vertical axis, deterministically.
            double dx = Math.Abs(ocx - fcx);
            double dy = Math.Abs(ocy - fcy);

            if (dy >= dx)
            {
                if (ocy < fcy) { double top = fy; fy = Math.Max(top, ey1); fh = (top + fh) - fy; }
                else            { fh = Math.Min(fh, ey0 - fy); }
            }
            else
            {
                if (ocx < fcx) { double left = fx; fx = Math.Max(left, ex1); fw = (left + fw) - fx; }
                else            { fw = Math.Min(fw, ex0 - fx); }
            }
        }

        if (fw < Canvas.MinWindowWidth) fw = Canvas.MinWindowWidth;
        if (fh < Canvas.MinWindowHeight) fh = Canvas.MinWindowHeight;
        return (fx, fy, fw, fh);
    }

    public void Dispose()
    {
        _canvas.WindowRemoved -= OnWindowRemoved;
        _canvas.CameraChanged -= OnCameraChanged;
        _savedFit.Clear();
        _savedFill.Clear();
        _savedStretchOrTeleport.Clear();
        _savedPfs.Clear();
        _pseudoFullscreenHwnd = IntPtr.Zero;
    }
}