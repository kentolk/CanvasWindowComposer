using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure decision-core tests for <see cref="EcoQosPolicy"/>: strict per-PID
/// grouping, the off-screen grace period, every protection flag and the
/// restore paths (return on-screen, vanish, reset).
/// </summary>
public class EcoQosPolicyTests
{
    private const uint Own = 999;
    private const uint Pid = 5;

    private static EcoQosWindowFact Fact(uint? pid = null, bool offScreen = true,
        bool foreground = false, bool pinned = false, bool excluded = false,
        string name = "app", bool hidden = false) =>
        new(pid ?? Pid, offScreen, foreground, pinned, excluded, name, hidden);

    private static EcoQosPolicy NewPolicy(IEnumerable<string>? whitelist = null) =>
        new(Own, whitelist: whitelist);

    // ==================== grace period ====================

    [Fact]
    public void Evaluate_OffScreenBeyondDelay_Throttles()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact() };

        policy.Evaluate(facts, null, 1000, 5000);                  // grace starts
        EcoQosDecision early = policy.Evaluate(facts, null, 5999, 5000);
        Assert.Empty(early.Throttle);

        EcoQosDecision due = policy.Evaluate(facts, null, 6000, 5000);
        Assert.Equal(new uint[] { Pid }, due.Throttle);
        Assert.True(policy.IsThrottled(Pid));
        Assert.Contains(Pid, policy.ThrottledPids);
    }

    [Fact]
    public void Evaluate_HiddenWindow_ThrottlesOnTheFirstEvaluation()
    {
        // Shade-parked / minimized windows skip the off-screen grace:
        // nobody is bringing them back on screen any time soon.
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact(hidden: true) };

        EcoQosDecision first = policy.Evaluate(facts, null, 1000, 60_000);

        Assert.Equal(new uint[] { Pid }, first.Throttle);
    }

    [Fact]
    public void Evaluate_MinimizedWindow_NotOffScreen_StillThrottles()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact(offScreen: false, hidden: true) };

        EcoQosDecision first = policy.Evaluate(facts, null, 1000, 60_000);

        Assert.Equal(new uint[] { Pid }, first.Throttle);
    }

    [Fact]
    public void Evaluate_HiddenPlusVisibleWindow_VetoesTheProcess()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact(hidden: true), Fact(offScreen: false) };

        policy.Evaluate(facts, null, 1000, 1000);
        EcoQosDecision decision = policy.Evaluate(facts, null, 9000, 1000);

        Assert.Empty(decision.Throttle);
        Assert.False(policy.IsThrottled(Pid));
    }

    [Fact]
    public void Evaluate_ThrottleEmittedOnlyOnce()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact() };

        policy.Evaluate(facts, null, 1000, 1000);
        policy.Evaluate(facts, null, 2000, 1000);
        EcoQosDecision again = policy.Evaluate(facts, null, 9000, 1000);

        Assert.Empty(again.Throttle);
        Assert.True(policy.IsThrottled(Pid));
    }

    [Fact]
    public void Evaluate_PerPidGrouping_AnyOnScreenWindowVetoesTheProcess()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact(offScreen: true), Fact(offScreen: false) };

        policy.Evaluate(facts, null, 1000, 1000);
        EcoQosDecision decision = policy.Evaluate(facts, null, 9000, 1000);

        Assert.Empty(decision.Throttle);
        Assert.False(policy.IsThrottled(Pid));
    }

    [Fact]
    public void Evaluate_ProcessesAreIndependent()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts =
        {
            Fact(pid: 5),
            Fact(pid: 6, offScreen: false),
        };

        policy.Evaluate(facts, null, 1000, 1000);
        EcoQosDecision decision = policy.Evaluate(facts, null, 9000, 1000);

        Assert.Equal(new uint[] { 5 }, decision.Throttle);
    }

    // ==================== protections ====================

    [Theory]
    [InlineData(true, false, false)]   // foreground
    [InlineData(false, true, false)]   // pinned / fixed widget
    [InlineData(false, false, true)]   // rule excluded
    public void Evaluate_ProtectionFlag_NeverThrottles(bool foreground, bool pinned, bool excluded)
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact(foreground: foreground, pinned: pinned, excluded: excluded) };

        policy.Evaluate(facts, null, 1000, 1000);
        EcoQosDecision decision = policy.Evaluate(facts, null, 9000, 1000);

        Assert.Empty(decision.Throttle);
        Assert.False(policy.IsThrottled(Pid));
    }

    [Fact]
    public void Evaluate_ProtectionLifts_GraceRestartsFromScratch()
    {
        EcoQosPolicy policy = NewPolicy();

        // Off-screen and protected at 1000: the timer must not accumulate.
        policy.Evaluate(new[] { Fact(foreground: true) }, null, 1000, 1000);

        // Protection lifts at 2000; a plain off-screen window needs a full delay.
        policy.Evaluate(new[] { Fact() }, null, 2000, 1000);
        EcoQosDecision early = policy.Evaluate(new[] { Fact() }, null, 2999, 1000);
        Assert.Empty(early.Throttle);

        EcoQosDecision due = policy.Evaluate(new[] { Fact() }, null, 3000, 1000);
        Assert.Equal(new uint[] { Pid }, due.Throttle);
    }

    [Theory]
    [InlineData("explorer")]
    [InlineData("DWM.EXE")]
    [InlineData("csrss")]
    public void Evaluate_SystemProcess_NeverThrottles(string name)
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact(name: name) };

        policy.Evaluate(facts, null, 1000, 1000);
        EcoQosDecision decision = policy.Evaluate(facts, null, 9000, 1000);

        Assert.Empty(decision.Throttle);
    }

    [Fact]
    public void Evaluate_OwnProcess_NeverThrottles()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact(pid: Own, name: "anything") };

        policy.Evaluate(facts, null, 1000, 1000);
        EcoQosDecision decision = policy.Evaluate(facts, null, 9000, 1000);

        Assert.Empty(decision.Throttle);
    }

    [Fact]
    public void Evaluate_Whitelist_ProtectsAndHotSwaps()
    {
        EcoQosPolicy policy = NewPolicy(new[] { "spotify" });

        // Whitelisted process is protected even when off-screen.
        policy.Evaluate(new[] { Fact(pid: 5, name: "Spotify.exe") }, null, 1000, 1000);
        Assert.Empty(policy.Evaluate(new[] { Fact(pid: 5, name: "Spotify.exe") }, null, 9000, 1000).Throttle);

        // Hot reload replaces the whitelist wholesale: spotify is no longer protected.
        policy.SetWhitelist(new[] { "chrome" });
        policy.Evaluate(new[] { Fact(pid: 5, name: "Spotify.exe") }, null, 10_000, 1000);
        Assert.Equal(new uint[] { 5 },
            policy.Evaluate(new[] { Fact(pid: 5, name: "Spotify.exe") }, null, 11_000, 1000).Throttle);

        // ...and chrome now is (distinct pid: the grace timer is per-process).
        policy.Evaluate(new[] { Fact(pid: 6, name: "Chrome") }, null, 10_000, 1000);
        Assert.Empty(policy.Evaluate(new[] { Fact(pid: 6, name: "Chrome") }, null, 11_000, 1000).Throttle);
    }

    [Fact]
    public void Evaluate_AudioPid_Protects_OnlyWhenReported()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact() };
        var sounding = new HashSet<uint> { Pid };

        policy.Evaluate(facts, sounding, 1000, 1000);
        Assert.Empty(policy.Evaluate(facts, sounding, 9000, 1000).Throttle);

        // Same pid with no audio information is throttled again.
        policy.Reset();
        policy.Evaluate(facts, null, 1000, 1000);
        Assert.Equal(new uint[] { Pid }, policy.Evaluate(facts, null, 9000, 1000).Throttle);
    }

    // ==================== restore paths ====================

    [Fact]
    public void Evaluate_WindowReturnsOnScreen_RestoresAndClearsGrace()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact() };

        policy.Evaluate(facts, null, 1000, 1000);
        Assert.Equal(new uint[] { Pid }, policy.Evaluate(facts, null, 2000, 1000).Throttle);

        EcoQosDecision decision = policy.Evaluate(new[] { Fact(offScreen: false) }, null, 3000, 1000);
        Assert.Equal(new uint[] { Pid }, decision.Restore);
        Assert.False(policy.IsThrottled(Pid));

        // The grace timer was cleared: off-screen again needs the full delay.
        policy.Evaluate(facts, null, 4000, 1000);
        Assert.Empty(policy.Evaluate(facts, null, 4999, 1000).Throttle);
        Assert.Equal(new uint[] { Pid }, policy.Evaluate(facts, null, 5000, 1000).Throttle);
    }

    [Fact]
    public void Evaluate_VanishedProcess_Restores()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact() };

        policy.Evaluate(facts, null, 1000, 1000);
        policy.Evaluate(facts, null, 2000, 1000);

        EcoQosDecision decision = policy.Evaluate(Array.Empty<EcoQosWindowFact>(), null, 3000, 1000);
        Assert.Equal(new uint[] { Pid }, decision.Restore);
        Assert.Empty(policy.ThrottledPids);
    }

    [Fact]
    public void Reset_ForgetsEverything()
    {
        EcoQosPolicy policy = NewPolicy();
        EcoQosWindowFact[] facts = { Fact() };

        policy.Evaluate(facts, null, 1000, 1000);
        policy.Evaluate(facts, null, 2000, 1000);
        Assert.True(policy.IsThrottled(Pid));

        policy.Reset();
        Assert.Empty(policy.ThrottledPids);

        // Fresh grace after reset.
        policy.Evaluate(facts, null, 5000, 1000);
        Assert.Empty(policy.Evaluate(facts, null, 5999, 1000).Throttle);
    }
}

