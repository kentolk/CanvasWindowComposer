using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Toggle-style layout actions: FitWindow (Alt+M) snaps a window to the
/// working area of the monitor it is on; FillFreeSpace (Shift+Alt+middle
/// click) grows it into the largest free rectangle on that monitor. Each
/// action remembers the WorldRect a window had before its first toggle, so
/// toggling again restores it. Pure model code — the consumer
/// (<see cref="CanvasNavigator"/>) pushes the result to real windows.
/// </summary>
internal sealed class WindowLayoutActions : IDisposable
{
    /// <summary>
    /// Default clearance kept between a filled window and its neighbours.
    /// </summary>
    public const double DefaultGapPx = 12.0;

    private readonly Canvas _canvas;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly Dictionary<IntPtr, WorldRect> _savedFit = new();
    private readonly Dictionary<IntPtr, WorldRect> _savedFill = new();

    public WindowLayoutActions(Canvas canvas, TrackedWindowMetadata? metadata = null)
    {
        _canvas = canvas;
        _metadata = metadata;
        canvas.WindowRemoved += OnWindowRemoved;
    }

    private void OnWindowRemoved(IntPtr hWnd)
    {
        _savedFit.Remove(hWnd);
        _savedFill.Remove(hWnd);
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
    /// Fit toggle: the first press saves the window's WorldRect, resets zoom
    /// to 1:1, centres the camera on the working area of the monitor the
    /// window is on, and snaps the window to that working area. The second
    /// press restores the saved rect. The camera move is what focuses the
    /// view; the window's world rect is offset by the camera so its screen
    /// projection lands on the working area of whichever monitor that is.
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

        var view = screens.PrimaryWorkingArea;
        double camX = monitor.X + monitor.Width / 2.0 - view.Width / 2.0;
        double camY = monitor.Y + monitor.Height / 2.0 - view.Height / 2.0;
        _canvas.SetView(camX, camY, 1.0);
        _canvas.SetWindow(hWnd, camX + monitor.X, camY + monitor.Y, monitor.Width, monitor.Height);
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
    {
        var areas = screens.AllWorkingAreas;
        foreach (var wa in areas)
        {
            if (screenX >= wa.X && screenX < wa.Right &&
                screenY >= wa.Y && screenY < wa.Bottom)
                return wa;
        }

        ScreenRect best = default;
        double bestDist = double.MaxValue;
        foreach (var wa in areas)
        {
            double cx = wa.X + wa.Width / 2.0 - screenX;
            double cy = wa.Y + wa.Height / 2.0 - screenY;
            double dist = cx * cx + cy * cy;
            if (dist < bestDist)
            {
                bestDist = dist;
                best = wa;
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

        foreach (var (hWnd, world) in _canvas.Windows)
        {
            if (hWnd == target) continue;
            if (world.State != WindowState.Normal) continue;
            if (world.PinnedToScreen) continue;
            if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) continue;

            var obs = _canvas.WorldToScreen(world);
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
        _savedFit.Clear();
        _savedFill.Clear();
    }
}