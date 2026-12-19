using System;
using System.Collections.Generic;
using System.IO;
using CanvasDesktop.Tests;
using Xunit;

namespace CanvasDesktop.Tests;

// ==================== PURE POLICY (step 26) ====================

public class AutoSuspendPolicyTests
{
    private readonly AutoSuspendPolicy _policy = new();

    private static AutoSuspendWindowFact Idle(IntPtr h) =>
        new(h, Focused: false, OffScreen: true, Audible: false,
            PinnedOrWidget: false, RuleExcluded: false);

    private static readonly IntPtr HWndA = new(11);
    private static readonly IntPtr HWndB = new(22);

    [Fact]
    public void ZeroThreshold_NeverFires()
    {
        // AutoSuspendIdleMinutes=0 is the off state: even a window idle for
        // an eternity must not be suspended.
        List<IntPtr> first = _policy.Evaluate(new[] { Idle(HWndA) }, 1_000, 0);
        List<IntPtr> later = _policy.Evaluate(new[] { Idle(HWndA) }, 10_000_000, 0);
        Assert.Empty(first);
        Assert.Empty(later);
    }

    [Fact]
    public void NegativeThreshold_NeverFires()
    {
        List<IntPtr> decision = _policy.Evaluate(new[] { Idle(HWndA) }, 1_000, -60_000);
        Assert.Empty(decision);
    }

    [Fact]
    public void IdleWindow_FiresExactlyAfterTheThreshold()
    {
        const long threshold = 60_000;

        // First evaluation only starts the episode clock.
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 1_000, threshold));

        // One millisecond short of the threshold: still nothing.
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 1_000 + threshold - 1, threshold));

        // Exactly at the threshold: fires.
        List<IntPtr> fired = _policy.Evaluate(new[] { Idle(HWndA) }, 1_000 + threshold, threshold);
        Assert.Equal(new[] { HWndA }, fired);
    }

    [Fact]
    public void FocusedWindow_NeverFires()
    {
        var fact = Idle(HWndA) with { Focused = true };
        Assert.Empty(_policy.Evaluate(new[] { fact }, 1_000, 60_000));
        Assert.Empty(_policy.Evaluate(new[] { fact }, 10_000_000, 60_000));
    }

    [Fact]
    public void OnScreenWindow_NeverFires()
    {
        var fact = Idle(HWndA) with { OffScreen = false };
        Assert.Empty(_policy.Evaluate(new[] { fact }, 1_000, 60_000));
        Assert.Empty(_policy.Evaluate(new[] { fact }, 10_000_000, 60_000));
    }

    [Fact]
    public void AudibleWindow_NeverFires()
    {
        var fact = Idle(HWndA) with { Audible = true };
        Assert.Empty(_policy.Evaluate(new[] { fact }, 1_000, 60_000));
        Assert.Empty(_policy.Evaluate(new[] { fact }, 10_000_000, 60_000));
    }

    [Fact]
    public void PinnedOrWidgetWindow_NeverFires()
    {
        var fact = Idle(HWndA) with { PinnedOrWidget = true };
        Assert.Empty(_policy.Evaluate(new[] { fact }, 1_000, 60_000));
        Assert.Empty(_policy.Evaluate(new[] { fact }, 10_000_000, 60_000));
    }

    [Fact]
    public void RuleExcludedWindow_NeverFires()
    {
        var fact = Idle(HWndA) with { RuleExcluded = true };
        Assert.Empty(_policy.Evaluate(new[] { fact }, 1_000, 60_000));
        Assert.Empty(_policy.Evaluate(new[] { fact }, 10_000_000, 60_000));
    }

    [Fact]
    public void FiresOncePerIdleEpisode()
    {
        const long threshold = 60_000;
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 1_000, threshold));
        Assert.Single(_policy.Evaluate(new[] { Idle(HWndA) }, 1_000 + threshold, threshold));

        // Still idle, still listed: a denied polite close must not spam.
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 1_000 + 10 * threshold, threshold));
    }

    [Fact]
    public void ProtectionRestartsTheEpisodeFromScratch()
    {
        const long threshold = 60_000;
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 0, threshold));

        // Protected mid-episode: the clock drops.
        var protectedNow = Idle(HWndA) with { OffScreen = false };
        Assert.Empty(_policy.Evaluate(new[] { protectedNow }, threshold / 2, threshold));

        // Idle again at t=90k: a full new threshold is owed (fires at 150k).
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 90_000, threshold));
        Assert.Single(_policy.Evaluate(new[] { Idle(HWndA) }, 150_000, threshold));
    }

    [Fact]
    public void ProtectionAfterFiring_RearmsTheWindow()
    {
        const long threshold = 60_000;
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 0, threshold));
        Assert.Single(_policy.Evaluate(new[] { Idle(HWndA) }, threshold, threshold));

        // The window came back on-screen and left again: it is a fresh
        // window, the old firing mark must not silence the new episode.
        var protectedNow = Idle(HWndA) with { Audible = true };
        Assert.Empty(_policy.Evaluate(new[] { protectedNow }, 2 * threshold, threshold));
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 3 * threshold, threshold));
        Assert.Single(_policy.Evaluate(new[] { Idle(HWndA) }, 4 * threshold, threshold));
    }

    [Fact]
    public void VanishedWindowDropsItsTimers()
    {
        const long threshold = 60_000;
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA), Idle(HWndB) }, 0, threshold));

        // Window A disappears (suspended, closed by the user, ...).
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndB) }, 10_000, threshold));

        // A reappears much later: the episode restarts, the stale clock is
        // gone — firing at 70k would have used the pre-vanish start time.
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 100_000, threshold));
        Assert.Single(_policy.Evaluate(new[] { Idle(HWndA) }, 100_000 + threshold, threshold));
    }

    [Fact]
    public void Reset_ClearsEveryEpisode()
    {
        const long threshold = 60_000;
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, 0, threshold));
        _policy.Reset();
        Assert.Empty(_policy.Evaluate(new[] { Idle(HWndA) }, threshold, threshold));
    }
}

