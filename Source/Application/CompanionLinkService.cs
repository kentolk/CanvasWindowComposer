using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Step 26's companion links: a window rule may name a companion process
/// ('companionProcess') and, optionally, an executable ('companionExe').
/// When a window matching such a rule is registered, the service pulls the
/// already-tracked companion window next to it — an adjacent slot with the
/// solver's DefaultGapPx (5px) separation via <see cref="WindowPlacementSolver.PlaceAuto"/>,
/// never moving the main window — or launches the exe and places the window
/// it produces the same way once it registers.
///
/// Pinned windows and fixed widgets are never moved: they are screen
/// furniture. Placement runs on registration events, so a companion's own
/// geometry rules (applied by WindowManager after the event) still win.
/// </summary>
internal sealed class CompanionLinkService : IDisposable
{
    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly WindowManager _wm;
    private readonly IInputRouter _input;
    private readonly WindowRulesStore? _rules;
    private readonly IProcessLauncher? _launcher;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly Action<string>? _log;

    /// <summary>Main window handle → companion process pattern awaiting launch.</summary>
    private readonly Dictionary<IntPtr, string> _pendingCompanions = new();

    private bool _disposed;

    public CompanionLinkService(Canvas canvas, IWindowApi api, WindowManager wm,
        IInputRouter input, WindowRulesStore? rules = null,
        IProcessLauncher? launcher = null, TrackedWindowMetadata? metadata = null,
        Action<string>? log = null)
    {
        _canvas = canvas;
        _api = api;
        _wm = wm;
        _input = input;
        _rules = rules;
        _launcher = launcher;
        _metadata = metadata;
        _log = log;

        wm.WindowRegistered += OnWindowRegistered;
        input.WindowDestroyed += OnWindowDestroyed;
    }

    /// <summary>Test/inspection hook: launches handed out but not yet landed.</summary>
    public int PendingCount => _pendingCompanions.Count;

    private void OnWindowRegistered(IntPtr hWnd)
    {
        if (_disposed) return;

        // A window that answers a pending companion launch lands next to the
        // main window that requested it.
        if (TryConsumePending(hWnd)) return;

        var directive = ResolveDirective(hWnd);
        if (directive is null) return;

        EnsureCompanion(hWnd, directive.Value.Process, directive.Value.Exe);
    }

    private void OnWindowDestroyed(IntPtr hWnd)
    {
        // The requesting main window is gone: its pending launch, if any, is
        // meaningless.
        _pendingCompanions.Remove(hWnd);
    }

    /// <summary>
    /// Resolves the companion directive of a freshly registered window from
    /// the effective window rule. Null when no rule with a non-blank
    /// 'companionProcess' matches.
    /// </summary>
    private (string Process, string? Exe)? ResolveDirective(IntPtr hWnd)
    {
        if (_rules is null || _rules.Rules.Count == 0) return null;

        uint pid = _api.GetWindowProcessId(hWnd);
        if (pid == 0) return null;

        var (procName, exe) = _api.GetProcessInfo(pid);
        string title = _api.GetWindowTitle(hWnd);
        WindowRule? effective = WindowRuleMatcher.ResolveEffective(
            _rules.Rules, procName, exe, title);

        if (effective?.CompanionProcess is null) return null;
        if (string.IsNullOrWhiteSpace(effective.CompanionProcess)) return null;

        return (effective.CompanionProcess, effective.CompanionExe);
    }

    private void EnsureCompanion(IntPtr mainHWnd, string pattern, string? exe)
    {
        IntPtr companion = FindCompanionWindow(mainHWnd, pattern);
        if (companion != IntPtr.Zero)
        {
            PlaceCompanionNextTo(mainHWnd, companion);
            return;
        }

        if (_launcher is null || string.IsNullOrWhiteSpace(exe)) return;

        uint? newPid = _launcher.Launch(exe!);
        if (newPid is null)
        {
            _log?.Invoke($"companion: launch failed '{exe}'");
            return;
        }

        _pendingCompanions[mainHWnd] = pattern;
    }

