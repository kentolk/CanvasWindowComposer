using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Pure placement math for rule-driven window geometry: 'auto' placement next
/// to the nearest visible window on the same monitor with a gap, plus
/// Position/Size/Output spec resolution. No Win32, no WinForms.
/// </summary>
internal static class WindowPlacementSolver
{
    /// <summary>Default gap between the new window and its nearest neighbour.</summary>
    public const int DefaultGapPx = 5;

    /// <summary>
    /// Places <paramref name="newRect"/> on <paramref name="monitor"/> next to
    /// the nearest occupied rect, separated by <paramref name="gap"/> pixels and
    /// without overlapping any occupied rect. Candidate order: right, below,
    /// left, above the nearest neighbour. When no candidate fits cleanly (monitor
    /// too full), the rect is clamped into the monitor and pushed away from
    /// overlaps as far as the monitor allows.
    /// </summary>
    public static WindowRect PlaceAuto(
        WindowRect newRect,
        (int x, int y, int w, int h) monitor,
        IReadOnlyList<WindowRect> occupied,
        int gap = DefaultGapPx)
    {
        if (gap < 0) gap = 0;
        if (monitor.w <= 0 || monitor.h <= 0) return newRect;

        var monitorRect = new WindowRect(monitor.x, monitor.y, monitor.w, monitor.h);
        var onMonitor = new List<WindowRect>();
        foreach (var r in occupied)
            if (r.W > 0 && r.H > 0 && Intersects(r, monitorRect))
                onMonitor.Add(r);

        if (onMonitor.Count == 0)
            return ClampInto(monitor, newRect);

        WindowRect nearest = onMonitor[0];
        long bestDistance = long.MaxValue;
        foreach (var r in onMonitor)
        {
            long d = CenterDistance(newRect, r);
            if (d < bestDistance)
            {
                bestDistance = d;
                nearest = r;
            }
        }

        return PlaceNextTo(nearest, newRect, monitor, onMonitor, gap);
    }

    /// <summary>
    /// Places <paramref name="newRect"/> in the first slot around the given
    /// <paramref name="nearest"/> rect that fits inside <paramref name="monitor"/>
    /// without overlapping <paramref name="occupied"/> — right, below, left,
    /// above, separated by <paramref name="gap"/>. Unlike <see cref="PlaceAuto"/>
    /// the neighbour is given, not searched for, so the caller decides what the
    /// new rect sits beside. Same fallback when the monitor is too full for a
    /// clean slot: clamp and push away from overlaps.
    /// </summary>
    public static WindowRect PlaceNextTo(
        WindowRect nearest,
        WindowRect newRect,
        (int x, int y, int w, int h) monitor,
        IReadOnlyList<WindowRect> occupied,
        int gap = DefaultGapPx)
    {
        if (gap < 0) gap = 0;
        if (monitor.w <= 0 || monitor.h <= 0) return newRect;

        var candidates = new[]
        {
            new WindowRect(nearest.X + nearest.W + gap, nearest.Y, newRect.W, newRect.H),
            new WindowRect(nearest.X, nearest.Y + nearest.H + gap, newRect.W, newRect.H),
            new WindowRect(nearest.X - gap - newRect.W, nearest.Y, newRect.W, newRect.H),
            new WindowRect(nearest.X, nearest.Y - gap - newRect.H, newRect.W, newRect.H),
        };

        foreach (var candidate in candidates)
        {
            var clamped = ClampInto(monitor, candidate);
            if (!OverlapsAny(clamped, occupied))
                return clamped;
        }

        // Monitor is too full for a clean slot: clamp and push away from overlaps.
        return ResolveOverlaps(ClampInto(monitor, candidates[0]), monitor, occupied, gap);
    }

    /// <summary>
    /// Parses a "WxH" size spec (e.g. "800x600", also accepts "800*600").
    /// Null/empty/malformed or non-positive values fall back to the current size.
    /// </summary>
    public static (int w, int h) ResolveSize(string? spec, int fallbackW, int fallbackH)
    {
        if (string.IsNullOrWhiteSpace(spec)) return (fallbackW, fallbackH);

        string s = spec.Trim().ToLowerInvariant();
        int sep = s.IndexOfAny(new[] { 'x', '*' });
        if (sep <= 0 || sep >= s.Length - 1) return (fallbackW, fallbackH);

        if (int.TryParse(s[..sep], out int w) &&
            int.TryParse(s[(sep + 1)..], out int h) &&
            w > 0 && h > 0)
            return (w, h);

        return (fallbackW, fallbackH);
    }

