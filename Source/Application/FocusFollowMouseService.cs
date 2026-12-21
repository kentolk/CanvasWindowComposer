using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Opt-in focus-follows-mouse (step 9.1, FocusFollowsMouse): a ~40 Hz UI
/// timer hit-tests the cursor against tracked windows and, once the same
/// window has dwelled on it for <see cref="FocusFollowPolicy.DwellMs"/>,
/// brings it to the foreground. The timer only runs while the flag is on, so
/// an idle desktop pays nothing.
///
/// Gating (<see cref="FocusFollowPolicy.Eligible"/>): nothing activates while
/// the overview is open (the desktop is hidden), for Fixed widgets, or for
/// windows a rule explicitly passes the mouse to. Pan/zoom commits reset the
/// dwell so the window under the cursor is rechecked from scratch once the
/// camera settles.
/// </summary>
internal sealed class FocusFollowMouseService : IDisposable
{
    private const int TickIntervalMs = 25;

    private readonly Canvas _canvas;
    private readonly IWindowApi _win32;
    private readonly IAppConfig _config;
    private readonly IClock _clock;
    private readonly Func<bool> _overviewHidden;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly WindowRulesStore? _rules;
    private readonly Func<IntPtr, bool> _activate;
    private readonly Func<(int X, int Y)> _readCursor;
    private readonly Timer _timer;
    private readonly FocusDwellTracker _tracker = new();
    private bool _disposed;

    public FocusFollowMouseService(
        Canvas canvas,
        IWindowApi win32,
        IAppConfig config,
        IClock clock,
        Func<bool> overviewHidden,
        TrackedWindowMetadata? metadata = null,
        WindowRulesStore? rules = null,
        Func<IntPtr, bool>? activate = null,
        Func<(int X, int Y)>? readCursor = null)
    {
        _canvas = canvas;
        _win32 = win32;
        _config = config;
        _clock = clock ?? SystemClock.Instance;
        _overviewHidden = overviewHidden;
        _metadata = metadata;
        _rules = rules;
        _activate = activate ?? ActivateForeground;
        _readCursor = readCursor ?? ReadScreenCursor;

        _timer = new Timer { Interval = TickIntervalMs };
        _timer.Tick += OnTimerTick;

        config.Changed += OnConfigChanged;
        canvas.Committed += OnCanvasCommitted;

        ApplyConfig();
    }

    public bool IsTimerRunning => _timer.Enabled;

    /// <summary>Re-read the flag and start/stop the timer accordingly.</summary>
    public void ApplyConfig()
    {
        bool shouldRun = _config.FocusFollowsMouse;
        if (shouldRun && !_timer.Enabled)
            _timer.Start();
        else if (!shouldRun && _timer.Enabled)
        {
            _timer.Stop();
            _tracker.Reset();
        }
    }

    /// <summary>Advances the dwell by one tick. Also driven directly by tests.</summary>
    public void Tick()
    {
        if (!_config.FocusFollowsMouse || !_overviewHidden())
        {
            _tracker.Reset();
            return;
        }

        IntPtr candidate = FindWindowUnderCursor();
        if (candidate == IntPtr.Zero || _win32.GetForegroundWindow() == candidate || !IsEligible(candidate))
        {
            _tracker.Reset();
            return;
        }

        if (_tracker.Update(candidate, _clock.TickCount64))
        {
            _activate(candidate);
            _tracker.Reset();
        }
    }

    private IntPtr FindWindowUnderCursor()
    {
        var (cx, cy) = _readCursor();
        // Detached snapshot — the per-window rect queries are P/Invoke, and a
        // concurrent canvas mutation must not kill this enumeration.
        KeyValuePair<IntPtr, WorldRect>[]? snapshot = _canvas.SnapshotWindows();
        if (snapshot == null) return IntPtr.Zero;

        foreach (KeyValuePair<IntPtr, WorldRect> entry in snapshot)
        {
            IntPtr hWnd = entry.Key;
            if (!_win32.IsWindowVisible(hWnd)) continue;

            var (x, y, w, h) = _win32.GetWindowRect(hWnd);
            if (cx >= x && cx < x + w && cy >= y && cy < y + h)
                return hWnd;
        }
        return IntPtr.Zero;
    }

    private bool IsEligible(IntPtr hWnd)
    {
        if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) return false;
        return !HasPassMouseRule(hWnd);
    }

    /// <summary>
    /// "Respect pass_mouse": a rule that explicitly passes the mouse through
    /// (PassMouse == true) is the user's declaration to leave the window
    /// alone — it never steals focus on hover. Unruled windows are eligible.
    /// </summary>
    private bool HasPassMouseRule(IntPtr hWnd)
    {
        if (_rules is null || _rules.Rules.Count == 0) return false;

        uint pid = _win32.GetWindowProcessId(hWnd);
        var (procName, exe) = _win32.GetProcessInfo(pid);
        string title = _win32.GetWindowTitle(hWnd);
        var effective = WindowRuleMatcher.ResolveEffective(_rules.Rules, procName, exe, title);
        return effective?.PassMouse == true;
    }

    private void OnTimerTick(object? sender, EventArgs e) => Tick();

    private void OnConfigChanged() => ApplyConfig();

    /// <summary>Pan/zoom settled: drop the dwell so the cursor is rechecked fresh.</summary>
    private void OnCanvasCommitted() => _tracker.Reset();

    private static bool ActivateForeground(IntPtr hWnd) =>
        PInvoke.SetForegroundWindow((HWND)hWnd);

    private static (int X, int Y) ReadScreenCursor()
    {
        PInvoke.GetCursorPos(out var point);
        return (point.X, point.Y);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _config.Changed -= OnConfigChanged;
        _canvas.Committed -= OnCanvasCommitted;
        _timer.Stop();
        _timer.Dispose();
    }
}