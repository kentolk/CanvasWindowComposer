using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Wires the pure <see cref="AutomationEngine"/> to the live app (step 23):
/// subscribes to window/desktop/audio events, polls for fullscreen coverage
/// and user idle, hot-reloads automation_rules.json through a
/// FileSystemWatcher with the same trailing-edge debounce AppConfig uses,
/// and executes the rule actions (workspace/monitor moves, bookmark/scene
/// jumps, EcoQoS, temporary UnfocusedOpacity override, edge-pan pause,
/// app launch/suspend, internal commands).
/// </summary>
internal sealed class AutomationService : IDisposable
{
    private const int FullscreenPollMs = 1000;
    private const int IdlePollMs = 5000;
    private const int ReloadDebounceMs = 200;

    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly WindowManager _wm;
    private readonly IInputRouter _input;
    private readonly IVirtualDesktops? _virtualDesktops;
    private readonly IScreens _screens;
    private readonly IAppConfig _config;
    private readonly WorkspaceManager _workspaces;
    private readonly SceneService _scenes;
    private readonly SuspendService _suspend;
    private readonly EcoQosService _eco;
    private readonly EdgePanService _edgePan;
    private readonly FocusPulseService? _focusPulse;
    private readonly IProcessLauncher _launcher;
    private readonly AudioHighlightService? _audio;
    private readonly AutomationRulesStore _store;
    private readonly AutomationEngine _engine = new();
    private readonly IClock _clock;
    private readonly Func<long> _readIdleMs;
    private readonly Action<string?>? _command;
    private readonly Action<string>? _log;
    private readonly System.Threading.SynchronizationContext? _syncContext;

    private readonly Timer _fullscreenTimer;
    private readonly Timer _idleTimer;
    private readonly FileSystemWatcher _watcher;
    private readonly System.Threading.Timer _reloadTimer;

    private HashSet<IntPtr> _fullscreen = new();
    private readonly HashSet<string> _idleFired = new(StringComparer.Ordinal);
    private HashSet<IntPtr> _lastAudioHighlights = new();

    private double? _savedOpacity;
    private bool _effectsPaused;
    private bool _disposed;

