using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Pure world-to-map-pixel projection shared by the minimap renderer
/// (drawing) and the interactive overlay (hit-testing, drag deltas), so both
/// sides always agree on the same mapping. Frame = world extents U viewport
/// U optional content rects (monitors, ghosts), padded, uniformly scaled to
/// fit and centered inside the map area.
/// </summary>
internal readonly struct MinimapMapTransform
{
    /// <summary>Padded frame origin in world space.</summary>
    public double MinX { get; }

    /// <summary>Padded frame origin in world space (Y axis).</summary>
    public double MinY { get; }

    /// <summary>Map pixels per world unit; identical on both axes.</summary>
    public double Scale { get; }

    /// <summary>Map-pixel offset that centers the uniformly scaled frame.</summary>
    public double OffX { get; }

    /// <summary>Map-pixel offset that centers the uniformly scaled frame (Y axis).</summary>
    public double OffY { get; }

    private MinimapMapTransform(double minX, double minY, double scale, double offX, double offY)
    {
        MinX = minX;
        MinY = minY;
        Scale = scale;
        OffX = offX;
        OffY = offY;
    }

    /// <summary>
    /// Computes the transform. Returns false (and a zeroed transform) when the
    /// padded frame degenerates below 1 world unit on either axis — the
    /// renderer's "draw nothing" guard.
    /// </summary>
    public static bool TryCreate(
        (double x, double y, double w, double h) viewport,
        (double minX, double minY, double maxX, double maxY)? extents,
        IReadOnlyList<(double x, double y, double w, double h)>? extraRects,
        int mapW, int mapH,
        out MinimapMapTransform transform,
        double padding = 0.10)
    {
        transform = default;

        double minX = viewport.x;
        double minY = viewport.y;
        double maxX = viewport.x + viewport.w;
        double maxY = viewport.y + viewport.h;
        if (extents is var (eMinX, eMinY, eMaxX, eMaxY))
        {
            minX = Math.Min(minX, eMinX);
            minY = Math.Min(minY, eMinY);
            maxX = Math.Max(maxX, eMaxX);
            maxY = Math.Max(maxY, eMaxY);
        }
        if (extraRects != null)
        {
            foreach (var (x, y, w, h) in extraRects)
            {
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x + w);
                maxY = Math.Max(maxY, y + h);
            }
        }

        double worldW = maxX - minX;
        double worldH = maxY - minY;
        minX -= worldW * padding; maxX += worldW * padding;
        minY -= worldH * padding; maxY += worldH * padding;
        worldW = maxX - minX;
        worldH = maxY - minY;

        if (worldW < 1 || worldH < 1) return false;

        double scale = Math.Min((mapW - 2) / worldW, (mapH - 2) / worldH);
        double offX = (mapW - worldW * scale) / 2;
        double offY = (mapH - worldH * scale) / 2;

        transform = new MinimapMapTransform(minX, minY, scale, offX, offY);
        return true;
    }

    public (double mapX, double mapY) ToMap(double worldX, double worldY)
        => (OffX + (worldX - MinX) * Scale, OffY + (worldY - MinY) * Scale);

    public (double worldX, double worldY) ToWorld(double mapX, double mapY)
        => (MinX + (mapX - OffX) / Scale, MinY + (mapY - OffY) / Scale);

    /// <summary>Projects a world rect into its map-pixel min/max corners.</summary>
    public (double mnX, double mnY, double mxX, double mxY) ToMapRect(
        double x, double y, double w, double h)
        => (OffX + (x - MinX) * Scale, OffY + (y - MinY) * Scale,
            OffX + (x + w - MinX) * Scale, OffY + (y + h - MinY) * Scale);

    /// <summary>
    /// True when the world rect is an exact member of the active drag cluster.
    /// Cluster rects are pushed straight from <see cref="Canvas.Windows"/>
    /// values, so field equality is the reliable join key.
    /// </summary>
    public static bool IsInCluster(WorldRect window, IReadOnlyList<WorldRect>? clusterRects)
    {
        if (clusterRects is null) return false;
        foreach (WorldRect rect in clusterRects)
            if (rect.X == window.X && rect.Y == window.Y &&
                rect.W == window.W && rect.H == window.H)
                return true;
        return false;
    }
}