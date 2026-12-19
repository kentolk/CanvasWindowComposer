using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Pure overlap-resolution math (step 12): after a window has landed
/// somewhere — a drag/resize release, an Alt+M fit or a newly discovered
/// window — the neighbours it overlaps are pushed away from it along the
/// shortest axis by the minimum vector that restores the configured gap.
/// The landing window itself never moves; the push cascades through the
/// overlap chain but is capped at a small number of neighbours so a messy
/// pile cannot scatter across the canvas. No Win32, no WinForms, no canvas:
/// the solver works on plain <see cref="WorldRect"/> values in whatever
/// coordinate space the caller supplies.
/// </summary>
internal static class AntiOverlapSolver
{
    /// <summary>Default gap kept between a pushed window and its obstacle.</summary>
    public const double DefaultGapPx = 5.0;

    /// <summary>
    /// Maximum number of neighbour windows one cascade may push. Windows
    /// beyond the cap stay where they are — the result is best effort, not
    /// a guaranteed overlap-free layout.
    /// </summary>
    public const int MaxCascadeNeighbors = 3;

    /// <summary>
    /// Computes the new rects of the windows that have to move so the
    /// overlap chain rooted at <paramref name="root"/> comes apart with at
    /// least <paramref name="gap"/> between everything that moved. Returns
    /// null when nothing has to move or when the root itself is not a
    /// pushable window (unknown, zero-size, pinned, minimized/maximized —
    /// Fixed widgets are filtered out by the caller, the solver has no
    /// metadata).
    /// </summary>
    public static Dictionary<IntPtr, WorldRect>? ComputePushes(
        IReadOnlyDictionary<IntPtr, WorldRect> windows,
        IntPtr root,
        double gap = DefaultGapPx,
        int maxCascade = MaxCascadeNeighbors)
    {
        if (gap < 0) gap = 0;
        if (maxCascade < 0) maxCascade = 0;
        if (!TryGetPushable(windows, root, out _)) return null;

        // Working copy: pushable windows only. Pinned, minimized/maximized
        // and zero-size rects are neither obstacles nor candidates — they
        // never move and never block a push.
        var working = new Dictionary<IntPtr, WorldRect>();
        foreach (var (hWnd, rect) in windows)
            if (IsPushable(rect))
                working[hWnd] = rect;

        var moved = new Dictionary<IntPtr, WorldRect>();
        var visited = new HashSet<IntPtr> { root };
        var queue = new Queue<IntPtr>();
        EnqueueOverlaps(working, root, visited, queue);

        int pushed = 0;
        while (queue.Count > 0 && pushed < maxCascade)
        {
            IntPtr hWnd = queue.Dequeue();
            if (moved.ContainsKey(hWnd)) continue;

            // Push away from the nearest rect still overlapping this window
            // at this moment — the root or an already-moved neighbour.
            IntPtr? obstacle = NearestOverlap(working, hWnd);
            if (obstacle is null) continue;

            (double dx, double dy) = MinimumPush(working[hWnd], working[obstacle.Value], gap);
            if (dx == 0 && dy == 0) continue;

            var rect = working[hWnd];
            working[hWnd] = rect with { X = rect.X + dx, Y = rect.Y + dy };
            moved[hWnd] = working[hWnd];
            pushed++;

            // Cascade: the new position may overlap further windows.
            EnqueueOverlaps(working, hWnd, visited, queue);
        }

        return moved.Count > 0 ? moved : null;
    }

    private static bool TryGetPushable(
        IReadOnlyDictionary<IntPtr, WorldRect> windows, IntPtr hWnd, out WorldRect rect)
    {
        if (windows.TryGetValue(hWnd, out rect) && IsPushable(rect)) return true;
        rect = default;
        return false;
    }

    private static bool IsPushable(WorldRect rect) =>
        rect.State == WindowState.Normal &&
        !rect.PinnedToScreen &&
        rect.W > 0 && rect.H > 0;

    /// <summary>
    /// Enqueues the windows overlapping <paramref name="hWnd"/>, nearest
    /// centre first, skipping anything already visited.
    /// </summary>
    private static void EnqueueOverlaps(
        Dictionary<IntPtr, WorldRect> working, IntPtr hWnd,
        HashSet<IntPtr> visited, Queue<IntPtr> queue)
    {
        var candidates = new List<(IntPtr HWnd, double Distance)>();
        var origin = working[hWnd];
        double ocx = origin.X + origin.W / 2;
        double ocy = origin.Y + origin.H / 2;

        foreach (var (other, rect) in working)
        {
            if (other == hWnd || visited.Contains(other)) continue;
            if (!Intersects(origin, rect)) continue;
            double cx = rect.X + rect.W / 2 - ocx;
            double cy = rect.Y + rect.H / 2 - ocy;
            candidates.Add((other, cx * cx + cy * cy));
        }

        candidates.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        foreach (var (other, _) in candidates)
        {
            visited.Add(other);
            queue.Enqueue(other);
        }
    }

    /// <summary>
    /// The window whose rect overlaps <paramref name="hWnd"/>'s current rect
    /// with the nearest centre, or null when the window is clear.
    /// </summary>
    private static IntPtr? NearestOverlap(Dictionary<IntPtr, WorldRect> working, IntPtr hWnd)
    {
        var rect = working[hWnd];
        double cx = rect.X + rect.W / 2;
        double cy = rect.Y + rect.H / 2;

        IntPtr best = IntPtr.Zero;
        double bestDistance = double.MaxValue;
        foreach (var (other, otherRect) in working)
        {
            if (other == hWnd) continue;
            if (!Intersects(rect, otherRect)) continue;
            double ox = otherRect.X + otherRect.W / 2 - cx;
            double oy = otherRect.Y + otherRect.H / 2 - cy;
            double distance = ox * ox + oy * oy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = other;
            }
        }
        return best == IntPtr.Zero ? null : best;
    }

    /// <summary>
    /// The minimum translation that separates <paramref name="a"/> from
    /// overlapping <paramref name="b"/> by <paramref name="gap"/>: one axis
    /// only — the one that needs the shorter shift (ties go to X, keeping
    /// the result deterministic). The direction always points away from the
    /// obstacle's centre.
    /// </summary>
    private static (double dx, double dy) MinimumPush(WorldRect a, WorldRect b, double gap)
    {
        double overlapX = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X);
        double overlapY = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);

        double dx = (a.X + a.W / 2) <= (b.X + b.W / 2) ? -(overlapX + gap) : (overlapX + gap);
        double dy = (a.Y + a.H / 2) <= (b.Y + b.H / 2) ? -(overlapY + gap) : (overlapY + gap);

        return Math.Abs(dx) <= Math.Abs(dy) ? (dx, 0) : (0, dy);
    }

    private static bool Intersects(WorldRect a, WorldRect b) =>
        a.X < b.X + b.W && a.X + a.W > b.X &&
        a.Y < b.Y + b.H && a.Y + a.H > b.Y;
}