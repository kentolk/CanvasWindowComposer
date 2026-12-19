using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Pure snap geometry for the Alt+LMB drag and Alt+RMB resize gestures: the
/// dragged rect's edges click to neighbouring windows with a fixed gap, snap
/// to the screen edges with a top inset, and a mouse poke against a monitor's top edge
/// maximizes to that monitor's working area. No Win32/WinForms — the caller
/// supplies screen-space rects.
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
        int cursorX,
        int cursorY,
        int gapPx = GapPx,
        int thresholdPx = ThresholdPx)
    {
        var r = dragged;
        SnapToNeighbours(ref r, neighbours, gapPx, thresholdPx);
        SnapToScreenEdges(ref r, screens, gapPx, thresholdPx, cursorX, cursorY);
        return r;
    }

    /// <summary>
    /// AltSnap ResizeSnap, adapted: while an Alt+RMB resize drags one edge,
    /// that edge clicks to the facing neighbour edges (kept <paramref name="gapPx"/>
    /// away) and snap to the monitor edges (with the top inset). An edge only snaps while the
    /// dragged rect's perpendicular range overlaps the snap target's (within
    /// <paramref name="thresholdPx"/>), so edges do not grab across a gap.
    /// A Centre axis never snaps — AltSnap leaves centre resizes unsnapped.
    /// A Pinned axis (edge grab) never snaps either: that side does not move.
    /// </summary>
    public static WindowRect SnapResize(
        WindowRect resized,
        IReadOnlyList<WindowRect> neighbours,
        IScreens screens,
        ResizeAxis axisX,
        ResizeAxis axisY,
        int gapPx = GapPx,
        int thresholdPx = ThresholdPx)
    {
        var r = resized;
        if (axisX != ResizeAxis.Center && axisX != ResizeAxis.Pinned && r.W > Canvas.MinWindowWidth)
            SnapResizeX(ref r, neighbours, screens, axisX == ResizeAxis.Min, axisX == ResizeAxis.Max, gapPx, thresholdPx);
        if (axisY != ResizeAxis.Center && axisY != ResizeAxis.Pinned && r.H > Canvas.MinWindowHeight)
            SnapResizeY(ref r, neighbours, screens, axisY == ResizeAxis.Min, axisY == ResizeAxis.Max, gapPx, thresholdPx);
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
    /// When the cursor reaches a monitor's top edge, the window maximizes to
    /// that monitor's working area. Otherwise the dragged rect's edges snap to
    /// the monitor holding its centre, keeping the configured inset at the top.
    /// </summary>
    private static void SnapToScreenEdges(ref WindowRect r, IScreens screens, int gap, int threshold, int cursorX, int cursorY)
    {
        var bounds = screens.AllBounds;
        var areas = screens.AllWorkingAreas;

        for (int i = 0; i < bounds.Count; i++)
        {
            bool cursorAtTop = cursorX >= bounds[i].X && cursorX < bounds[i].Right &&
                cursorY >= bounds[i].Y && cursorY < bounds[i].Bottom &&
                Math.Abs(cursorY - bounds[i].Y) <= threshold;
            if (cursorAtTop)
            {
                r = new WindowRect(areas[i].X, areas[i].Y, areas[i].Width, areas[i].Height);
                return;
            }
        }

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
        if (Math.Abs((r.Y + r.H) - m.Bottom) <= threshold)
            r = new WindowRect(r.X, r.Y, r.W, m.Bottom - r.Y);
        if (Math.Abs(r.Y - m.Y) <= threshold)
            r = new WindowRect(r.X, m.Y + gap, r.W, r.H);
        if (Math.Abs(r.X - m.X) <= threshold)
            r = new WindowRect(m.X, r.Y, r.W, r.H);
        if (Math.Abs((r.X + r.W) - m.Right) <= threshold)
            r = new WindowRect(r.X, r.Y, m.Right - r.X, r.H);
    }

    /// <summary>Snap the moving X edge(s) of a resize to neighbour and monitor edges.</summary>
    private static void SnapResizeX(
        ref WindowRect r, IReadOnlyList<WindowRect> neighbours, IScreens screens,
        bool snapLeft, bool snapRight, int gap, int threshold)
    {
        if (snapLeft)
        {
            // The left edge clicks to neighbour right edges (gap away) and the
            // monitor's left edge (flush).
            double best = double.MaxValue, target = double.NaN;
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, n.Y, n.Y + n.H, threshold)) continue;
                double d = Math.Abs(r.X - (n.X + n.W + gap));
                if (d <= threshold && d < best) { best = d; target = n.X + n.W + gap; }
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, m.Y, m.Bottom, threshold)) continue;
                double d = Math.Abs(r.X - m.X);
                if (d <= threshold && d < best) { best = d; target = m.X; }
            }
            if (!double.IsNaN(target))
            {
                int width = r.X + r.W - (int)target;
                if (width >= Canvas.MinWindowWidth)
                    r = new WindowRect((int)target, r.Y, width, r.H);
            }
        }
        if (snapRight)
        {
            // The right edge moves: the origin stays, the width changes.
            double best = double.MaxValue, targetEdge = double.NaN;
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, n.Y, n.Y + n.H, threshold)) continue;
                double d = Math.Abs((r.X + r.W) - (n.X - gap));
                if (d <= threshold && d < best) { best = d; targetEdge = n.X - gap; }
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, m.Y, m.Bottom, threshold)) continue;
                double d = Math.Abs((r.X + r.W) - m.Right);
                if (d <= threshold && d < best) { best = d; targetEdge = m.Right; }
            }
            if (!double.IsNaN(targetEdge))
            {
                int width = (int)(targetEdge - r.X);
                if (width >= Canvas.MinWindowWidth)
                    r = new WindowRect(r.X, r.Y, width, r.H);
            }
        }
    }

    /// <summary>Snap the moving Y edge(s) of a resize to neighbour and monitor edges.</summary>
    private static void SnapResizeY(
        ref WindowRect r, IReadOnlyList<WindowRect> neighbours, IScreens screens,
        bool snapTop, bool snapBottom, int gap, int threshold)
    {
        if (snapTop)
        {
            double best = double.MaxValue, target = double.NaN;
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, n.X, n.X + n.W, threshold)) continue;
                double d = Math.Abs(r.Y - (n.Y + n.H + gap));
                if (d <= threshold && d < best) { best = d; target = n.Y + n.H + gap; }
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, m.X, m.Right, threshold)) continue;
                double monitorTopWithGap = m.Y + gap;
                double d = Math.Abs(r.Y - monitorTopWithGap);
                if (d <= threshold && d < best) { best = d; target = monitorTopWithGap; }
            }
            if (!double.IsNaN(target))
            {
                int height = r.Y + r.H - (int)target;
                if (height >= Canvas.MinWindowHeight)
                    r = new WindowRect(r.X, (int)target, r.W, height);
            }
        }
        if (snapBottom)
        {
            // The bottom edge moves: the origin stays, the height changes.
            double best = double.MaxValue, targetEdge = double.NaN;
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, n.X, n.X + n.W, threshold)) continue;
                double d = Math.Abs((r.Y + r.H) - (n.Y - gap));
                if (d <= threshold && d < best) { best = d; targetEdge = n.Y - gap; }
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, m.X, m.Right, threshold)) continue;
                double d = Math.Abs((r.Y + r.H) - m.Bottom);
                if (d <= threshold && d < best) { best = d; targetEdge = m.Bottom; }
            }
            if (!double.IsNaN(targetEdge))
            {
                int height = (int)(targetEdge - r.Y);
                if (height >= Canvas.MinWindowHeight)
                    r = new WindowRect(r.X, r.Y, r.W, height);
            }
        }
    }

    /// <summary>True when [aMin,aMax] and [bMin,bMax] overlap within a tolerance.</summary>
    private static bool OverlapsTolerant(int aMin, int aMax, int bMin, int bMax, int threshold)
        => aMin - threshold <= bMax && bMin - threshold <= aMax;
}