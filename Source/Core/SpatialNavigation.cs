using System;
using System.Collections.Generic;

namespace CanvasDesktop;

internal readonly record struct NavTarget(
    IntPtr HWnd,
    string? AnchorId,
    double X,
    double Y,
    double W,
    double H,
    bool IsAnchor,
    bool IsMinimized = false,
    bool PinnedToScreen = false,
    WidgetMode WidgetMode = WidgetMode.None,
    bool ExcludedFromNavigation = false);

/// <summary>Pure directional selection over window and anchor world rectangles.</summary>
internal static class SpatialNavigation
{
    private const double ConeSlope = 1.5;
    private const double PerpendicularPenalty = 2.0;

    public static NavTarget? FindNextInDirection(
        NavTarget origin, IEnumerable<NavTarget> targets, NavDirection direction)
    {
        ArgumentNullException.ThrowIfNull(targets);

        var candidates = new List<(NavTarget Target, double Main, double Perpendicular)>();
        foreach (var target in targets)
        {
            if (IsExcluded(origin, target) || !HasFiniteGeometry(target))
                continue;

            var (main, perpendicular) = DirectionalVector(origin, target, direction);
            if (main > 0)
                candidates.Add((target, main, Math.Abs(perpendicular)));
        }

        var inCone = candidates.FindAll(candidate =>
            candidate.Perpendicular <= candidate.Main * ConeSlope);
        IReadOnlyList<(NavTarget Target, double Main, double Perpendicular)> eligible =
            inCone.Count != 0 ? inCone : candidates;

        NavTarget? best = null;
        double bestScore = double.MaxValue;
        foreach (var candidate in eligible)
        {
            double score = candidate.Main + candidate.Perpendicular * PerpendicularPenalty;
            if (score >= bestScore) continue;
            bestScore = score;
            best = candidate.Target;
        }
        return best;
    }

    private static bool IsExcluded(NavTarget origin, NavTarget target)
    {
        if (target.IsMinimized || target.PinnedToScreen ||
            target.WidgetMode != WidgetMode.None || target.ExcludedFromNavigation)
            return true;

        if (target.IsAnchor != origin.IsAnchor)
            return false;
        return target.IsAnchor
            ? !string.IsNullOrEmpty(origin.AnchorId) && target.AnchorId == origin.AnchorId
            : origin.HWnd != IntPtr.Zero && target.HWnd == origin.HWnd;
    }

    private static bool HasFiniteGeometry(NavTarget target) =>
        double.IsFinite(target.X) && double.IsFinite(target.Y) &&
        double.IsFinite(target.W) && double.IsFinite(target.H) &&
        target.W >= 0 && target.H >= 0;

    private static (double main, double perpendicular) DirectionalVector(
        NavTarget origin, NavTarget target, NavDirection direction)
    {
        double dx = target.X + target.W / 2 - (origin.X + origin.W / 2);
        double dy = target.Y + target.H / 2 - (origin.Y + origin.H / 2);
        return direction switch
        {
            NavDirection.Right => (dx, dy),
            NavDirection.Left => (-dx, dy),
            NavDirection.Down => (dy, dx),
            NavDirection.Up => (-dy, dx),
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
    }
}