    public AutomationService(
        Canvas canvas, IWindowApi api, WindowManager wm, IInputRouter input,
        IScreens screens, IAppConfig config, WorkspaceManager workspaces,
        SceneService scenes, SuspendService suspend, EcoQosService eco,
        EdgePanService edgePan, IProcessLauncher launcher,
        IVirtualDesktops? virtualDesktops = null,
        AudioHighlightService? audio = null,
        AutomationRulesStore? rules = null,
        IClock? clock = null,
        Func<long>? idleMsReader = null,
        Action<string?>? command = null,
        Action<string>? log = null,
        FocusPulseService? focusPulse = null)
    {
        _canvas = canvas;
        _api = api;
        _wm = wm;
        _input = input;
        _virtualDesktops = virtualDesktops;
        _screens = screens;
        _config = config;
        _workspaces = workspaces;
        _scenes = scenes;
        _suspend = suspend;
        _eco = eco;
        _edgePan = edgePan;
        _focusPulse = focusPulse;
        _launcher = launcher;
        _audio = audio;
        _store = rules ?? new AutomationRulesStore();
        _clock = clock ?? SystemClock.Instance;
        _readIdleMs = idleMsReader ?? ReadIdleMs;
        _command = command;
        _log = log;
        _syncContext = System.Threading.SynchronizationContext.Current;

        _fullscreenTimer = new Timer { Interval = FullscreenPollMs };
        _fullscreenTimer.Tick += (_, _) => PollFullscreen();
        _idleTimer = new Timer { Interval = IdlePollMs };
        _idleTimer.Tick += (_, _) => PollIdle();

        _wm.WindowRegistered += OnWindowRegistered;
        _input.WindowFocused += OnWindowFocused;
        _input.WindowDestroyed += OnWindowDestroyed;
        if (_virtualDesktops is not null)
            _virtualDesktops.DesktopChanged += OnDesktopChanged;
        if (_audio is not null)
        {
            _lastAudioHighlights = new HashSet<IntPtr>(_audio.HighlightedWindows);
            _audio.HighlightChanged += OnAudioHighlightChanged;
        }

        string dir = Path.GetDirectoryName(_store.FilePath) ?? ".";
        Directory.CreateDirectory(dir);
        _reloadTimer = new System.Threading.Timer(
            _ => OnRulesFileChanged(), null,
            System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);
        _watcher = new FileSystemWatcher(dir, Path.GetFileName(_store.FilePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += OnRulesFileEvent;
        _watcher.Created += OnRulesFileEvent;

        Reload();
    }

    /// <summary>
    /// Re-reads automation_rules.json and re-points the engine at it. Driven
    /// by the watcher debounce, the IPC 'rules.reload' command and tests.
    /// </summary>
    public void Reload()
    {
        if (_disposed) return;
        _store.Load();
        _engine.SetRules(_store.Rules);
        _idleFired.Clear();
        ReevaluateTimers();
    }

    /// <summary>Number of rules the engine currently holds (test visibility).</summary>
    public int RuleCount => _engine.Rules.Count;

    /// <summary>True while a pause-effects episode holds the edge pan (tests).</summary>
    public bool IsEffectsPaused => _effectsPaused;

    // ==================== event sources ====================

    private void OnWindowRegistered(IntPtr hWnd) =>
        Raise(AutomationTrigger.WindowRegistered, Describe(hWnd));

    private void OnWindowFocused(IntPtr hWnd) =>
        Raise(AutomationTrigger.WindowFocused, Describe(hWnd));

    private void OnWindowDestroyed(IntPtr hWnd)
    {
        // Best effort: the handle is already gone, so process/title may not
        // resolve. Rules keyed on those conditions simply do not match.
        Raise(AutomationTrigger.WindowDestroyed, Describe(hWnd));
    }

    private void OnDesktopChanged(Guid desktopId) =>
        Raise(AutomationTrigger.DesktopSwitched, default);

    private void OnAudioHighlightChanged()
    {
        if (_audio is null) return;

        var current = _audio.HighlightedWindows;
        var started = current.Where(h => !_lastAudioHighlights.Contains(h)).ToList();
        var stopped = _lastAudioHighlights.Where(h => !current.Contains(h)).ToList();
        _lastAudioHighlights = new HashSet<IntPtr>(current);

        // The audio trigger rides the highlight service, so it only sees
        // activity while EnableAudioHighlight is on.
        foreach (IntPtr hWnd in started)
            Raise(AutomationTrigger.AudioStarted, Describe(hWnd));
        foreach (IntPtr hWnd in stopped)
            Raise(AutomationTrigger.AudioStopped, Describe(hWnd));
    }

    // ==================== polling sources ====================

    /// <summary>
    /// Fullscreen detection (no such detection existed before step 23): every
    /// second, each tracked window's real screen rect is checked against the
    /// monitor bounds. A window covering a whole monitor counts — maximized
    /// windows stop at the working area and therefore do NOT trip it. The
    /// transitions fire FullscreenEntered/FullscreenExited with the window
    /// context; the rule side decides what game mode does with them (the
    /// spec's "restore after exiting fullscreen" is a resume-effects rule).
    /// </summary>
    // Internal so tests drive the poll directly instead of waiting on timers.
    internal void PollFullscreen()
    {
        if (_disposed) return;
        var monitors = _screens.AllBounds;
        if (monitors.Count == 0) return;

        var nowFullscreen = new HashSet<IntPtr>();
        foreach (var (hWnd, world) in _canvas.Windows.ToArray())
        {
            if (world.PinnedToScreen) continue;
            var (x, y, w, h) = _api.GetWindowRect(hWnd);
            if (w <= 0 || h <= 0) continue;
            if (CoversAnyMonitor(x, y, w, h, monitors)) nowFullscreen.Add(hWnd);
        }

        foreach (IntPtr hWnd in nowFullscreen.Except(_fullscreen))
            Raise(AutomationTrigger.FullscreenEntered, Describe(hWnd));

        foreach (IntPtr hWnd in _fullscreen.Except(nowFullscreen))
            Raise(AutomationTrigger.FullscreenExited, Describe(hWnd));

        _fullscreen = nowFullscreen;
    }

    // Internal so FocusPulseService can reuse the exact fullscreen
    // geometry instead of growing a second copy.
    internal static bool CoversAnyMonitor(int x, int y, int w, int h,
        IReadOnlyList<ScreenRect> monitors)
    {
        foreach (ScreenRect m in monitors)
        {
            if (x <= m.X && y <= m.Y &&
                x + w >= m.X + m.Width &&
                y + h >= m.Y + m.Height)
                return true;
        }
        return false;
    }

    /// <summary>
    /// User-idle polling on GetLastInputInfo (injectable for tests). Each
    /// user-idle rule fires once per idle episode: when the idle time dips
    /// back below its threshold the rule re-arms. The rule cooldown is the
    /// safety net against double fires at the crossing.
    /// </summary>
    // Internal so tests drive the poll directly instead of waiting on timers.
    internal void PollIdle()
    {
        if (_disposed) return;
        long idleMs = _readIdleMs();

        foreach (AutomationRule rule in _engine.Rules)
        {
            if (!rule.TryGetTrigger(out AutomationTrigger trigger) ||
                trigger != AutomationTrigger.UserIdle)
                continue;

            long threshold = (long)rule.IdleMinutes * 60_000;
            if (idleMs < threshold)
            {
                _idleFired.Remove(rule.Name);
                continue;
            }
            if (!_idleFired.Add(rule.Name)) continue;

            Raise(AutomationTrigger.UserIdle, default);
        }
    }

    /// <summary>
    /// Milliseconds since the last keyboard/mouse input (Win32
    /// GetLastInputInfo). 0 when the call fails — treated as "not idle".
    /// </summary>
    private static long ReadIdleMs()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!PInvoke.GetLastInputInfo(ref info)) return 0;
        return unchecked((uint)(Environment.TickCount - (int)info.dwTime));
    }

