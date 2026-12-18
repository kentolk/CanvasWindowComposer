using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

internal readonly record struct ClusterWindow(
    IntPtr HWnd,
    WindowRect Rect,
    WindowState State = WindowState.Normal,
    bool PinnedToScreen = false,
    WidgetMode WidgetMode = WidgetMode.None);

internal readonly record struct SnapGuide(bool IsVertical, double Position, double Start, double End);

internal readonly record struct ClusterSnapResult(WindowRect Rect, IReadOnlyList<SnapGuide> Guides);

/// <summary>Pure geometry for grouping and snapping nearby canvas windows.</summary>
internal static class SnapCluster
{
    public static IReadOnlyList<ClusterWindow> FromCanvas(
        Canvas canvas,
        TrackedWindowMetadata? metadata = null,
        bool screenCoordinates = false)
    {
        var windows = new List<ClusterWindow>(canvas.Windows.Count);
        foreach (var (hWnd, world) in canvas.Windows)
        {
            WindowRect rect = screenCoordinates
                ? canvas.WorldToScreen(world)
                : new WindowRect(
                    (int)Math.Round(world.X),
                    (int)Math.Round(world.Y),
                    (int)Math.Round(world.W),
                    (int)Math.Round(world.H));
            windows.Add(new ClusterWindow(
                hWnd,
                rect,
                world.State,
                world.PinnedToScreen,
                metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None));
        }
        return windows;
    }

    public static IReadOnlyList<IntPtr> FindCluster(
        IReadOnlyList<ClusterWindow> windows,
        IntPtr rootHwnd,
        int gap = WindowSnap.GapPx,
        int epsilon = 4)
    {
        var byHwnd = windows
            .Where(IsEligible)
            .GroupBy(window => window.HWnd)
            .ToDictionary(group => group.Key, group => group.First());
        if (!byHwnd.ContainsKey(rootHwnd))
            return Array.Empty<IntPtr>();

        var result = new List<IntPtr>();
        var visited = new HashSet<IntPtr> { rootHwnd };
        var pending = new Queue<IntPtr>();
        pending.Enqueue(rootHwnd);

        while (pending.Count != 0)
        {
            IntPtr currentHwnd = pending.Dequeue();
            result.Add(currentHwnd);
            var current = byHwnd[currentHwnd];
            foreach (var candidate in byHwnd.Values)
            {
                if (visited.Contains(candidate.HWnd) ||
                    !AreClusterNeighbors(current.Rect, candidate.Rect, gap, epsilon))
                    continue;
                visited.Add(candidate.HWnd);
                pending.Enqueue(candidate.HWnd);
            }
        }

        return result;
    }

    public static ClusterSnapResult ComputeSnap(
        WindowRect movingRect,
        IReadOnlyCollection<IntPtr> movingHwnds,
        IReadOnlyList<ClusterWindow> neighbors,
        int gap = WindowSnap.GapPx,
        int snapThreshold = WindowSnap.ThresholdPx)
    {
        var guides = new List<SnapGuide>();
        int snappedX = FindSnapX(movingRect, movingHwnds, neighbors, gap, snapThreshold, guides);
        var afterX = new WindowRect(snappedX, movingRect.Y, movingRect.W, movingRect.H);
        int snappedY = FindSnapY(afterX, movingHwnds, neighbors, gap, snapThreshold, guides);
        return new ClusterSnapResult(
            new WindowRect(snappedX, snappedY, movingRect.W, movingRect.H),
            guides);
    }

    public static IReadOnlyDictionary<IntPtr, WindowRect> ResizeClusterProportional(
        IReadOnlyDictionary<IntPtr, WindowRect> clusterRects,
        IntPtr resizedHwnd,
        int newW,
        int newH,
        int gap = WindowSnap.GapPx,
        int minW = Canvas.MinWindowWidth,
        int minH = Canvas.MinWindowHeight)
    {
        if (!clusterRects.TryGetValue(resizedHwnd, out var root) || root.W <= 0 || root.H <= 0)
        {
            var unchanged = new Dictionary<IntPtr, WindowRect>(clusterRects.Count);
            foreach (var (hWnd, rect) in clusterRects)
                unchanged[hWnd] = rect;
            return unchanged;
        }

        int width = Math.Max(minW, newW);
        int height = Math.Max(minH, newH);
        double scaleX = width / (double)root.W;
        double scaleY = height / (double)root.H;
        var result = new Dictionary<IntPtr, WindowRect>(clusterRects.Count);
        foreach (var (hWnd, rect) in clusterRects)
        {
            int x = root.X + (int)Math.Round((rect.X - root.X) * scaleX);
            int y = root.Y + (int)Math.Round((rect.Y - root.Y) * scaleY);
            int w = Math.Max(minW, (int)Math.Round(rect.W * scaleX));
            int h = Math.Max(minH, (int)Math.Round(rect.H * scaleY));
            if (hWnd != resizedHwnd)
            {
                if (rect.X >= root.X + root.W + gap)
                    x = Math.Max(x, root.X + width + gap);
                else if (rect.X + rect.W <= root.X - gap)
                    x = Math.Min(x, root.X - gap - w);
                if (rect.Y >= root.Y + root.H + gap)
                    y = Math.Max(y, root.Y + height + gap);
                else if (rect.Y + rect.H <= root.Y - gap)
                    y = Math.Min(y, root.Y - gap - h);
            }
            result[hWnd] = hWnd == resizedHwnd
                ? new WindowRect(root.X, root.Y, width, height)
                : new WindowRect(x, y, w, h);
        }
        return result;
    }

