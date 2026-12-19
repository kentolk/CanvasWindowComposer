using System;

namespace CanvasDesktop;

/// <summary>
/// World-space camera for the overview overlays. Pure math — owns position +
/// zoom, exposes pan / zoom-to-cursor / center / world-from-virtual operations.
/// Reads <see cref="IScreens.VirtualScreen"/> for the centering math.
/// </summary>
internal sealed class OverviewCamera
{
    public const double ZoomMin = 0.05;
    public const double ZoomMax = 1.0;
    // Multiplicative fraction of the current zoom one wheel notch changes.
    // Was 0.1: from ZoomMax a full zoom-out took ~28 notches, which read as
    // "spinning the wheel forever". At 0.25 it is ~11 notches.
    public const double ZoomStep = 0.25;
    public const double ZoomEpsilon = 0.0001;

    private readonly IScreens _screens;

    public double X { get; private set; }
    public double Y { get; private set; }
    public double Zoom { get; private set; } = 1.0;

    public OverviewCamera(IScreens screens)
    {
        _screens = screens;
    }

    public void SetTo(double x, double y, double zoom)
    {
        X = x;
        Y = y;
        Zoom = zoom;
    }

    /// <summary>Copy camera state from the main canvas.</summary>
    public void SyncFrom(Canvas canvas)
    {
        X = canvas.CamX;
        Y = canvas.CamY;
        Zoom = canvas.Zoom;
    }

    /// <summary>Pan in virtual-screen pixels; converted to world via current zoom.</summary>
    public void PanByVirtual(int virtualDx, int virtualDy)
    {
        X -= virtualDx / Zoom;
        Y -= virtualDy / Zoom;
    }

    /// <summary>
    /// Zoom by <paramref name="notches"/> (positive = in) keeping the world
    /// point under the cursor fixed. Returns true if zoom changed.
    /// </summary>
    public bool ZoomToCursor(int virtualX, int virtualY, double notches)
    {
        double newZoom = ZoomAfterNotches(notches);
        if (Math.Abs(newZoom - Zoom) < ZoomEpsilon) return false;

        var (wx, wy) = WorldFromVirtual(virtualX, virtualY);
        Zoom = newZoom;
        X = wx - virtualX / Zoom;
        Y = wy - virtualY / Zoom;
        return true;
    }

    /// <summary>
    /// The zoom a wheel delta would land on without moving the camera (step
    /// 8.3: shared by <see cref="ZoomToCursor"/> and the smooth zoom
    /// animation's target computation).
    /// </summary>
    public double ZoomAfterNotches(double notches) =>
        ZoomAfterNotchesFrom(Zoom, notches);

    /// <summary>
    /// Same computation from an explicit basis zoom. The wheel handler uses it
    /// to accumulate a burst of notches toward one target instead of restarting
    /// from whatever the running animation has reached so far.
    /// </summary>
    public static double ZoomAfterNotchesFrom(double zoom, double notches) =>
        Math.Clamp(zoom + notches * ZoomStep * zoom, ZoomMin, ZoomMax);

    /// <summary>Center on a world rect (does not change zoom).</summary>
    public void CenterOnWorld(double worldX, double worldY, double worldW, double worldH)
    {
        var pb = _screens.PrimaryBounds;
        X = worldX + worldW / 2 - pb.Width / (2 * Zoom);
        Y = worldY + worldH / 2 - pb.Height / (2 * Zoom);
    }

    /// <summary>World coordinates corresponding to a virtual-screen pixel.</summary>
    public (double x, double y) WorldFromVirtual(int virtualX, int virtualY)
    {
        return (virtualX / Zoom + X, virtualY / Zoom + Y);
    }

    /// <summary>
    /// Camera position for the main canvas on close. Uses primary monitor
    /// dimensions so the result is independent of how many monitors are attached.
    /// </summary>
    public (double x, double y) ViewportCamera
    {
        get
        {
            var pb = _screens.PrimaryBounds;
            double ox = pb.Width * (1.0 / Zoom - 1.0) / 2.0;
            double oy = pb.Height * (1.0 / Zoom - 1.0) / 2.0;
            return (X + ox, Y + oy);
        }
    }
}
