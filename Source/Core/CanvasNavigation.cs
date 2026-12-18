using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>Direction for <see cref="CanvasNavigation.FindNeighbour"/>.</summary>
internal enum NavDirection { Left, Right, Up, Down }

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
    bool ExcludedFromNavigation = false,
    long ZOrder = 0);

/// <summary>
/// The one place that decides which viewport "jump to this window" centres on,
/// and which window a directional jump lands on.
///
/// Three features navigate the canvas to a window — Alt+S search, the overview's
/// click/Enter, and <see cref="ForegroundCoordinator"/>'s off-screen recentre.
/// They used to pick their own viewport rectangle: the overview measured against
/// <see cref="IScreens.VirtualScreen"/> while the other two used
/// <see cref="IScreens.PrimaryWorkingArea"/>. On a single monitor those agree, so
/// the split went unnoticed; on a multi-monitor layout they land the same window
/// in visibly different places, and on a layout with a monitor left of or above
/// primary (negative virtual-screen origin) the overview's result can sit partly
/// off-screen.
///
/// Primary working area is the right answer: the canvas camera projects to screen
/// coordinates whose origin is the primary monitor's top-left, and the working
/// area excludes the taskbar so a centred window isn't tucked under it.
/// </summary>
internal static class CanvasNavigation
{
    /// <summary>
    /// How much a candidate's sideways offset counts against it relative to its
    /// distance along the direction of travel. Above 1 so a window straight ahead
    /// beats a nearer one off to the side — without it, pressing Right in a grid
    /// can land on a diagonal neighbour.
    /// </summary>
    private const double PerpendicularPenalty = 2.0;

    /// <summary>Ignore candidates this close to the current centre on the travel axis.</summary>
    private const double SameCellEpsilon = 1.0;

    /// <summary>
    /// Where the camera would have to sit to centre <paramref name="world"/>,
    /// without moving it. Separate from <see cref="CenterOnWindow"/> so an
    /// animated jump can compute its destination without firing CameraChanged
    /// twice on the way - every one of those wakes the minimap and re-syncs the
    /// overview.
    /// </summary>
    public static (double x, double y) CameraToCenterOn(Canvas canvas, IScreens screens, WorldRect world)
    {
        var view = screens.PrimaryWorkingArea;
        return (
            world.X + world.W / 2 - view.Width / (2 * canvas.Zoom),
            world.Y + world.H / 2 - view.Height / (2 * canvas.Zoom));
    }

    /// <summary>Centre the canvas camera on <paramref name="world"/>.</summary>
    public static void CenterOnWindow(Canvas canvas, IScreens screens, WorldRect world)
    {
        var (x, y) = CameraToCenterOn(canvas, screens, world);
        canvas.SetCamera(x, y);
    }

    /// <summary>
    /// Move only enough to bring the whole window inside the primary working
    /// area. The window itself is not resized or repositioned.
    /// </summary>
    public static bool ScrollIntoViewMinimal(Canvas canvas, IScreens screens, WorldRect world)
    {
        var r = canvas.WorldToScreen(world);
        var view = screens.PrimaryWorkingArea;
        if (r.W <= 0 || r.H <= 0 || canvas.Zoom <= 0)
            return false;

        double right = r.X + r.W;
        double bottom = r.Y + r.H;
        double dx = r.X < 0 ? r.X / canvas.Zoom :
            right > view.Width ? (right - view.Width) / canvas.Zoom : 0;
        double dy = r.Y < 0 ? r.Y / canvas.Zoom :
            bottom > view.Height ? (bottom - view.Height) / canvas.Zoom : 0;
        if (dx == 0 && dy == 0)
            return false;

        canvas.SetCamera(canvas.CamX + dx, canvas.CamY + dy);
        return true;
    }

    /// <summary>
    /// The largest fraction of any single monitor that <paramref name="r"/>
    /// covers, in the range 0..1. Zero means the window has no pixels anywhere.
    ///
    /// Deliberately a fraction of the *screen*, not of the window. Asking how
    /// much of the window is visible cannot separate the two cases that matter:
    /// a small window sitting off to one side and a large window hanging off an
    /// edge can both be 40% visible, and only one of them fills the view.
    ///
    /// Per monitor rather than against the whole virtual desktop, because a
    /// window filling one screen of three covers a third of the desktop, which is
    /// plainly not "a sliver".
    /// </summary>
    public static double ScreenCoverage(WindowRect r, IScreens screens)
    {
        if (r.W <= 0 || r.H <= 0) return 0;

        double best = 0;
        foreach (var bounds in screens.AllBounds)
        {
            int overlapW = Math.Min(r.X + r.W, bounds.Right) - Math.Max(r.X, bounds.X);
            int overlapH = Math.Min(r.Y + r.H, bounds.Bottom) - Math.Max(r.Y, bounds.Y);
            if (overlapW <= 0 || overlapH <= 0) continue;

            long screenArea = (long)bounds.Width * bounds.Height;
            if (screenArea <= 0) continue;

            best = Math.Max(best, (long)overlapW * overlapH / (double)screenArea);
        }
        return best;
    }


