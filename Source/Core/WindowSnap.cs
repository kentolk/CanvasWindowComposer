using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// The snapped resize rect plus the ruler guides for the edges that clicked
/// (one per snapped axis; monitor-edge snaps carry no guide).
/// </summary>
internal readonly record struct ResizeSnapResult(WindowRect Rect, IReadOnlyList<SnapGuide> Guides);

/// <summary>
/// Pure snap geometry for the Alt+LMB drag and Alt+RMB resize gestures: the
/// dragged rect's edges click to neighbouring windows with a fixed gap, snap
/// to the screen edges with a top inset, and a mouse poke against a monitor's top edge
/// maximizes to that monitor's working area. The resize edge additionally
/// straightens like the move magnet's ruler: flush to the same-side neighbour
/// edges and to the neighbour's size, with guide lines for every snapped edge.
/// No Win32/WinForms — the caller supplies screen-space rects.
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
    /// away), snaps to the monitor edges (with the top inset), and straightens
    /// like the move magnet's ruler: flush to the same-side neighbour edges and
    /// to the neighbour's size when the dragged dimension comes within
    /// <paramref name="thresholdPx"/>. All candidates compete by distance to
    /// the moving edge; the closest wins. An edge only snaps while the dragged
    /// rect's perpendicular range overlaps the snap target's (within
    /// <paramref name="thresholdPx"/>), so edges do not grab across a gap.
    /// A Centre axis never snaps — AltSnap leaves centre resizes unsnapped.
    /// A Pinned axis (edge grab) never snaps either: that side does not move.
    /// </summary>
    public static ResizeSnapResult SnapResizeWithGuides(
        WindowRect resized,
        IReadOnlyList<WindowRect> neighbours,
        IScreens screens,
        ResizeAxis axisX,
        ResizeAxis axisY,
        int gapPx = GapPx,
        int thresholdPx = ThresholdPx)
    {
        var guides = new List<SnapGuide>();
        var r = resized;
        if (axisX != ResizeAxis.Center && axisX != ResizeAxis.Pinned && r.W > Canvas.MinWindowWidth)
            SnapResizeX(ref r, neighbours, screens, axisX == ResizeAxis.Min, axisX == ResizeAxis.Max, gapPx, thresholdPx, guides);
        if (axisY != ResizeAxis.Center && axisY != ResizeAxis.Pinned && r.H > Canvas.MinWindowHeight)
            SnapResizeY(ref r, neighbours, screens, axisY == ResizeAxis.Min, axisY == ResizeAxis.Max, gapPx, thresholdPx, guides);
        return new ResizeSnapResult(r, guides);
    }

    /// <summary><see cref="SnapResizeWithGuides"/> without the guides.</summary>
    public static WindowRect SnapResize(
        WindowRect resized,
        IReadOnlyList<WindowRect> neighbours,
        IScreens screens,
        ResizeAxis axisX,
        ResizeAxis axisY,
        int gapPx = GapPx,
        int thresholdPx = ThresholdPx)
        => SnapResizeWithGuides(resized, neighbours, screens, axisX, axisY, gapPx, thresholdPx).Rect;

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

    /// <summary>
    /// One place the moving resize edge can click to, with the distance from
    /// its current position. Distances beyond the threshold never win; ties go
    /// to the first candidate added.
    /// </summary>
    private readonly record struct EdgeCandidate(double Distance, double Target, SnapGuide? Guide);

    private static bool PickBestEdge(IReadOnlyList<EdgeCandidate> candidates, int threshold,
        out double target, out SnapGuide? guide)
    {
        target = double.NaN;
        guide = null;
        double best = double.MaxValue;
        foreach (var c in candidates)
        {
            if (c.Distance > threshold || c.Distance >= best) continue;
            best = c.Distance;
            target = c.Target;
            guide = c.Guide;
        }
        return !double.IsNaN(target);
    }

    /// <summary>Vertical ruler line at <paramref name="position"/>, spanning both rects.</summary>
    private static SnapGuide VGuide(double position, WindowRect a, WindowRect b) =>
        new(true, position, Math.Min(a.Y, b.Y), Math.Max(a.Y + a.H, b.Y + b.H));

    /// <summary>Horizontal ruler line at <paramref name="position"/>, spanning both rects.</summary>
    private static SnapGuide HGuide(double position, WindowRect a, WindowRect b) =>
        new(false, position, Math.Min(a.X, b.X), Math.Max(a.X + a.W, b.X + b.W));

    /// <summary>
    /// Snap the moving X edge(s) of a resize. Every neighbour edge is a
    /// candidate: the facing edge with the gap, the same-edge ruler (flush),
    /// and the size magnet (the dragged edge lands so the rect's width equals
    /// the neighbour's width). Monitor edges compete silently.
    /// </summary>
    private static void SnapResizeX(
        ref WindowRect r, IReadOnlyList<WindowRect> neighbours, IScreens screens,
        bool snapLeft, bool snapRight, int gap, int threshold, List<SnapGuide> guides)
    {
        if (snapLeft)
        {
            var candidates = new List<EdgeCandidate>();
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, n.Y, n.Y + n.H, threshold)) continue;
                candidates.Add(new EdgeCandidate(Math.Abs(r.X - (n.X + n.W + gap)),
                    n.X + n.W + gap, VGuide(n.X + n.W + gap / 2.0, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs(r.X - n.X),
                    n.X, VGuide(n.X, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs(r.W - n.W),
                    r.X + r.W - n.W, VGuide(r.X + r.W - n.W, r, n)));
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, m.Y, m.Bottom, threshold)) continue;
                candidates.Add(new EdgeCandidate(Math.Abs(r.X - m.X), m.X, null));
            }
            if (PickBestEdge(candidates, threshold, out double target, out SnapGuide? guide))
            {
                int width = r.X + r.W - (int)target;
                if (width >= Canvas.MinWindowWidth)
                {
                    r = new WindowRect((int)target, r.Y, width, r.H);
                    if (guide is SnapGuide g) guides.Add(g);
                }
            }
        }
        if (snapRight)
        {
            // The right edge moves: the origin stays, the width changes.
            var candidates = new List<EdgeCandidate>();
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, n.Y, n.Y + n.H, threshold)) continue;
                candidates.Add(new EdgeCandidate(Math.Abs((r.X + r.W) - (n.X - gap)),
                    n.X - gap, VGuide(n.X - gap / 2.0, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs((r.X + r.W) - (n.X + n.W)),
                    n.X + n.W, VGuide(n.X + n.W, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs(r.W - n.W),
                    r.X + n.W, VGuide(r.X + n.W, r, n)));
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.Y, r.Y + r.H, m.Y, m.Bottom, threshold)) continue;
                candidates.Add(new EdgeCandidate(Math.Abs((r.X + r.W) - m.Right), m.Right, null));
            }
            if (PickBestEdge(candidates, threshold, out double targetEdge, out SnapGuide? guide))
            {
                int width = (int)(targetEdge - r.X);
                if (width >= Canvas.MinWindowWidth)
                {
                    r = new WindowRect(r.X, r.Y, width, r.H);
                    if (guide is SnapGuide g) guides.Add(g);
                }
            }
        }
    }

    /// <summary>
    /// Snap the moving Y edge(s) of a resize. Same candidate families as the
    /// X axis: facing edge with the gap, same-edge ruler, size magnet; monitor
    /// edges compete silently.
    /// </summary>
    private static void SnapResizeY(
        ref WindowRect r, IReadOnlyList<WindowRect> neighbours, IScreens screens,
        bool snapTop, bool snapBottom, int gap, int threshold, List<SnapGuide> guides)
    {
        if (snapTop)
        {
            var candidates = new List<EdgeCandidate>();
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, n.X, n.X + n.W, threshold)) continue;
                candidates.Add(new EdgeCandidate(Math.Abs(r.Y - (n.Y + n.H + gap)),
                    n.Y + n.H + gap, HGuide(n.Y + n.H + gap / 2.0, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs(r.Y - n.Y),
                    n.Y, HGuide(n.Y, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs(r.H - n.H),
                    r.Y + r.H - n.H, HGuide(r.Y + r.H - n.H, r, n)));
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, m.X, m.Right, threshold)) continue;
                double monitorTopWithGap = m.Y + gap;
                candidates.Add(new EdgeCandidate(Math.Abs(r.Y - monitorTopWithGap), monitorTopWithGap, null));
            }
            if (PickBestEdge(candidates, threshold, out double target, out SnapGuide? guide))
            {
                int height = r.Y + r.H - (int)target;
                if (height >= Canvas.MinWindowHeight)
                {
                    r = new WindowRect(r.X, (int)target, r.W, height);
                    if (guide is SnapGuide g) guides.Add(g);
                }
            }
        }
        if (snapBottom)
        {
            // The bottom edge moves: the origin stays, the height changes.
            var candidates = new List<EdgeCandidate>();
            foreach (var n in neighbours)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, n.X, n.X + n.W, threshold)) continue;
                candidates.Add(new EdgeCandidate(Math.Abs((r.Y + r.H) - (n.Y - gap)),
                    n.Y - gap, HGuide(n.Y - gap / 2.0, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs((r.Y + r.H) - (n.Y + n.H)),
                    n.Y + n.H, HGuide(n.Y + n.H, r, n)));
                candidates.Add(new EdgeCandidate(Math.Abs(r.H - n.H),
                    r.Y + n.H, HGuide(r.Y + n.H, r, n)));
            }
            foreach (var m in screens.AllBounds)
            {
                if (!OverlapsTolerant(r.X, r.X + r.W, m.X, m.Right, threshold)) continue;
                candidates.Add(new EdgeCandidate(Math.Abs((r.Y + r.H) - m.Bottom), m.Bottom, null));
            }
            if (PickBestEdge(candidates, threshold, out double targetEdge, out SnapGuide? guide))
            {
                int height = (int)(targetEdge - r.Y);
                if (height >= Canvas.MinWindowHeight)
                {
                    r = new WindowRect(r.X, r.Y, r.W, height);
                    if (guide is SnapGuide g) guides.Add(g);
                }
            }
        }
    }

    /// <summary>True when [aMin,aMax] and [bMin,bMax] overlap within a tolerance.</summary>
    private static bool OverlapsTolerant(int aMin, int aMax, int bMin, int bMax, int threshold)
        => aMin - threshold <= bMax && bMin - threshold <= aMax;
}