    public static WindowRect? FindNextSnapStop(
        IReadOnlyList<ClusterWindow> windows,
        IntPtr movingHwnd,
        NavDirection direction,
        int gap = WindowSnap.GapPx)
    {
        var moving = windows.FirstOrDefault(window => window.HWnd == movingHwnd);
        if (moving.HWnd == IntPtr.Zero || !IsEligible(moving))
            return null;

        ClusterWindow? best = null;
        int bestDistance = int.MaxValue;
        foreach (var candidate in windows)
        {
            if (candidate.HWnd == movingHwnd || !IsEligible(candidate))
                continue;

            int distance = direction switch
            {
                NavDirection.Right when candidate.Rect.X >= moving.Rect.X + moving.Rect.W &&
                    Overlap(moving.Rect.Y, moving.Rect.Y + moving.Rect.H, candidate.Rect.Y, candidate.Rect.Y + candidate.Rect.H)
                    => candidate.Rect.X - (moving.Rect.X + moving.Rect.W),
                NavDirection.Left when candidate.Rect.X + candidate.Rect.W <= moving.Rect.X &&
                    Overlap(moving.Rect.Y, moving.Rect.Y + moving.Rect.H, candidate.Rect.Y, candidate.Rect.Y + candidate.Rect.H)
                    => moving.Rect.X - (candidate.Rect.X + candidate.Rect.W),
                NavDirection.Down when candidate.Rect.Y >= moving.Rect.Y + moving.Rect.H &&
                    Overlap(moving.Rect.X, moving.Rect.X + moving.Rect.W, candidate.Rect.X, candidate.Rect.X + candidate.Rect.W)
                    => candidate.Rect.Y - (moving.Rect.Y + moving.Rect.H),
                NavDirection.Up when candidate.Rect.Y + candidate.Rect.H <= moving.Rect.Y &&
                    Overlap(moving.Rect.X, moving.Rect.X + moving.Rect.W, candidate.Rect.X, candidate.Rect.X + candidate.Rect.W)
                    => moving.Rect.Y - (candidate.Rect.Y + candidate.Rect.H),
                _ => -1
            };
            if (distance < 0 || distance >= bestDistance)
                continue;
            bestDistance = distance;
            best = candidate;
        }

        if (best is not ClusterWindow target)
            return null;
        return direction switch
        {
            NavDirection.Right => new WindowRect(target.Rect.X - gap - moving.Rect.W, moving.Rect.Y, moving.Rect.W, moving.Rect.H),
            NavDirection.Left => new WindowRect(target.Rect.X + target.Rect.W + gap, moving.Rect.Y, moving.Rect.W, moving.Rect.H),
            NavDirection.Down => new WindowRect(moving.Rect.X, target.Rect.Y - gap - moving.Rect.H, moving.Rect.W, moving.Rect.H),
            NavDirection.Up => new WindowRect(moving.Rect.X, target.Rect.Y + target.Rect.H + gap, moving.Rect.W, moving.Rect.H),
            _ => null
        };
    }

