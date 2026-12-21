using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Step 20's EcoQoS consumer: a 1 Hz UI timer groups the tracked windows by
/// process, feeds <see cref="EcoQosPolicy"/> the facts (off-screen projection,
/// foreground, pinned/Fixed-widget, rule exclusion) and applies the returned
/// actions through <see cref="IProcessThrottleApi"/>. The timer only runs
/// while EnableEcoQos is on, so an idle desktop pays nothing.
///
/// Safety: every throttled process is restored the moment any protection
/// applies again (window back on-screen, focus, rule change), when the flag
/// is toggled off, and unconditionally in Dispose() — a throttled process
/// must never outlive the app that throttled it. A denied call (elevated
/// target) is logged once per pid and skipped.
/// </summary>
internal sealed class EcoQosService : IDisposable
{
    /// <summary>
    /// Poll cadence. The throttle delay is seconds, so 1 Hz is plenty and
    /// keeps the off-screen math off the hot path.
    /// </summary>
    private const int TickIntervalMs = 1000;

    private readonly Canvas _canvas;
    private readonly IWindowApi _win32;
    private readonly IScreens _screens;
    private readonly IAppConfig _config;
    private readonly IClock _clock;
    private readonly IProcessThrottleApi _throttle;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly WindowRulesStore? _rules;
    private readonly IAudioActivityProvider? _audio;
    private readonly Func<IntPtr, bool>? _isShaded;

    // WS_MINIMIZE: a minimized window is hidden by design, like a shade park.
    private const int WS_MINIMIZE = 0x20000000;

    private readonly Timer _timer;
    private readonly EcoQosPolicy _policy;
    private readonly Dictionary<uint, uint> _savedPriority = new();
    private readonly HashSet<uint> _denialLogged = new();
    private bool _disposed;

    public EcoQosService(
        Canvas canvas,
        IWindowApi win32,
        IScreens screens,
        IAppConfig config,
        IProcessThrottleApi throttle,
        IClock? clock = null,
        TrackedWindowMetadata? metadata = null,
        WindowRulesStore? rules = null,
        IAudioActivityProvider? audio = null,
        Func<IntPtr, bool>? isShaded = null)
    {
        _canvas = canvas;
        _win32 = win32;
        _screens = screens;
        _config = config;
        _throttle = throttle;
        _clock = clock ?? SystemClock.Instance;
        _metadata = metadata;
        _rules = rules;
        _audio = audio;
        _isShaded = isShaded;

        _policy = new EcoQosPolicy((uint)Environment.ProcessId,
            whitelist: ParseWhitelist(config.EcoQosExcludeProcesses));

        _timer = new Timer { Interval = TickIntervalMs };
        _timer.Tick += OnTimerTick;

        config.Changed += OnConfigChanged;
        ApplyConfig();
    }

    public bool Enabled => _config.EnableEcoQos;

    public bool IsTimerRunning => _timer.Enabled;

    public IReadOnlyCollection<uint> ThrottledPids => _policy.ThrottledPids;

    /// <summary>Off-screen grace period in seconds (config-driven).</summary>
    public int DelaySec => _config.EcoQosDelaySec;

    /// <summary>Whether throttling also drops the priority class (config-driven).</summary>
    public bool LowerPriority => _config.EcoQosLowerPriority;

    /// <summary>Re-read the flag/whitelist and start or stop the timer accordingly.</summary>
    public void ApplyConfig()
    {
        if (_disposed) return;

        _policy.SetWhitelist(ParseWhitelist(_config.EcoQosExcludeProcesses));

        bool shouldRun = _config.EnableEcoQos;
        if (shouldRun && !_timer.Enabled)
        {
            _timer.Start();
        }
        else if (!shouldRun && _timer.Enabled)
        {
            _timer.Stop();
            RestoreAll();
        }

        if (!_config.EcoQosLowerPriority)
            RestorePriorities();
    }

    /// <summary>
    /// Flip the flag (persisted through the config) and re-apply — the tray
    /// toggle, the launcher command and IPC eco.toggle all funnel here.
    /// </summary>
    public bool ToggleEnabled()
    {
        bool next = !_config.EnableEcoQos;
        SetEnabled(next);
        return next;
    }

