using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Pure snap geometry for the Alt+LMB drag gesture: the dragged rect's edges
/// click to neighbouring windows with a fixed gap, flush to the screen edges,
/// and a poke against a monitor's top edge maximizes it to that monitor's
/// working area. No Win32/WinForms — the caller supplies screen-space rects.
/// </summary>
internal static class WindowSnap
{
    /// <summary>Clearance left between the dragged window and a neighbour it snaps to.</summary>
    public const int GapPx = 5;

    /// <summary>How close an edge must be (screen px) for the snap to fire.</summary>
    public const int ThresholdPx = 20;

    public static WindowRect SnapDragged(
        WindowRect dragged,
        IReadOnlyList<WindowRect> neighbours,
        IScreens screens,
        int gapPx = GapPx,
        int thresholdPx = ThresholdPx)
    {
        var r = dragged;
        SnapToNeighbours(ref r, neighbours, gapPx, thresholdPx);
        SnapToScreenEdges(ref r, screens, thresholdPx);
        return r;
    }

    /// <summary>
    /// Per axis, the dragged edge clicks to the nearest neighbour edge that is
    /// within <paramref name="thresholdPx"/>, leaving <paramref name="gapPx"/>
    /// between the two rects. Both axes snap independently.
    /// </summary>
    private static void SnapToNeighbours(ref WindowRect r, IReadOnlyList<WindowRect> neighbours, int gap, int threshold)
    {
        double rightEdge = double.NaN, leftEdge = double.NaN, bottomEdge = double.NaN, topEdge = double.NaN;
        double bestRight = double.MaxValue, bestLeft = double.MaxValue, bestBottom = double.MaxValue, bestTop = double.MaxValue;

        foreach (var n in neighbours)
        {
            // Dragged left of the neighbour: its right edge vs the neighbour's left edge.
            double d = Math.Abs((r.X + r.W) - n.X);
            if (d <= threshold && d < bestRight) { bestRight = d; rightEdge = n.X - gap; }

            // Dragged right of the neighbour: its left edge vs the neighbour's right edge.
            d = Math.Abs(r.X - (n.X + n.W));
            if (d <= threshold && d < bestLeft) { bestLeft = d; leftEdge = n.X + n.W + gap; }

            // Dragged above the neighbour: its bottom edge vs the neighbour's top edge.
            d = Math.Abs((r.Y + r.H) - n.Y);
            if (d <= threshold && d < bestBottom) { bestBottom = d; bottomEdge = n.Y - gap; }

            // Dragged below the neighbour: its top edge vs the neighbour's bottom edge.
            d = Math.Abs(r.Y - (n.Y + n.H));
            if (d <= threshold && d < bestTop) { bestTop = d; topEdge = n.Y + n.H + gap; }
        }

        // The whole rect shifts so the triggered edge lands on its target —
        // a drag keeps the window's size, it never resizes mid-drag.
        if (!double.IsNaN(rightEdge)) r = new WindowRect((int)rightEdge - r.W, r.Y, r.W, r.H);
        if (!double.IsNaN(leftEdge)) r = new WindowRect((int)leftEdge, r.Y, r.W, r.H);
        if (!double.IsNaN(bottomEdge)) r = new WindowRect(r.X, (int)bottomEdge - r.H, r.W, r.H);
        if (!double.IsNaN(topEdge)) r = new WindowRect(r.X, (int)topEdge, r.W, r.H);
    }

    /// <summary>
    /// Flush snap to the screen edges of the monitor holding the dragged
    /// rect's centre; a poke against its top edge maximizes to that monitor's
    /// working area instead of flushing.
    /// </summary>
    private static void SnapToScreenEdges(ref WindowRect r, IScreens screens, int threshold)
    {
        var bounds = screens.AllBounds;
        var areas = screens.AllWorkingAreas;

        int index = -1;
        int cx = r.X + r.W / 2, cy = r.Y + r.H / 2;
        for (int i = 0; i < bounds.Count; i++)
        {
            if (cx >= bounds[i].X && cx < bounds[i].Right &&
                cy >= bounds[i].Y && cy < bounds[i].Bottom)
            {
                index = i;
                break;
            }
        }
        if (index < 0) return;

        var m = bounds[index];
        if (Math.Abs(r.Y - m.Y) <= threshold)
        {
            var wa = areas[index];
            r = new WindowRect(wa.X, wa.Y, wa.Width, wa.Height);
        }
        if (Math.Abs((r.Y + r.H) - m.Bottom) <= threshold)
            r = new WindowRect(r.X, r.Y, r.W, m.Bottom - r.Y);
        if (Math.Abs(r.X - m.X) <= threshold)
            r = new WindowRect(m.X, r.Y, r.W, r.H);
        if (Math.Abs((r.X + r.W) - m.Right) <= threshold)
            r = new WindowRect(r.X, r.Y, m.Right - r.X, r.H);
    }
}