/// <summary>
/// Service-level tests: the 1 Hz pass over the canvas fed through
/// <see cref="EcoQosPolicy"/>, the Win32 calls behind the fake api, and every
/// guaranteed-clean path (flag off, Dispose).
/// </summary>
public class EcoQosServiceTests : IDisposable
{
    private const uint Pid = 7;
    private const uint NormalPriority = 0x00000008;

    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeScreens _screens = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeProcessThrottleApi _throttle = new();
    private readonly FakeClock _clock = new(1000);
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowRulesStore _rules = new();
    private readonly EcoQosService _service;

    private readonly IntPtr _hWnd = (IntPtr)42;

    public EcoQosServiceTests()
    {
        _config.EnableEcoQos = true;
        _config.EcoQosDelaySec = 1;

        _api.AddWindow(_hWnd, 0, 0, 100, 100, pid: Pid, title: "App");
        _api.Processes[Pid] = ("app.exe", @"C:\app.exe");
        _canvas.SetWindow(_hWnd, 0, 0, 100, 100);

        _service = new EcoQosService(_canvas, _api, _screens, _config, _throttle,
            _clock, _metadata, _rules);
    }

    public void Dispose() => _service.Dispose();

    /// <summary>Parks the window off every monitor and runs past the grace period.</summary>
    private void TickOffScreenBeyondDelay()
    {
        _canvas.SetWindow(_hWnd, -5000, -5000, 100, 100);
        _service.Tick();                       // grace starts at clock.Now
        _clock.Advance(1000);                  // EcoQosDelaySec = 1
        _service.Tick();
    }