    // ==================== rule execution ====================

    /// <summary>
    /// Best-effort window identity for a trigger context. A dead, protected
    /// or already-destroyed handle degrades to an empty context — the
    /// trigger still fires, window-conditioned rules just skip it.
    /// </summary>
    private AutomationContext Describe(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return default;
        try
        {
            uint pid = _api.GetWindowProcessId(hWnd);
            var (proc, _) = _api.GetProcessInfo(pid);
            string title = _api.GetWindowTitle(hWnd);
            return new AutomationContext(hWnd, proc, title);
        }
        catch
        {
            return new AutomationContext(hWnd, null, null);
        }
    }

    private void Raise(AutomationTrigger trigger, AutomationContext context)
    {
        long now = _clock.TickCount64;
        IReadOnlyList<AutomationRule> fired = _engine.Match(trigger, context, now);

        foreach (AutomationRule rule in fired)
        {
            // The chain-depth guard is what breaks event->action->event
            // loops: at the limit Match already returns empty, BeginActionChain
            // is the second net for direct re-entrant calls.
            if (!_engine.BeginActionChain()) break;
            try
            {
                foreach (AutomationAction action in rule.Actions)
                    ExecuteAction(action, context);
            }
            finally
            {
                _engine.EndActionChain();
            }
        }
    }

    private void ExecuteAction(AutomationAction action, AutomationContext context)
    {
        if (!action.TryGetKind(out AutomationActionKind kind)) return;

        switch (kind)
        {
            case AutomationActionKind.MoveWorkspace:
                if (context.HWnd != IntPtr.Zero)
                    _workspaces.MoveWindowToWorkspace(context.HWnd, action.Slot);
                break;

            case AutomationActionKind.MoveMonitor:
                if (context.HWnd != IntPtr.Zero)
                    MoveToMonitor(context.HWnd, action.Monitor);
                break;

            case AutomationActionKind.Bookmark:
                _workspaces.JumpToBookmark(action.Slot);
                break;

            case AutomationActionKind.Scene:
                if (action.Name is { Length: > 0 }) _scenes.Load(action.Name);
                break;

            case AutomationActionKind.EcoQos:
                _eco.SetEnabled(action.Enabled ?? true);
                break;

            case AutomationActionKind.UnfocusedOpacity:
                OverrideOpacity(action.Opacity);
                break;

            case AutomationActionKind.PauseEffects:
                PauseEffects();
                break;

            case AutomationActionKind.ResumeEffects:
                ResumeEffects();
                break;

            case AutomationActionKind.LaunchApp:
                LaunchApp(action.Exe);
                break;

            case AutomationActionKind.SuspendApp:
                if (action.Process is { Length: > 0 })
                    _suspend.SuspendByProcessNames(new[] { action.Process });
                break;

            case AutomationActionKind.RunCommand:
                if (action.Command is { Length: > 0 })
                {
                    if (_command is not null) _command(action.Command);
                    else _log?.Invoke($"automation: no command handler for '{action.Command}'");
                }
                break;
        }
    }

