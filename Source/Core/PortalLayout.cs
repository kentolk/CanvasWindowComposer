using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// One live PiP portal (step 18): the source window it mirrors, where the
/// borderless overlay form sits on screen, an optional crop of the source,
/// and the presentation flags. Placement is screen coordinates.
/// </summary>
internal sealed record PortalSpec
{
    public required IntPtr HWnd { get; init; }
    public required ScreenRect Placement { get; init; }

    /// <summary>Optional crop in SOURCE-WINDOW screen coordinates (null = mirror everything).</summary>
    public ScreenRect? Crop { get; init; }

    /// <summary>Overlay form opacity, clamped to [0.1, 1.0] by the consumer.</summary>
    public double Opacity { get; init; } = 0.9;

    /// <summary>True flips WS_EX_TRANSPARENT so clicks reach the windows underneath.</summary>
    public bool ClickThrough { get; init; }
}

/// <summary>
/// Pure geometry for the DWM live portals (step 18): aspect-fit sizing, the
/// default bottom-right placement, 5px monitor-corner snapping and dead-HWND
/// pruning. No Win32, no UI — the overlay form and the manager only consume
/// these results.
/// </summary>
internal static class PortalLayout
{
    public const int GapPx = 5;
    public const int MaxPortalWidth = 320;
    public const int MaxPortalHeight = 180;
    public const int MinPortalWidth = 160;
    public const int MinPortalHeight = 90;
    public const double DefaultOpacity = 0.9;
    public const double MinOpacity = 0.1;
    public const double MaxOpacity = 1.0;

    /// <summary>
    /// Largest box with the source's aspect ratio that fits inside
    /// (maxW, maxH), then clamped up to the minimum portal size. Degenerate
    /// source dimensions (zero/negative) fall back to a 1:1 aspect.
    /// </summary>
    public static (int Width, int Height) FitAspect(int sourceWidth, int sourceHeight, int maxW, int maxH)
    {
        double aspect = sourceWidth > 0 && sourceHeight > 0
            ? sourceWidth / (double)sourceHeight
            : 1.0;

        int w = maxW;
        int h = (int)Math.Round(w / aspect);
        if (h > maxH)
        {
            h = maxH;
            w = (int)Math.Round(h * aspect);
        }

        return (Math.Max(MinPortalWidth, w), Math.Max(MinPortalHeight, h));
    }

    /// <summary>
    /// Where a fresh portal lands: bottom-right corner of the primary working
    /// area minus the 5px gap, aspect-fit to the source. When the working area
    /// is smaller than the portal, the origin clamps so the portal still fits
    /// inside it.
    /// </summary>
    public static ScreenRect DefaultPlacement(ScreenRect sourceBounds, IScreens screens)
    {
        ArgumentNullException.ThrowIfNull(screens);

        var area = screens.PrimaryWorkingArea;
        var (w, h) = FitAspect(sourceBounds.Width, sourceBounds.Height, MaxPortalWidth, MaxPortalHeight);

        int x = area.Right - GapPx - w;
        int y = area.Bottom - GapPx - h;
        x = Math.Max(area.X, Math.Min(x, area.Right - w));
        y = Math.Max(area.Y, Math.Min(y, area.Bottom - h));

        return new ScreenRect(x, y, w, h);
    }

    /// <summary>
    /// Corner snap: when the moved rect's corner is within <paramref name="gap"/>
    /// of a monitor corner on BOTH axes, align it flush with that corner and
    /// keep its size. Works with negative monitor coordinates (multi-monitor
    /// layouts left/above the primary). Returns the input rect unchanged when
    /// no corner is close enough.
    /// </summary>
    public static ScreenRect SnapToCorner(ScreenRect moved, ScreenRect monitor, int gap = GapPx)
    {
        static bool Near(int a, int b, int g) => Math.Abs(a - b) <= g;

        if (Near(moved.X, monitor.X, gap) && Near(moved.Y, monitor.Y, gap))
            return new ScreenRect(monitor.X, monitor.Y, moved.Width, moved.Height);
        if (Near(moved.Right, monitor.Right, gap) && Near(moved.Y, monitor.Y, gap))
            return new ScreenRect(monitor.Right - moved.Width, monitor.Y, moved.Width, moved.Height);
        if (Near(moved.X, monitor.X, gap) && Near(moved.Bottom, monitor.Bottom, gap))
            return new ScreenRect(monitor.X, monitor.Bottom - moved.Height, moved.Width, moved.Height);
        if (Near(moved.Right, monitor.Right, gap) && Near(moved.Bottom, monitor.Bottom, gap))
            return new ScreenRect(monitor.Right - moved.Width, monitor.Bottom - moved.Height, moved.Width, moved.Height);

        return moved;
    }

    /// <summary>
    /// Converts a crop given in screen coordinates to the source-window
    /// coordinate space DWM's rcSource expects (the desktop-thumbnail pattern:
    /// screen minus the source window's origin). Null crop stays null.
    /// </summary>
    public static ScreenRect? ToSourceCrop(ScreenRect? crop, ScreenRect sourceBounds)
    {
        if (crop is not ScreenRect c) return null;
        return new ScreenRect(c.X - sourceBounds.X, c.Y - sourceBounds.Y, c.Width, c.Height);
    }

    /// <summary>Portal sources that are no longer alive (destroyed windows).</summary>
    public static List<IntPtr> FindDead(IEnumerable<IntPtr> portals, IEnumerable<IntPtr> alive)
    {
        ArgumentNullException.ThrowIfNull(portals);
        ArgumentNullException.ThrowIfNull(alive);

        var aliveSet = alive as HashSet<IntPtr> ?? new HashSet<IntPtr>(alive);
        return portals.Where(p => !aliveSet.Contains(p)).Distinct().ToList();
    }

    public static double ClampOpacity(double opacity) =>
        Math.Clamp(opacity, MinOpacity, MaxOpacity);
}