    private void TickOnScreen()
    {
        _canvas.SetWindow(_hWnd, 0, 0, 100, 100);
        _service.Tick();
    }

    // ==================== timer gating ====================

    [Fact]
    public void Timer_RunsOnlyWhenFlagOn()
    {
        Assert.True(_service.IsTimerRunning);

        _config.EnableEcoQos = false;
        _config.RaiseChanged();
        Assert.False(_service.IsTimerRunning);

        _config.EnableEcoQos = true;
        _config.RaiseChanged();
        Assert.True(_service.IsTimerRunning);
    }

    [Fact]
    public void Tick_FlagOff_DoesNothing()
    {
        _config.EnableEcoQos = false;
        _canvas.SetWindow(_hWnd, -5000, -5000, 100, 100);
        _clock.Advance(60_000);
        _service.Tick();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_MinimizedWindow_ThrottlesOnTheFirstTick()
    {
        _api.Windows[_hWnd].Style |= 0x20000000;

        _service.Tick();

        Assert.Contains((Pid, true), _throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_ShadedWindow_ThrottlesOnTheFirstTick()
    {
        using var shaded = new EcoQosService(_canvas, _api, _screens, _config, _throttle,
            _clock, _metadata, _rules, isShaded: _ => true);

        shaded.Tick();

        Assert.Contains((Pid, true), _throttle.ThrottleCalls);
    }

    // ==================== throttle / restore ====================

    [Fact]
    public void Tick_OffScreenBeyondDelay_Throttles()
    {
        TickOffScreenBeyondDelay();

        Assert.Contains((Pid, true), _throttle.ThrottleCalls);
        Assert.Contains(Pid, _service.ThrottledPids);
    }

    [Fact]
    public void Tick_StillOnScreen_NoThrottle()
    {
        _clock.Advance(60_000);
        _service.Tick();
        _service.Tick();

        Assert.Empty(_throttle.ThrottleCalls);
        Assert.Empty(_service.ThrottledPids);
    }

    [Fact]
    public void Tick_BeforeDelayElapses_NoThrottle()
    {
        _canvas.SetWindow(_hWnd, -5000, -5000, 100, 100);
        _service.Tick();
        _clock.Advance(999);
        _service.Tick();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_WindowReturnsOnScreen_Restores()
    {
        TickOffScreenBeyondDelay();
        Assert.Contains(Pid, _service.ThrottledPids);

        TickOnScreen();

        Assert.Contains((Pid, false), _throttle.ThrottleCalls);
        Assert.Empty(_service.ThrottledPids);
    }

    [Fact]
    public void Tick_WindowVanishes_Restores()
    {
        TickOffScreenBeyondDelay();

        _canvas.RemoveWindow(_hWnd);
        _service.Tick();

        Assert.Contains((Pid, false), _throttle.ThrottleCalls);
        Assert.Empty(_service.ThrottledPids);
    }

    // ==================== protections ====================

    [Fact]
    public void Tick_ForegroundWindow_Protected()
    {
        _api.ForegroundWindow = _hWnd;
        TickOffScreenBeyondDelay();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_PinnedWindow_Protected()
    {
        _canvas.SetPinnedToScreen(_hWnd, true);
        TickOffScreenBeyondDelay();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_FixedWidget_Protected()
    {
        _metadata.Set(_hWnd, WidgetMode.Fixed);
        TickOffScreenBeyondDelay();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_RuleExcluded_Protected()
    {
        _rules.SetRules(new[] { new WindowRule { ProcessName = "app.exe", EcoQosExclude = true } });
        TickOffScreenBeyondDelay();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_ConfigWhitelist_Protects_ToleratingFormatting()
    {
        _config.EcoQosExcludeProcesses = " APP.exe ,, other ";
        _config.RaiseChanged();
        TickOffScreenBeyondDelay();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_SystemProcess_Protected()
    {
        _api.Processes[Pid] = ("explorer.exe", @"C:\windows\explorer.exe");
        TickOffScreenBeyondDelay();

        Assert.Empty(_throttle.ThrottleCalls);
    }

    // ==================== denial ====================

    [Fact]
    public void Tick_DeniedThrottle_AttemptedOnce_NoRetrySpam()
    {
        _throttle.DenyThrottle = true;
        TickOffScreenBeyondDelay();

        Assert.Equal(1, _throttle.ThrottleCalls.Count(c => c.Enabled));

        // More ticks must not re-attempt the denied pid every second.
        _clock.Advance(10_000);
        _service.Tick();
        _service.Tick();
        Assert.Equal(1, _throttle.ThrottleCalls.Count(c => c.Enabled));

        // Once the target accepts again, restoring still works.
        _throttle.DenyThrottle = false;
        TickOnScreen();
        Assert.Contains((Pid, false), _throttle.ThrottleCalls);
        Assert.Empty(_service.ThrottledPids);
    }

    // ==================== lower priority ====================

    [Fact]
    public void Tick_LowerPriority_SavesAndRestoresTheOriginalClass()
    {
        _config.EcoQosLowerPriority = true;
        _throttle.PriorityClasses[Pid] = NormalPriority;

        TickOffScreenBeyondDelay();
        Assert.Contains((Pid, Win32ProcessThrottleApi.BelowNormalPriority), _throttle.PriorityCalls);
        Assert.Equal(Win32ProcessThrottleApi.BelowNormalPriority,
            _throttle.PriorityClasses[Pid]);

        TickOnScreen();
        Assert.Contains((Pid, NormalPriority), _throttle.PriorityCalls);
        Assert.Equal(NormalPriority, _throttle.PriorityClasses[Pid]);
    }

    [Fact]
    public void ApplyConfig_LowerPriorityDisabled_RestoresSavedPriorities()
    {
        _config.EcoQosLowerPriority = true;
        _throttle.PriorityClasses[Pid] = NormalPriority;
        TickOffScreenBeyondDelay();

        _config.EcoQosLowerPriority = false;
        _config.RaiseChanged();

        Assert.Contains((Pid, NormalPriority), _throttle.PriorityCalls);
        // The throttle itself stays: only the priority knob was turned off.
        Assert.Contains(Pid, _service.ThrottledPids);
    }

    [Fact]
    public void Tick_LowerPriorityWithUnreadableClass_DoesNotSaveZero()
    {
        _config.EcoQosLowerPriority = true;   // GetPriorityClass returns 0 for unknown pids
        TickOffScreenBeyondDelay();

        Assert.DoesNotContain((Pid, Win32ProcessThrottleApi.BelowNormalPriority),
            _throttle.PriorityCalls);

        TickOnScreen();
        Assert.Empty(_throttle.PriorityCalls);
    }

    // ==================== clean paths ====================

    [Fact]
    public void FlagOff_RestoreAllUnthrottles()
    {
        TickOffScreenBeyondDelay();
        Assert.Contains(Pid, _service.ThrottledPids);

        _config.EnableEcoQos = false;
        _config.RaiseChanged();

        Assert.Contains((Pid, false), _throttle.ThrottleCalls);
        Assert.Empty(_service.ThrottledPids);
        Assert.False(_service.IsTimerRunning);
    }

    [Fact]
    public void Dispose_RestoresEverythingAndStopsTheTimer()
    {
        TickOffScreenBeyondDelay();

        _service.Dispose();

        Assert.Contains((Pid, false), _throttle.ThrottleCalls);
        Assert.Empty(_service.ThrottledPids);
        Assert.False(_service.IsTimerRunning);
    }

    [Fact]
    public void ToggleEnabled_FlipsTheConfigAndTheTimer()
    {
        // Started with the flag on: the first flip turns it off.
        Assert.False(_service.ToggleEnabled());
        Assert.False(_config.EnableEcoQos);
        Assert.False(_service.IsTimerRunning);

        Assert.True(_service.ToggleEnabled());
        Assert.True(_config.EnableEcoQos);
        Assert.True(_service.IsTimerRunning);
    }

    [Fact]
    public void Dispose_IsIdempotent()
    {
        TickOffScreenBeyondDelay();
        _service.Dispose();
        _service.Dispose();

        // Exactly one restore call from the single effective Dispose.
        Assert.Equal(1, _throttle.ThrottleCalls.Count(c => c == (Pid, false)));
    }

    // ==================== audio protection (step 17) ====================

    [Fact]
    public void Tick_SoundingPid_IsProtectedUntilSilenceThenThrottles()
    {
        var provider = new FakeAudioActivityProvider();
        using var audio = new EcoQosService(_canvas, _api, _screens, _config, _throttle,
            _clock, _metadata, _rules, provider);

        _canvas.SetWindow(_hWnd, -5000, -5000, 100, 100);
        provider.SetSounding(Pid);
        audio.Tick();                       // off-screen; audio protects
        _clock.Advance(60_000);
        audio.Tick();                       // far past grace — still protected
        Assert.Empty(_throttle.ThrottleCalls);

        // Silence resets the grace timer (policy semantics): the throttle
        // needs a fresh full delay from here.
        provider.SetSounding();
        audio.Tick();
        _clock.Advance(999);
        audio.Tick();
        Assert.Empty(_throttle.ThrottleCalls);

        _clock.Advance(1);
        audio.Tick();
        Assert.Contains((Pid, true), _throttle.ThrottleCalls);
    }

    [Fact]
    public void Tick_NoFacts_ProviderIsNotPolled()
    {
        var provider = new FakeAudioActivityProvider();
        using var audio = new EcoQosService(_canvas, _api, _screens, _config, _throttle,
            _clock, _metadata, _rules, provider);

        _canvas.RemoveWindow(_hWnd);
        audio.Tick();

        Assert.Equal(0, provider.CallCount);
    }

    // ==================== whitelist parsing ====================

    [Theory]
    [InlineData(null, new string[] { })]
    [InlineData("", new string[] { })]
    [InlineData("   ", new string[] { })]
    [InlineData("a", new string[] { "a" })]
    [InlineData(" a , b ,,  c ", new string[] { "a", "b", "c" })]
    public void ParseWhitelist_SplitsTrimsAndSkipsEmpties(string? value, string[] expected)
    {
        Assert.Equal(expected, EcoQosService.ParseWhitelist(value));
    }
}