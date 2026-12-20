using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Pure frame rules for the minimap (user spec 2026-12-20): the map shows
/// the viewport's NEIGHBORHOOD instead of fitting every window. A window
/// parked far away — a shade-parked window sits 100k world px below the
/// working area — used to blow the fit up until the whole map was a
/// postage stamp. Windows farther than <see cref="NearMarginWorldPx"/> from
/// the (margin-grown) viewport are left out of the frame; they still draw
/// (clipped by the map edge) and still hit-test if the map covers them.
///
/// Adaptive widening: while a space switch is fresh (
/// <see cref="ZoneSwitchHoldMs"/>) the caller unions every workspace zone
/// into the frame (<see cref="WithZones"/>), so a jump reads on the map —
/// departure and arrival together — before the frame collapses back to the
/// neighborhood.
/// </summary>
internal static class MinimapFramePolicy
{
    /// <summary>World px beyond the viewport that still count as nearby.</summary>
    public const double NearMarginWorldPx = 5000;

    /// <summary>How long a space switch keeps the frame widened, in ms.</summary>
    public const int ZoneSwitchHoldMs = 4000;

    /// <summary>
    /// Frame extents as (minX, minY, maxX, maxY) — the shape
    /// <see cref="MinimapMapTransform.TryCreate"/> consumes. The viewport
    /// plus every window rect intersecting the viewport grown by
    /// <paramref name="margin"/>; never null (the viewport alone is the
    /// frame when nothing is near).
    /// </summary>
    public static (double minX, double minY, double maxX, double maxY) NearExtents(
        (double x, double y, double w, double h) viewport,
        IReadOnlyList<(double x, double y, double w, double h)> windowRects,
        double margin)
    {
        double minX = viewport.x, minY = viewport.y;
        double maxX = viewport.x + viewport.w, maxY = viewport.y + viewport.h;
        double grownX0 = viewport.x - margin, grownY0 = viewport.y - margin;
        double grownX1 = viewport.x + viewport.w + margin, grownY1 = viewport.y + viewport.h + margin;

        foreach (var (x, y, w, h) in windowRects)
        {
            if (x + w < grownX0 || x > grownX1 || y + h < grownY0 || y > grownY1) continue;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x + w > maxX) maxX = x + w;
            if (y + h > maxY) maxY = y + h;
        }
        return (minX, minY, maxX, maxY);
    }

    /// <summary>Unions zone rects into the extents (space-switch widening).</summary>
    public static (double minX, double minY, double maxX, double maxY) WithZones(
        (double minX, double minY, double maxX, double maxY) extents,
        IReadOnlyList<(double x, double y, double w, double h)> zones)
    {
        double minX = extents.minX, minY = extents.minY;
        double maxX = extents.maxX, maxY = extents.maxY;
        foreach (var (x, y, w, h) in zones)
        {
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x + w > maxX) maxX = x + w;
            if (y + h > maxY) maxY = y + h;
        }
        return (minX, minY, maxX, maxY);
    }
}