    /// <summary>
    /// First tracked window whose process name matches the companion
    /// pattern (window-rule wildcard semantics), excluding the main window
    /// itself and screen furniture.
    /// </summary>
    private IntPtr FindCompanionWindow(IntPtr mainHWnd, string pattern)
    {
        foreach (KeyValuePair<IntPtr, WorldRect> entry in _canvas.Windows)
        {
            IntPtr hWnd = entry.Key;
            if (hWnd == mainHWnd) continue;
            if (entry.Value.PinnedToScreen) continue;
            if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) continue;

            uint pid = _api.GetWindowProcessId(hWnd);
            if (pid == 0) continue;
            var (procName, _) = _api.GetProcessInfo(pid);

            if (WindowRuleMatcher.MatchPattern(pattern, procName))
                return hWnd;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// True when the freshly registered window answers a pending launch and
    /// was placed next to the main window that requested it.
    /// </summary>
    private bool TryConsumePending(IntPtr hWnd)
    {
        if (_pendingCompanions.Count == 0) return false;

        uint pid = _api.GetWindowProcessId(hWnd);
        if (pid == 0) return false;
        var (procName, _) = _api.GetProcessInfo(pid);

        foreach (KeyValuePair<IntPtr, string> pending in _pendingCompanions.ToArray())
        {
            // A main window that disappeared never lands its companion.
            if (!_canvas.Windows.ContainsKey(pending.Key))
            {
                _pendingCompanions.Remove(pending.Key);
                continue;
            }

            if (!WindowRuleMatcher.MatchPattern(pending.Value, procName))
                continue;

            _pendingCompanions.Remove(pending.Key);
            PlaceCompanionNextTo(pending.Key, hWnd);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Moves the companion window to the nearest free slot around the main
    /// window on the main window's monitor, separated by DefaultGapPx. The
    /// main window itself is only ever an obstacle in 'occupied' — it never
    /// moves. World-space placement, so a panned camera stays correct.
    /// </summary>
    private void PlaceCompanionNextTo(IntPtr mainHWnd, IntPtr companionHWnd)
    {
        if (companionHWnd == mainHWnd) return;
        if (!_canvas.Windows.TryGetValue(companionHWnd, out var compWorld)) return;
        if (compWorld.PinnedToScreen) return;
        if (_metadata?.GetWidgetMode(companionHWnd) == WidgetMode.Fixed) return;
        if (!_canvas.Windows.TryGetValue(mainHWnd, out var mainWorld)) return;

        var screens = _api.GetScreenWorkingAreas();
        if (screens.Count == 0) return;

        // The monitor the main window sits on, in screen space; off-screen
        // windows fall back to the first working area.
        var (cx, cy) = _canvas.WorldToScreen(mainWorld.X + mainWorld.W / 2, mainWorld.Y + mainWorld.H / 2);
        int monitorIdx = WindowPlacementSolver.FindMonitorContaining(screens, cx, cy);
        if (monitorIdx < 0) monitorIdx = 0;
        var (mx, my, mw, mh) = screens[monitorIdx];

        // The solver works in integers: the monitor rectangle and every
        // world rect are rounded to whole pixels first.
        var (monWX, monWY) = _canvas.ScreenToWorld(mx, my);
        var (monWW, monWH) = _canvas.ScreenToWorldSize(mw, mh);
        var monitorWorld = ((int)Math.Round(monWX), (int)Math.Round(monWY),
            (int)Math.Round(monWW), (int)Math.Round(monWH));

        var companionRect = new WindowRect((int)Math.Round(compWorld.X), (int)Math.Round(compWorld.Y),
            (int)Math.Round(compWorld.W), (int)Math.Round(compWorld.H));

        var occupied = new List<WindowRect>();
        foreach (KeyValuePair<IntPtr, WorldRect> entry in _canvas.Windows)
        {
            if (entry.Key == companionHWnd) continue;
            occupied.Add(new WindowRect((int)Math.Round(entry.Value.X), (int)Math.Round(entry.Value.Y),
                (int)Math.Round(entry.Value.W), (int)Math.Round(entry.Value.H)));
        }

        WindowRect placed = WindowPlacementSolver.PlaceAuto(companionRect, monitorWorld, occupied);
        if (placed.X == companionRect.X && placed.Y == companionRect.Y &&
            placed.W == companionRect.W && placed.H == companionRect.H)
            return;

        _wm.SuspendReconcile = true;
        try
        {
            _canvas.SetWindow(companionHWnd, placed.X, placed.Y, placed.W, placed.H);
        }
        finally
        {
            _wm.ApplyLayout(only: companionHWnd);
            _wm.SuspendReconcile = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _wm.WindowRegistered -= OnWindowRegistered;
        _input.WindowDestroyed -= OnWindowDestroyed;
        _pendingCompanions.Clear();
    }
}