// ==================== SERVICE WITH FAKES ====================

public sealed class AutoSuspendServiceTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "auto_suspend_tests_" + Guid.NewGuid().ToString("N"));
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeScreens _screens = new();
    private readonly FakeClock _clock = new(1000);
    private readonly FakeProcessLauncher _launcher = new();
    private readonly FakeSnapshotCapture _capture = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowRulesStore _rules;
    private readonly FakeAudioActivityProvider _audio = new();
    private readonly SuspendService _suspend;
    private readonly AutoSuspendService _service;
    private readonly List<string> _logs = new();

    private int _nextHandle = 2000;
    private uint _nextPid = 500;

    public AutoSuspendServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _rules = new WindowRulesStore(_tempDir);
        _suspend = new SuspendService(_canvas, _api, _metadata, null,
            new SessionStore(_tempDir), _capture, _launcher, _config);
        _service = new AutoSuspendService(_canvas, _api, _screens, _config, _suspend,
            _clock, _metadata, _rules, _audio, log: msg => _logs.Add(msg));
    }

    public void Dispose()
    {
        _service.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    /// <summary>
    /// Adds a window far outside every fake monitor (5000x5000 vs the
    /// 1920x1080 screen) — the idle candidate shape.
    /// </summary>
    private IntPtr AddIdleWindow(string processName = "idleapp", string title = "Idle")
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        uint pid = _nextPid++;
        _api.AddWindow(hWnd, 5000, 5000, 300, 200, pid: pid, title: title);
        _api.Processes[pid] = (processName + ".exe", @"C:\" + processName + ".exe");
        _canvas.SetWindow(hWnd, 5000, 5000, 300, 200);
        return hWnd;
    }

    private IntPtr AddOnScreenWindow(string processName = "idleapp", string title = "Seen")
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        uint pid = _nextPid++;
        _api.AddWindow(hWnd, 100, 100, 300, 200, pid: pid, title: title);
        _api.Processes[pid] = (processName + ".exe", @"C:\" + processName + ".exe");
        _canvas.SetWindow(hWnd, 100, 100, 300, 200);
        return hWnd;
    }

    /// <summary>
    /// Enables the sweep and runs two evaluation passes: the first stamps
    /// the episode start, the second crosses the threshold — a single pass
    /// would only ever start the clock, making every assertion below vacuous.
    /// </summary>
    private void TickPastThreshold(int minutes = 1)
    {
        _config.AutoSuspendIdleMinutes = minutes;
        _config.RaiseChanged();
        _service.Tick();
        _clock.Now += minutes * 60_000 + 1_000;
        _service.Tick();
    }

    [Fact]
    public void FlagOff_KeepsTheTimerStoppedAndTheTickANoOp()
    {
        Assert.False(_service.IsTimerRunning);

        IntPtr hWnd = AddIdleWindow();
        _clock.Now += 10 * 60_000;
        _service.Tick();

        Assert.Empty(_api.ClosedWindows);
        Assert.Empty(_suspend.Entries);
    }

    [Fact]
    public void FlagOn_StartsTheTimerThroughHotReload()
    {
        Assert.False(_service.IsTimerRunning);

        _config.AutoSuspendIdleMinutes = 30;
        _config.RaiseChanged();
        Assert.True(_service.IsTimerRunning);

        _config.AutoSuspendIdleMinutes = 0;
        _config.RaiseChanged();
        Assert.False(_service.IsTimerRunning);
    }

    [Fact]
    public void SuspendsExactlyAfterTheIdleMinutes()
    {
        _config.AutoSuspendIdleMinutes = 1;
        _config.RaiseChanged();

        IntPtr hWnd = AddIdleWindow();

        // First pass stamps the episode start; one minute minus a second
        // later it must still be alive.
        _service.Tick();
        _clock.Now += 59_000;
        _service.Tick();
        Assert.Empty(_api.ClosedWindows);

        // One more second crosses the 60s threshold: polite close + entry.
        _clock.Now += 1_000;
        _service.Tick();
        Assert.Contains(hWnd, _api.ClosedWindows);
        Assert.Single(_suspend.Entries);

        // Still idle afterwards: fired once, no spam.
        _clock.Now += 60_000;
        _service.Tick();
        Assert.Single(_api.ClosedWindows);
    }

    [Fact]
    public void FocusedWindowIsProtected()
    {
        IntPtr hWnd = AddIdleWindow();
        _api.ForegroundWindow = hWnd;
        TickPastThreshold();
        Assert.Empty(_api.ClosedWindows);
    }

    [Fact]
    public void OnScreenWindowIsProtected()
    {
        AddOnScreenWindow();
        TickPastThreshold();
        Assert.Empty(_api.ClosedWindows);
    }

    [Fact]
    public void AudibleWindowIsProtected()
    {
        IntPtr hWnd = AddIdleWindow();
        uint pid = _api.GetWindowProcessId(hWnd);
        _audio.SetSounding(pid);
        TickPastThreshold();
        Assert.Empty(_api.ClosedWindows);
    }

    [Fact]
    public void PinnedWindowIsProtected()
    {
        IntPtr hWnd = AddIdleWindow();
        _canvas.SetPinnedToScreen(hWnd, true);
        TickPastThreshold();
        Assert.Empty(_api.ClosedWindows);
    }

    [Fact]
    public void FixedWidgetWindowIsProtected()
    {
        IntPtr hWnd = AddIdleWindow();
        _metadata.Set(hWnd, WidgetMode.Fixed);
        TickPastThreshold();
        Assert.Empty(_api.ClosedWindows);
    }

    [Fact]
    public void RuleExcludedWindowIsProtected()
    {
        _rules.SetRules(new[]
        {
            new WindowRule { ProcessName = "idleapp*", EcoQosExclude = true },
        });

        AddIdleWindow();
        TickPastThreshold();
        Assert.Empty(_api.ClosedWindows);
    }

    [Fact]
    public void DeniedPoliteClose_IsLoggedOncePerWindow()
    {
        _api.CloseWindowThrows = new InvalidOperationException("UIPI");
        AddIdleWindow();

        TickPastThreshold();
        Assert.Contains(_logs, line => line.Contains("polite close denied"));
        int logged = _logs.Count;

        // The window stays tracked and idle: the firing mark keeps the
        // log to one line per window, not one per minute.
        _api.CloseWindowThrows = null;
        _clock.Now += 60_000;
        _service.Tick();
        Assert.Equal(logged, _logs.Count);
    }
}