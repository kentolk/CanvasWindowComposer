using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Step 26's auto-suspend consumer: a once-a-minute UI timer feeds
/// <see cref="AutoSuspendPolicy"/> the facts (foreground, off-screen
/// projection, audio, pinned/Fixed-widget, rule exclusion) and hands the
/// returned windows to <see cref="SuspendService.SuspendWindow"/> — the
/// polite WM_CLOSE with a PNG snapshot and a session entry, so a suspended
/// window always comes back through its ghost card or the fuzzy launcher.
///
/// The sweep is driven by the AutoSuspendIdleMinutes flag: 0 (the default)
/// stops the timer and the policy never fires, so an idle desktop pays
/// nothing. A denied polite close (elevated target behind UIPI) is logged
/// once per window and skipped.
/// </summary>
internal sealed class AutoSuspendService : IDisposable
{
    /// <summary>Spec cadence: the idle check runs once a minute.</summary>
    private const int TickIntervalMs = 60_000;

    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly IScreens _screens;
    private readonly IAppConfig _config;
    private readonly SuspendService _suspend;
    private readonly IClock _clock;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly WindowRulesStore? _rules;
    private readonly IAudioActivityProvider? _audio;
    private readonly Action<string>? _log;

    private readonly Timer _timer;
    private readonly AutoSuspendPolicy _policy = new();
    private readonly HashSet<IntPtr> _denialLogged = new();
    private bool _disposed;

    public AutoSuspendService(Canvas canvas, IWindowApi api, IScreens screens,
        IAppConfig config, SuspendService suspend, IClock? clock = null,
        TrackedWindowMetadata? metadata = null, WindowRulesStore? rules = null,
        IAudioActivityProvider? audio = null, Action<string>? log = null)
    {
        _canvas = canvas;
        _api = api;
        _screens = screens;
        _config = config;
        _suspend = suspend;
        _clock = clock ?? SystemClock.Instance;
        _metadata = metadata;
        _rules = rules;
        _audio = audio;
        _log = log;

        _timer = new Timer { Interval = TickIntervalMs };
        _timer.Tick += OnTimerTick;

        config.Changed += OnConfigChanged;
        ApplyConfig();
    }

    public bool IsTimerRunning => _timer.Enabled;

    /// <summary>Start or stop the minute timer with the flag (config hot reload).</summary>
    public void ApplyConfig()
    {
        if (_disposed) return;

        bool shouldRun = _config.AutoSuspendIdleMinutes > 0;
        if (shouldRun && !_timer.Enabled) _timer.Start();
        else if (!shouldRun && _timer.Enabled) _timer.Stop();
    }

    /// <summary>One evaluation pass. Driven by the timer and directly by tests.</summary>
    public void Tick()
    {
        if (_disposed || _config.AutoSuspendIdleMinutes <= 0) return;

        IntPtr foreground = _api.GetForegroundWindow();
        var facts = new List<AutoSuspendWindowFact>();
        var processInfo = new Dictionary<uint, (string Name, string Exe)>();

        // Audio protection (step 17): a process that sounds right now is
        // never suspended. No provider wired = "no audio information".
        IReadOnlySet<uint>? audioPids = _audio is null
            ? null
            : new HashSet<uint>(_audio.GetActiveAudioPids(_config.AudioPeakThreshold));

        // Detached snapshot — same reasoning as EcoQosService.Tick: the loop
        // does per-window P/Invoke, and a concurrent canvas mutation used to
        // kill the live enumeration mid-pass.
        KeyValuePair<IntPtr, WorldRect>[]? snapshot = _canvas.SnapshotWindows();
        if (snapshot == null) return;

        foreach (KeyValuePair<IntPtr, WorldRect> entry in snapshot)
        {
            IntPtr hWnd = entry.Key;
            uint pid = _api.GetWindowProcessId(hWnd);
            if (pid == 0) continue;

            if (!processInfo.TryGetValue(pid, out var info))
            {
                info = _api.GetProcessInfo(pid);
                processInfo[pid] = info;
            }

            facts.Add(new AutoSuspendWindowFact(
                hWnd,
                Focused: foreground == hWnd,
                OffScreen: IsOffScreen(_canvas.WorldToScreen(entry.Value)),
                Audible: audioPids is not null && audioPids.Contains(pid),
                PinnedOrWidget: entry.Value.PinnedToScreen ||
                    _metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed,
                RuleExcluded: RuleExcludes(hWnd, info)));
        }

        List<IntPtr> decision = _policy.Evaluate(facts, _clock.TickCount64,
            _config.AutoSuspendIdleMinutes * 60_000L);

        foreach (IntPtr hWnd in decision)
        {
            if (_suspend.SuspendWindow(hWnd)) continue;

            // One log line per window: an elevated target denies every attempt.
            if (_denialLogged.Add(hWnd))
                _log?.Invoke($"auto-suspend: polite close denied for window {hWnd}; skipping");
        }
    }

    private bool IsOffScreen(WindowRect r)
    {
        foreach (ScreenRect bounds in _screens.AllBounds)
        {
            if (r.X < bounds.Right && r.X + r.W > bounds.X &&
                r.Y < bounds.Bottom && r.Y + r.H > bounds.Y)
                return false;
        }
        return true;
    }

    private bool RuleExcludes(IntPtr hWnd, (string Name, string Exe) info)
    {
        if (_rules is null || _rules.Rules.Count == 0) return false;
        WindowRule? effective = WindowRuleMatcher.ResolveEffective(
            _rules.Rules, info.Name, info.Exe, _api.GetWindowTitle(hWnd));
        return effective?.EcoQosExclude == true;
    }

    private void OnTimerTick(object? sender, EventArgs e) => Tick();

    private void OnConfigChanged() => ApplyConfig();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _config.Changed -= OnConfigChanged;
        _timer.Stop();
        _timer.Dispose();
        _policy.Reset();
        _denialLogged.Clear();
    }
}