    private static int FindSnapX(
        WindowRect moving,
        IReadOnlyCollection<IntPtr> movingHwnds,
        IReadOnlyList<ClusterWindow> neighbors,
        int gap,
        int threshold,
        List<SnapGuide> guides)
    {
        int bestX = moving.X;
        int bestDistance = threshold + 1;
        SnapGuide? bestGuide = null;
        foreach (var neighbor in neighbors)
        {
            if (!IsEligible(neighbor) || movingHwnds.Contains(neighbor.HWnd))
                continue;

            (int Target, double Guide)[] targets =
            {
                (neighbor.Rect.X - gap - moving.W, neighbor.Rect.X - gap / 2.0),
                (neighbor.Rect.X + neighbor.Rect.W + gap, neighbor.Rect.X + neighbor.Rect.W + gap / 2.0),
                (neighbor.Rect.X, neighbor.Rect.X),
                (neighbor.Rect.X + neighbor.Rect.W - moving.W, neighbor.Rect.X + neighbor.Rect.W),
                (neighbor.Rect.X + (neighbor.Rect.W - moving.W) / 2, neighbor.Rect.X + neighbor.Rect.W / 2.0)
            };
            foreach (var (target, guideX) in targets)
            {
                if (!Overlap(moving.Y, moving.Y + moving.H, neighbor.Rect.Y, neighbor.Rect.Y + neighbor.Rect.H))
                    continue;
                int distance = Math.Abs(target - moving.X);
                if (distance > threshold || distance >= bestDistance)
                    continue;

                bestX = target;
                bestDistance = distance;
                bestGuide = new SnapGuide(
                    true,
                    guideX,
                    Math.Min(moving.Y, neighbor.Rect.Y),
                    Math.Max(moving.Y + moving.H, neighbor.Rect.Y + neighbor.Rect.H));
            }
        }

        if (bestGuide is SnapGuide guide)
            guides.Add(guide);
        return bestX;
    }

    private static int FindSnapY(
        WindowRect moving,
        IReadOnlyCollection<IntPtr> movingHwnds,
        IReadOnlyList<ClusterWindow> neighbors,
        int gap,
        int threshold,
        List<SnapGuide> guides)
    {
        int bestY = moving.Y;
        int bestDistance = threshold + 1;
        SnapGuide? bestGuide = null;
        foreach (var neighbor in neighbors)
        {
            if (!IsEligible(neighbor) || movingHwnds.Contains(neighbor.HWnd))
                continue;

            (int Target, double Guide)[] targets =
            {
                (neighbor.Rect.Y - gap - moving.H, neighbor.Rect.Y - gap / 2.0),
                (neighbor.Rect.Y + neighbor.Rect.H + gap, neighbor.Rect.Y + neighbor.Rect.H + gap / 2.0),
                (neighbor.Rect.Y, neighbor.Rect.Y),
                (neighbor.Rect.Y + neighbor.Rect.H - moving.H, neighbor.Rect.Y + neighbor.Rect.H),
                (neighbor.Rect.Y + (neighbor.Rect.H - moving.H) / 2, neighbor.Rect.Y + neighbor.Rect.H / 2.0)
            };
            foreach (var (target, guideY) in targets)
            {
                if (!Overlap(moving.X, moving.X + moving.W, neighbor.Rect.X, neighbor.Rect.X + neighbor.Rect.W))
                    continue;
                int distance = Math.Abs(target - moving.Y);
                if (distance > threshold || distance >= bestDistance)
                    continue;

                bestY = target;
                bestDistance = distance;
                bestGuide = new SnapGuide(
                    false,
                    guideY,
                    Math.Min(moving.X, neighbor.Rect.X),
                    Math.Max(moving.X + moving.W, neighbor.Rect.X + neighbor.Rect.W));
            }
        }

        if (bestGuide is SnapGuide guide)
            guides.Add(guide);
        return bestY;
    }

    private static bool AreClusterNeighbors(WindowRect a, WindowRect b, int gap, int epsilon)
    {
        bool verticalOverlap = Overlap(a.Y, a.Y + a.H, b.Y, b.Y + b.H);
        bool horizontalOverlap = Overlap(a.X, a.X + a.W, b.X, b.X + b.W);
        return (verticalOverlap &&
                (WithinGap(a.X + a.W, b.X, gap, epsilon) || WithinGap(b.X + b.W, a.X, gap, epsilon))) ||
               (horizontalOverlap &&
                (WithinGap(a.Y + a.H, b.Y, gap, epsilon) || WithinGap(b.Y + b.H, a.Y, gap, epsilon)));
    }

    private static bool WithinGap(int firstEdge, int secondEdge, int gap, int epsilon)
    {
        int distance = secondEdge - firstEdge;
        return distance >= gap - epsilon && distance <= gap + epsilon;
    }

    private static bool Overlap(int aMin, int aMax, int bMin, int bMax) =>
        Math.Min(aMax, bMax) - Math.Max(aMin, bMin) > 0;

    private static bool IsEligible(ClusterWindow window) =>
        window.State == WindowState.Normal &&
        !window.PinnedToScreen &&
        window.WidgetMode != WidgetMode.Fixed;
}