    /// <summary>
    /// Resolves a named position spec ('top-left', 'top', 'top-right', 'left',
    /// 'right', 'bottom-left', 'bottom', 'bottom-right', 'center') against a
    /// monitor and window size. Null/empty/unknown keeps the current position.
    /// </summary>
    public static (int x, int y) ResolvePosition(
        string? spec, (int x, int y, int w, int h) monitor, (int w, int h) size,
        int currentX, int currentY)
    {
        if (string.IsNullOrWhiteSpace(spec)) return (currentX, currentY);

        int right = monitor.x + monitor.w - size.w;
        int bottom = monitor.y + monitor.h - size.h;
        int centerX = monitor.x + (monitor.w - size.w) / 2;
        int centerY = monitor.y + (monitor.h - size.h) / 2;

        return spec.Trim().ToLowerInvariant() switch
        {
            "top-left" => (monitor.x, monitor.y),
            "top" => (centerX, monitor.y),
            "top-right" => (right, monitor.y),
            "left" => (monitor.x, centerY),
            "right" => (right, centerY),
            "bottom-left" => (monitor.x, bottom),
            "bottom" => (centerX, bottom),
            "bottom-right" => (right, bottom),
            "center" or "middle" => (centerX, centerY),
            _ => (currentX, currentY),
        };
    }

    /// <summary>
    /// Resolves an Output spec (monitor index as a non-negative decimal string)
    /// to a monitor index in [0, monitorCount). Null/empty/out-of-range/unparseable
    /// returns -1 ("no constraint").
    /// </summary>
    public static int SelectMonitorIndex(string? outputSpec, int monitorCount)
    {
        if (monitorCount <= 0) return -1;
        if (string.IsNullOrWhiteSpace(outputSpec)) return -1;
        if (int.TryParse(outputSpec.Trim(), out int idx) && idx >= 0 && idx < monitorCount)
            return idx;
        return -1;
    }

    /// <summary>
    /// Index of the monitor whose working area contains the point, or -1.
    /// </summary>
    public static int FindMonitorContaining(
        IReadOnlyList<(int x, int y, int w, int h)> screens, int px, int py)
    {
        for (int i = 0; i < screens.Count; i++)
        {
            var (x, y, w, h) = screens[i];
            if (px >= x && px < x + w && py >= y && py < y + h)
                return i;
        }
        return -1;
    }

    private static WindowRect ClampInto((int x, int y, int w, int h) monitor, WindowRect rect)
    {
        int maxX = monitor.x + Math.Max(0, monitor.w - rect.W);
        int maxY = monitor.y + Math.Max(0, monitor.h - rect.H);
        int x = Math.Clamp(rect.X, monitor.x, maxX);
        int y = Math.Clamp(rect.Y, monitor.y, maxY);
        return rect with { X = x, Y = y };
    }

    private static WindowRect ResolveOverlaps(
        WindowRect rect, (int x, int y, int w, int h) monitor,
        IReadOnlyList<WindowRect> occupied, int gap)
    {
        for (int iter = 0; iter <= occupied.Count; iter++)
        {
            WindowRect? hit = null;
            foreach (var r in occupied)
            {
                if (Intersects(rect, r)) { hit = r; break; }
            }
            if (hit is null) break;

            int rightShift = (hit.Value.X + hit.Value.W + gap) - rect.X;
            if (rightShift > 0 && rect.X + rightShift + rect.W <= monitor.x + monitor.w)
            {
                rect = rect with { X = rect.X + rightShift };
                continue;
            }

            int downShift = (hit.Value.Y + hit.Value.H + gap) - rect.Y;
            if (downShift > 0 && rect.Y + downShift + rect.H <= monitor.y + monitor.h)
            {
                rect = rect with { Y = rect.Y + downShift };
                continue;
            }

            break;
        }
        return rect;
    }

    private static bool Intersects(WindowRect a, WindowRect b) =>
        a.X < b.X + b.W && a.X + a.W > b.X &&
        a.Y < b.Y + b.H && a.Y + a.H > b.Y;

    private static bool OverlapsAny(WindowRect rect, IReadOnlyList<WindowRect> others)
    {
        foreach (var r in others)
            if (Intersects(rect, r))
                return true;
        return false;
    }

    private static long CenterDistance(WindowRect a, WindowRect b)
    {
        long ax = a.X + a.W / 2, ay = a.Y + a.H / 2;
        long bx = b.X + b.W / 2, by = b.Y + b.H / 2;
        long dx = ax - bx, dy = ay - by;
        return dx * dx + dy * dy;
    }
}