    /// <summary>
    /// Slides a tracked window onto monitor <paramref name="monitor"/> (0-based
    /// into IScreens.AllBounds), clamping the position so the window stays
    /// inside the monitor, then lands it through the same
    /// SuspendReconcile+ApplyLayout path the IPC move uses.
    /// </summary>
    private void MoveToMonitor(IntPtr hWnd, int monitor)
    {
        var monitors = _screens.AllBounds;
        if (monitor < 0 || monitor >= monitors.Count) return;
        if (!_canvas.Windows.TryGetValue(hWnd, out var world)) return;

        // The clamp lives in world units: convert the monitor bounds through
        // the camera first — screen pixels and world units diverge at zoom≠1.
        ScreenRect m = monitors[monitor];
        var (wxMin, wyMin) = _canvas.ScreenToWorld(m.X, m.Y);
        var (wxMax, wyMax) = _canvas.ScreenToWorld(m.X + m.Width, m.Y + m.Height);
        double x = Math.Clamp(world.X, wxMin, Math.Max(wxMin, wxMax - world.W));
        double y = Math.Clamp(world.Y, wyMin, Math.Max(wyMin, wyMax - world.H));

        bool wasSuspendingReconcile = _wm.SuspendReconcile;
        _wm.SuspendReconcile = true;
        try
        {
            _canvas.SetWindow(hWnd, x, y, world.W, world.H);
        }
        finally
        {
            _wm.ApplyLayout(only: hWnd);
            _wm.SuspendReconcile = wasSuspendingReconcile;
        }
    }

    /// <summary>
    /// Temporary game-mode dim override: the first override remembers the
    /// configured value; resume-effects (or Dispose) hands it back. The
    /// override persists through the config setter, so exiting mid-episode
    /// still restores the user's value.
    /// </summary>
    private void OverrideOpacity(double? opacity)
    {
        _savedOpacity ??= _config.UnfocusedOpacity;
        _config.SetUnfocusedOpacity(opacity ?? 1.0);
    }

    private void PauseEffects()
    {
        if (_effectsPaused) return;
        _effectsPaused = true;
        // The step-19 pulse slots in beside the edge pan: both hooks live
        // here so the engine and the rules file stay untouched.
        _edgePan.SetPaused(true);
        _focusPulse?.SetPaused(true);
    }

    private void ResumeEffects()
    {
        if (_savedOpacity.HasValue)
        {
            _config.SetUnfocusedOpacity(_savedOpacity.Value);
            _savedOpacity = null;
        }
        if (_effectsPaused)
        {
            _effectsPaused = false;
            _edgePan.SetPaused(false);
            _focusPulse?.SetPaused(false);
        }
    }

    private void LaunchApp(string? exe)
    {
        if (exe is not { Length: > 0 }) return;
        if (_launcher.Launch(exe) is null)
            _log?.Invoke($"automation: launch skipped '{exe}'");
    }

    // ==================== hot reload ====================

    private void OnRulesFileEvent(object sender, FileSystemEventArgs e) =>
        _reloadTimer.Change(ReloadDebounceMs, System.Threading.Timeout.Infinite);

    private void OnRulesFileChanged()
    {
        var context = _syncContext;
        if (context is not null) context.Post(_ => Reload(), null);
        else Reload();
    }

    /// <summary>
    /// The polling timers only run while a rule actually needs them: no
    /// fullscreen rule, no fullscreen poll; no idle rule, no idle poll.
    /// </summary>
    private void ReevaluateTimers()
    {
        bool needsFullscreen = false, needsIdle = false;
        foreach (AutomationRule rule in _engine.Rules)
        {
            if (!rule.TryGetTrigger(out AutomationTrigger trigger)) continue;
            if (trigger is AutomationTrigger.FullscreenEntered or AutomationTrigger.FullscreenExited)
                needsFullscreen = true;
            else if (trigger == AutomationTrigger.UserIdle)
                needsIdle = true;
        }

        SetTimerRunning(_fullscreenTimer, needsFullscreen);
        SetTimerRunning(_idleTimer, needsIdle);
    }

    private void SetTimerRunning(Timer timer, bool run)
    {
        if (_disposed) return;
        if (run && !timer.Enabled) timer.Start();
        else if (!run && timer.Enabled) timer.Stop();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // An episode still active at shutdown must not leak the override:
        // hand the configured dim value back while the config is alive.
        if (_savedOpacity.HasValue)
            _config.SetUnfocusedOpacity(_savedOpacity.Value);

        _wm.WindowRegistered -= OnWindowRegistered;
        _input.WindowFocused -= OnWindowFocused;
        _input.WindowDestroyed -= OnWindowDestroyed;
        if (_virtualDesktops is not null)
            _virtualDesktops.DesktopChanged -= OnDesktopChanged;
        if (_audio is not null)
            _audio.HighlightChanged -= OnAudioHighlightChanged;

        _watcher.EnableRaisingEvents = false;
        _watcher.Changed -= OnRulesFileEvent;
        _watcher.Created -= OnRulesFileEvent;
        _watcher.Dispose();
        _reloadTimer.Dispose();
        _fullscreenTimer.Stop();
        _fullscreenTimer.Dispose();
        _idleTimer.Stop();
        _idleTimer.Dispose();
    }
}