using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Wires the pure <see cref="AntiOverlapSolver"/> to the live app (step 12):
/// when a window lands on top of others — a drag/resize release, an Alt+M
/// fit or a newly discovered window — the overlapping neighbours are pushed
/// aside along the shortest axis with the configured gap. The push is a
/// one-time soft adjustment after the action completed (never during the
/// movement, so windows do not scatter while a drag is running), it skips
/// pinned/fixed/minimized windows, and the cascade is capped by the solver.
/// One snapshot of the world rects taken before the shift is kept so the
/// last push can be undone.
/// </summary>
internal sealed class AntiOverlapService : IDisposable
{
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IAppConfig _config;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly Func<IntPtr, bool>? _skipWindow;

    private Dictionary<IntPtr, WorldRect>? _lastSnapshot;
    private bool _disposed;

    public AntiOverlapService(
        Canvas canvas, WindowManager wm, IAppConfig config,
        TrackedWindowMetadata? metadata = null,
        Func<IntPtr, bool>? skipWindow = null)
    {
        _canvas = canvas;
        _wm = wm;
        _config = config;
        _metadata = metadata;
        _skipWindow = skipWindow;
        wm.WindowRegistered += OnWindowRegistered;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wm.WindowRegistered -= OnWindowRegistered;
        _lastSnapshot = null;
    }

    /// <summary>True while an undoable push snapshot is kept (tests).</summary>
    public bool CanUndo => _lastSnapshot is not null;

    /// <summary>
    /// A window landed somewhere: resolve its overlap chain. Driven by the
    /// gesture-release and Alt+M events; no-op while the flag is off.
    /// </summary>
    public void NotifyLanded(IntPtr hWnd)
    {
        if (_disposed || !_config.EnableAntiOverlap) return;
        if (!_canvas.HasWindow(hWnd)) return;
        ApplyPushes(hWnd);
    }

    private void OnWindowRegistered(IntPtr hWnd) => NotifyLanded(hWnd);

    /// <summary>
    /// Hands every window back the rect it had before the last push. Windows
    /// that died since are skipped; the snapshot is consumed either way, so
    /// a second call is a no-op until the next push.
    /// </summary>
    public void UndoLastPush()
    {
        var snapshot = _lastSnapshot;
        _lastSnapshot = null;
        if (snapshot is null) return;

        // Save/restore instead of a bare false: a plow push can run while a
        // gesture owns the suspension, and clearing it would let the drag's
        // own LOCATIONCHANGE feedback leak into reconcile mid-drag.
        bool priorSuspend = _wm.SuspendReconcile;
        _wm.SuspendReconcile = true;
        try
        {
            foreach (var (hWnd, rect) in snapshot)
            {
                if (!_canvas.HasWindow(hWnd)) continue;
                _canvas.SetWindow(hWnd, rect.X, rect.Y, rect.W, rect.H);
            }
            foreach (var hWnd in snapshot.Keys)
                if (_canvas.HasWindow(hWnd))
                    _wm.ReprojectWindow(hWnd);
        }
        finally
        {
            _wm.SuspendReconcile = priorSuspend;
        }
    }

    private void ApplyPushes(IntPtr root)
    {
        var candidates = BuildCandidates();
        // The gap is a screen-pixel budget; the solver works in world units,
        // so at any zoom the on-screen clearance stays AntiOverlapGapPx.
        var pushes = AntiOverlapSolver.ComputePushes(
            candidates, root,
            gap: _config.AntiOverlapGapPx / _canvas.Zoom,
            maxCascade: AntiOverlapSolver.MaxCascadeNeighbors);
        if (pushes is null || pushes.Count == 0) return;

        // The single pre-shift snapshot the undo restores — limited to the
        // windows the solver actually moves, so an undo can never clobber an
        // unrelated window the user moved between the push and the undo.
        var snapshot = new Dictionary<IntPtr, WorldRect>();
        foreach (IntPtr hWnd in pushes.Keys)
            if (candidates.TryGetValue(hWnd, out var before))
                snapshot[hWnd] = before;
        _lastSnapshot = snapshot;

        // Save/restore the prior suspension (see UndoLastPush): the live plow
        // hook fires mid-drag, when the gesture already owns SuspendReconcile.
        bool priorSuspend = _wm.SuspendReconcile;
        _wm.SuspendReconcile = true;
        try
        {
            foreach (var (hWnd, rect) in pushes)
            {
                if (!_canvas.HasWindow(hWnd)) continue;
                _canvas.SetWindow(hWnd, rect.X, rect.Y, rect.W, rect.H);
            }
            foreach (IntPtr hWnd in pushes.Keys)
                if (_canvas.HasWindow(hWnd))
                    _wm.ReprojectWindow(hWnd);
        }
        finally
        {
            _wm.SuspendReconcile = priorSuspend;
        }
    }

    /// <summary>
    /// Canvas windows as solver candidates. Fixed widgets are excluded here
    /// (the solver has no metadata); pinned and minimized/maximized windows
    /// stay in and are filtered by the solver's own pushability check. The
    /// optional skip predicate drops windows another service owns outright —
    /// step 13 tab-stack members share one rect by design and must never be
    /// pushed apart.
    /// </summary>
    private Dictionary<IntPtr, WorldRect> BuildCandidates()
    {
        var result = new Dictionary<IntPtr, WorldRect>();
        foreach (var (hWnd, world) in _canvas.Windows)
        {
            if ((_metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None) == WidgetMode.Fixed) continue;
            if (_skipWindow?.Invoke(hWnd) == true) continue;
            result[hWnd] = world;
        }
        return result;
    }
}