    /// <summary>
    /// Sets the flag (persisted through the config) and re-applies. The
    /// automation "eco-qos" action funnels through here (step 23); Toggle
    /// keeps the tray/launcher/IPC behaviour.
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        if (_disposed || _config.EnableEcoQos == enabled) return;
        _config.SetEnableEcoQos(enabled);
        ApplyConfig();
    }

    /// <summary>One evaluation pass. Driven by the timer and directly by tests.</summary>
    public void Tick()
    {
        if (_disposed || !_config.EnableEcoQos) return;

        IntPtr foreground = _win32.GetForegroundWindow();
        var facts = new List<EcoQosWindowFact>();
        var processInfo = new Dictionary<uint, (string Name, string Exe)>();

        // The loop below does per-window P/Invoke (process info, window text):
        // seconds on a hung target. Enumerating the live dictionary that long
        // once died with "Collection was modified" when a window was
        // registered or removed mid-loop — evaluate a detached snapshot.
        KeyValuePair<IntPtr, WorldRect>[]? snapshot = _canvas.SnapshotWindows();
        if (snapshot == null) return;

        foreach (KeyValuePair<IntPtr, WorldRect> entry in snapshot)
        {
            IntPtr hWnd = entry.Key;
            uint pid = _win32.GetWindowProcessId(hWnd);
            if (pid == 0) continue;

            if (!processInfo.TryGetValue(pid, out var info))
            {
                info = _win32.GetProcessInfo(pid);
                processInfo[pid] = info;
            }

            bool pinnedOrWidget = entry.Value.PinnedToScreen ||
                _metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed;

            // Hidden by design: shade-parked or minimized. Those throttle on
            // the first evaluation instead of waiting out the off-screen grace.
            bool hidden = (_isShaded?.Invoke(hWnd) ?? false) ||
                (_win32.GetWindowStyle(hWnd) & WS_MINIMIZE) != 0;

            facts.Add(new EcoQosWindowFact(
                pid,
                OffScreen: IsOffScreen(_canvas.WorldToScreen(entry.Value)),
                Foreground: foreground == hWnd,
                PinnedOrWidget: pinnedOrWidget,
                RuleExcluded: RuleExcludes(hWnd, info),
                ProcessName: info.Name,
                Hidden: hidden));
        }

        // Audio protection (step 17): a process that sounds right now is
        // never throttled, even when every window is off-screen. Null when no
        // provider is wired tells the policy "no audio information".
        IReadOnlySet<uint>? audioPids = null;
        if (_audio != null && facts.Count > 0)
            audioPids = new HashSet<uint>(_audio.GetActiveAudioPids(_config.AudioPeakThreshold));

        EcoQosDecision decision = _policy.Evaluate(facts, audioPids,
            _clock.TickCount64, _config.EcoQosDelaySec * 1000L);

        foreach (uint pid in decision.Throttle)
            ApplyThrottle(pid);
        foreach (uint pid in decision.Restore)
            ApplyRestore(pid);
    }

    /// <summary>
    /// Un-throttle everything and restore every saved priority class, with no
    /// exclusions — the guaranteed-clean paths (flag off, Dispose).
    /// </summary>
    public void RestoreAll()
    {
        foreach (uint pid in _policy.ThrottledPids.ToArray())
            ApplyRestore(pid);
        RestorePriorities();
        _policy.Reset();
        _denialLogged.Clear();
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
            _rules.Rules, info.Name, info.Exe, _win32.GetWindowTitle(hWnd));
        return effective?.EcoQosExclude == true;
    }

    private void ApplyThrottle(uint pid)
    {
        if (!_throttle.TrySetEcoQos(pid, true))
        {
            // One log line per pid: an elevated target denies every attempt.
            if (_denialLogged.Add(pid))
                TrayApp.Log($"EcoQoS: throttle denied for pid {pid}; skipping");
            return;
        }
        TrayApp.Log($"EcoQoS: throttled pid {pid}");

        if (_config.EcoQosLowerPriority)
        {
            uint original = _throttle.GetPriorityClass(pid);
            if (original != 0 && !_savedPriority.ContainsKey(pid))
            {
                _savedPriority[pid] = original;
                _throttle.SetPriorityClass(pid, Win32ProcessThrottleApi.BelowNormalPriority);
            }
        }
    }

    private void ApplyRestore(uint pid)
    {
        if (_policy.IsThrottled(pid))
            TrayApp.Log($"EcoQoS: restored pid {pid}");
        _throttle.TrySetEcoQos(pid, false);
        _denialLogged.Remove(pid);
        if (_savedPriority.TryGetValue(pid, out uint original))
        {
            _savedPriority.Remove(pid);
            _throttle.SetPriorityClass(pid, original);
        }
    }

    private void RestorePriorities()
    {
        foreach (uint pid in _savedPriority.Keys.ToArray())
        {
            uint original = _savedPriority[pid];
            _savedPriority.Remove(pid);
            _throttle.SetPriorityClass(pid, original);
        }
    }

    internal static IEnumerable<string> ParseWhitelist(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<string>();
        var names = new List<string>();
        foreach (string part in value.Split(','))
        {
            string trimmed = part.Trim();
            if (trimmed.Length > 0) names.Add(trimmed);
        }
        return names;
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
        RestoreAll();
    }
}