    /// <summary>
    /// The window to move to when navigating <paramref name="direction"/> from
    /// wherever the camera currently is, or null if there is nothing that way.
    ///
    /// Works off real window positions rather than grid indices, so it behaves
    /// sensibly on a hand-arranged canvas and reduces to exact cell stepping once
    /// <see cref="GridArranger"/> has laid things out.
    /// </summary>
    public static IntPtr? FindNeighbour(Canvas canvas, IScreens screens, NavDirection direction)
    {
        NavTarget? target = FindNextTarget(canvas, screens, direction);
        return target is { IsAnchor: false } window ? window.HWnd : null;
    }

    public static NavTarget? FindNextTarget(
        Canvas canvas,
        IScreens screens,
        NavDirection direction,
        TrackedWindowMetadata? metadata = null,
        IEnumerable<CanvasAnchor>? anchors = null)
    {
        var view = screens.PrimaryWorkingArea;
        var (vx, vy, vw, vh) = canvas.GetViewport(view.Width, view.Height);
        var origin = new NavTarget(IntPtr.Zero, null, vx, vy, vw, vh, false);
        var targets = new List<NavTarget>(canvas.Windows.Count);
        foreach (var (hWnd, rect) in canvas.Windows)
        {
            targets.Add(new NavTarget(
                hWnd, null, rect.X, rect.Y, rect.W, rect.H, false,
                rect.State == WindowState.Minimized,
                rect.PinnedToScreen,
                metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None,
                metadata?.IsExcludedFromNavigation(hWnd) ?? false,
                rect.ZOrder));
        }

        if (anchors is not null)
        {
            foreach (var anchor in anchors)
                targets.Add(new NavTarget(IntPtr.Zero, anchor.Id, anchor.X, anchor.Y, 0, 0, true));
        }

        return FindNextInDirection(origin, targets, direction);
    }

    public static NavTarget? FindNextInDirection(
        NavTarget origin, IEnumerable<NavTarget> targets, NavDirection direction)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var forward = new List<(NavTarget Target, double Main, double Perpendicular)>();

        foreach (NavTarget target in targets)
        {
            if (target.IsMinimized || target.PinnedToScreen ||
                target.WidgetMode != WidgetMode.None || target.ExcludedFromNavigation ||
                !HasFiniteGeometry(target) || IsSameTarget(origin, target))
                continue;

            var (main, perpendicular) = DirectionalVector(origin, target, direction);
            if (main > SameCellEpsilon)
                forward.Add((target, main, Math.Abs(perpendicular)));
        }

        var cone = forward.FindAll(candidate => candidate.Perpendicular <= candidate.Main * 1.5);
        IReadOnlyList<(NavTarget Target, double Main, double Perpendicular)> candidates =
            cone.Count != 0 ? cone : forward;

        NavTarget? best = null;
        double bestScore = double.MaxValue;
        long bestZOrder = long.MinValue;
        foreach (var candidate in candidates)
        {
            double score = candidate.Main + candidate.Perpendicular * PerpendicularPenalty;
            if (score > bestScore || (score == bestScore && candidate.Target.ZOrder <= bestZOrder))
                continue;
            best = candidate.Target;
            bestScore = score;
            bestZOrder = candidate.Target.ZOrder;
        }
        return best;
    }

    private static bool IsSameTarget(NavTarget origin, NavTarget target)
    {
        if (origin.IsAnchor != target.IsAnchor) return false;
        if (target.IsAnchor)
            return !string.IsNullOrEmpty(origin.AnchorId) && origin.AnchorId == target.AnchorId;
        return origin.HWnd != IntPtr.Zero && origin.HWnd == target.HWnd;
    }

    private static bool HasFiniteGeometry(NavTarget target) =>
        double.IsFinite(target.X) && double.IsFinite(target.Y) &&
        double.IsFinite(target.W) && double.IsFinite(target.H) &&
        target.W >= 0 && target.H >= 0;

    private static (double Main, double Perpendicular) DirectionalVector(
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
