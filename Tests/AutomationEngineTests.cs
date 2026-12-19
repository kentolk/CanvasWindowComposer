using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure engine + store tests for the step-23 automation: process/title/regex
/// conditions with AND semantics, the loop guards (per-rule cooldown, chain
/// depth limit) and the JSON store's malformed-file behaviour.
/// </summary>
public sealed class AutomationEngineTests
{
    private static AutomationRule Rule(string name = "r", string trigger = "window-focused",
        string? process = null, string? title = null, params AutomationAction[] actions)
        => AutomationTestData.Rule(name, trigger, process, title, actions);

    private static AutomationAction Action(string kind,
        int slot = 0, string? command = null)
        => AutomationTestData.Action(kind, slot: slot, command: command);

    private static AutomationEngine Engine(params AutomationRule[] rules)
    {
        var engine = new AutomationEngine();
        engine.SetRules(rules);
        return engine;
    }

    private static readonly AutomationContext Empty = default;

    [Fact]
    public void Process_WildcardAndExactMatchWithWindowRuleSemantics()
    {
        var engine = Engine(
            Rule("wild", process: "not*"),
            Rule("exact", process: "notepad"));

        var fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "notepad.exe", "T"), 0);
        Assert.Single(fired);
        Assert.Equal("wild", fired[0].Name);

        fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "notepad", "T"), 10_000);
        Assert.Equal(2, fired.Count);
    }

    [Fact]
    public void Title_RegexPrefixWildcardAndBrokenRegex()
    {
        var engine = Engine(
            Rule("regex", title: "regex:^Game"),
            Rule("wild", title: "*log*"),
            Rule("broken", title: "regex:([ "));

        var fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "app", "Game Window"), 0);
        Assert.Single(fired);
        Assert.Equal("regex", fired[0].Name);

        fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "app", "Error log"), 10_000);
        Assert.Single(fired);
        Assert.Equal("wild", fired[0].Name);

        // The broken regex must not match and must not throw.
        fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "app", "whatever"), 20_000);
        Assert.Empty(fired);
    }

    [Fact]
    public void AndConditions_BothSidesMustMatch()
    {
        var engine = Engine(Rule("both", process: "chrome", title: "docs*"));

        var fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "chrome", "docs - x"), 0);
        Assert.Single(fired);

        fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "firefox", "docs - x"), 10_000);
        Assert.Empty(fired);

        fired = engine.Match(AutomationTrigger.WindowFocused,
            new AutomationContext((IntPtr)1, "chrome", "mail"), 20_000);
        Assert.Empty(fired);
    }

    [Fact]
    public void TriggerScope_OnlyTheMatchingRuleFires()
    {
        var engine = Engine(
            Rule("reg", trigger: "window-registered"),
            Rule("focus", trigger: "window-focused"),
            Rule("destroy", trigger: "window-destroyed"),
            Rule("idle", trigger: "user-idle"));

        var ctx = new AutomationContext((IntPtr)1, "app", "T");
        Assert.Single(engine.Match(AutomationTrigger.WindowRegistered, ctx, 0));
        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, ctx, 0));
        Assert.Single(engine.Match(AutomationTrigger.WindowDestroyed, ctx, 0));
        Assert.Single(engine.Match(AutomationTrigger.UserIdle, ctx, 0));
    }

    [Fact]
    public void NoConditions_FireOnEmptyContext()
    {
        var engine = Engine(Rule("switch", trigger: "desktop-switched"));
        var fired = engine.Match(AutomationTrigger.DesktopSwitched, Empty, 0);
        Assert.Single(fired);
    }

    [Fact]
    public void Cooldown_DefaultsTo1000msAndSuppressesWithinTheWindow()
    {
        var engine = Engine(Rule("r", actions: Action("run-command", command: "x")));

        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, Empty, 0));
        Assert.Empty(engine.Match(AutomationTrigger.WindowFocused, Empty, 999));
        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, Empty, 1000));
    }

    [Fact]
    public void CooldownZero_FiresEveryTime()
    {
        var rule = Rule("r", actions: Action("run-command", command: "x"));
        rule.CooldownMs = 0;
        var engine = Engine(rule);

        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, Empty, 0));
        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, Empty, 0));
    }

    [Fact]
    public void CooldownIsPerRuleName()
    {
        var engine = Engine(
            Rule("a", actions: Action("run-command", command: "x")),
            Rule("b", actions: Action("run-command", command: "y")));

        var fired = engine.Match(AutomationTrigger.WindowFocused, Empty, 0);
        Assert.Equal(2, fired.Count);
        Assert.Empty(engine.Match(AutomationTrigger.WindowFocused, Empty, 100));
    }

    [Fact]
    public void ChainDepth_BlocksMatchingAtTheLimitAndUnwindsCleanly()
    {
        var engine = Engine(Rule("r", actions: Action("run-command", command: "x")));

        Assert.True(engine.BeginActionChain());   // depth 1
        Assert.True(engine.BeginActionChain());   // depth 2
        Assert.True(engine.BeginActionChain());   // depth 3 = MaxChainDepth
        Assert.False(engine.BeginActionChain());  // limit reached
        Assert.Equal(AutomationEngine.MaxChainDepth, engine.ChainDepth);

        // At the depth limit Match goes silent — that is the loop breaker.
        Assert.Empty(engine.Match(AutomationTrigger.WindowFocused, Empty, 0));

        engine.EndActionChain();
        engine.EndActionChain();
        engine.EndActionChain();
        Assert.Equal(0, engine.ChainDepth);
        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, Empty, 0));

        // EndActionChain below zero must not corrupt the counter.
        engine.EndActionChain();
        Assert.Equal(0, engine.ChainDepth);
    }

    [Fact]
    public void NestedChains_AllowAtMostThreeLevels()
    {
        // Cooldown 0 so repeated matches at the same clock value are not
        // suppressed — this test is about the depth gate alone.
        var l1 = Rule("l1", actions: Action("run-command", command: "a")); l1.CooldownMs = 0;
        var l2 = Rule("l2", actions: Action("run-command", command: "b")); l2.CooldownMs = 0;
        var l3 = Rule("l3", actions: Action("run-command", command: "c")); l3.CooldownMs = 0;
        var engine = Engine(l1, l2, l3);

        // Mirrors the service: match -> begin chain -> actions raise events.
        Assert.True(engine.BeginActionChain());                       // level 1
        Assert.Equal(3, engine.Match(AutomationTrigger.WindowFocused, Empty, 0).Count);
        Assert.True(engine.BeginActionChain());                       // level 2
        Assert.Equal(3, engine.Match(AutomationTrigger.WindowFocused, Empty, 0).Count);
        Assert.True(engine.BeginActionChain());                       // level 3
        Assert.Empty(engine.Match(AutomationTrigger.WindowFocused, Empty, 0)); // depth 3 = quiet
    }

    [Fact]
    public void InvalidRules_AreDroppedNotExecuted()
    {
        var nullActions = new AutomationRule { Name = "null-actions", Trigger = "window-focused" };
        nullActions.Actions = null!;

        var emptyActions = new AutomationRule { Name = "empty-actions", Trigger = "window-focused" };

        var engine = Engine(
            Rule(""),                                       // blank name
            Rule("bad-trigger", trigger: "teleport"),       // unknown trigger
            nullActions,
            emptyActions,                                   // no actions at all
            Rule("bad-action", actions: Action("dance")),   // unknown action kind
            Rule("good", actions: Action("run-command", command: "x")));

        Assert.Single(engine.Rules);
        Assert.Equal("good", engine.Rules[0].Name);
    }

    [Fact]
    public void IdleMinutesAndCooldown_AreClampedToSaneValues()
    {
        var rule = Rule("r", actions: Action("run-command", command: "x"));
        rule.IdleMinutes = 0;
        rule.CooldownMs = -5;
        var engine = Engine(rule);

        Assert.Equal(1, engine.Rules[0].IdleMinutes);
        Assert.Equal(0, engine.Rules[0].CooldownMs);
    }

    [Fact]
    public void Reset_ClearsCooldownsAndDepth()
    {
        var engine = Engine(Rule("r", actions: Action("run-command", command: "x")));
        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, Empty, 0));
        engine.BeginActionChain();

        engine.Reset();

        Assert.Equal(0, engine.ChainDepth);
        Assert.Single(engine.Match(AutomationTrigger.WindowFocused, Empty, 0));
    }
}

/// <summary>
/// automation_rules.json store behaviour: missing file, round-trip,
/// case-insensitive parsing and the malformed-JSON-keeps-last-valid rule.
/// </summary>
public sealed class AutomationRulesStoreTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "automation_store_tests_" + Guid.NewGuid().ToString("N"));

    public AutomationRulesStoreTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    [Fact]
    public void MissingFile_YieldsEmptyRules()
    {
        var store = new AutomationRulesStore(_tempDir);
        store.Load();
        Assert.Empty(store.Rules);
    }

    [Fact]
    public void RoundTrip_ReadsEveryFieldAndAppliesDefaults()
    {
        File.WriteAllText(Path.Combine(_tempDir, "automation_rules.json"), """
        [
          {
            "name": "game mode",
            "trigger": "fullscreen-entered",
            "process": "game*",
            "idleMinutes": 7,
            "cooldownMs": 250,
            "actions": [ { "kind": "pause-effects" }, { "kind": "move-workspace", "slot": 3 } ]
          },
          {
            "name": "defaults",
            "trigger": "user-idle",
            "actions": [ { "kind": "run-command", "command": "refresh" } ]
          }
        ]
        """);

        var store = new AutomationRulesStore(_tempDir);
        store.Load();

        Assert.Equal(2, store.Rules.Count);
        var game = store.Rules[0];
        Assert.Equal("game mode", game.Name);
        Assert.True(AutomationKinds.TryParseTrigger(game.Trigger, out AutomationTrigger trigger));
        Assert.Equal(AutomationTrigger.FullscreenEntered, trigger);
        Assert.Equal("game*", game.Process);
        Assert.Equal(7, game.IdleMinutes);
        Assert.Equal(250, game.CooldownMs);
        Assert.Equal(2, game.Actions.Count);
        Assert.True(game.Actions[1].TryGetKind(out AutomationActionKind kind));
        Assert.Equal(AutomationActionKind.MoveWorkspace, kind);
        Assert.Equal(3, game.Actions[1].Slot);

        // Absent optional fields fall back to the documented defaults.
        Assert.Equal(AutomationRule.DefaultIdleMinutes, store.Rules[1].IdleMinutes);
        Assert.Equal(AutomationRule.DefaultCooldownMs, store.Rules[1].CooldownMs);
        Assert.Null(store.Rules[1].Process);
        Assert.Null(store.Rules[1].Title);
    }

    [Fact]
    public void PropertyNames_AreCaseInsensitive()
    {
        File.WriteAllText(Path.Combine(_tempDir, "automation_rules.json"), """
        [ { "NAME": "caps", "TRIGGER": "Window-Focused",
            "actions": [ { "KIND": "run-command", "COMMAND": "refresh" } ] } ]
        """);

        var store = new AutomationRulesStore(_tempDir);
        store.Load();

        Assert.Single(store.Rules);
        Assert.Equal("caps", store.Rules[0].Name);
        Assert.True(AutomationKinds.TryParseTrigger(store.Rules[0].Trigger, out AutomationTrigger t));
        Assert.Equal(AutomationTrigger.WindowFocused, t);
    }

    [Fact]
    public void BrokenJson_KeepsTheLastValidRules()
    {
        File.WriteAllText(Path.Combine(_tempDir, "automation_rules.json"), """
        [ { "name": "keep", "trigger": "window-focused",
            "actions": [ { "kind": "run-command", "command": "x" } ] } ]
        """);

        var store = new AutomationRulesStore(_tempDir);
        store.Load();
        Assert.Single(store.Rules);

        File.WriteAllText(Path.Combine(_tempDir, "automation_rules.json"), "{ not json at all");
        store.Load();
        Assert.Single(store.Rules);
        Assert.Equal("keep", store.Rules[0].Name);
    }
}

/// <summary>Rule/action builders shared by both automation test classes.</summary>
internal static class AutomationTestData
{
    public static AutomationRule Rule(string name = "r", string trigger = "window-focused",
        string? process = null, string? title = null, params AutomationAction[] actions)
    {
        var rule = new AutomationRule
        {
            Name = name,
            Trigger = trigger,
            Process = process,
            Title = title,
        };
        // A rule without actions is invalid by design; tests that only care
        // about matching get a harmless default instead.
        if (actions.Length == 0) rule.Actions.Add(Action("run-command", command: "noop"));
        else rule.Actions.AddRange(actions);
        return rule;
    }

    public static AutomationAction Action(string kind,
        int slot = 0, int monitor = 0, string? name = null, string? exe = null,
        string? process = null, string? command = null, double? opacity = null,
        bool? enabled = null) => new()
    {
        Kind = kind,
        Slot = slot,
        Monitor = monitor,
        Name = name,
        Exe = exe,
        Process = process,
        Command = command,
        Opacity = opacity,
        Enabled = enabled,
    };
}

/// <summary>
/// Service-level tests for the step-23 automation: event sources feed the
/// engine, engine matches run actions against the live fakes (workspace
/// moves, monitor clamping, camera jumps, EcoQoS, dim override, edge-pan
/// pause, launch/suspend, commands), the fullscreen and idle polls gate
/// correctly, hot reload survives broken JSON and Dispose hands back a
/// held dim override.
/// </summary>
public sealed class AutomationServiceTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "automation_service_tests_" + Guid.NewGuid().ToString("N"));
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeScreens _screens = new();
    private readonly FakeClock _clock = new(1000);
    private readonly FakeProcessLauncher _launcher = new();
    private readonly FakeSnapshotCapture _capture = new();
    private readonly FakeProcessThrottleApi _throttleApi = new();
    private readonly FakeVirtualDesktops _vds = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowRulesStore _rules;
    private readonly WindowManager _wm;
    private readonly WindowGestureCoordinator _coordinator;
    private readonly EdgePanService _edgePan;
    private readonly WindowPositionStore _positions;
    private readonly WorkspaceManager _workspaces;
    private readonly SuspendService _suspend;
    private readonly SceneStore _scenes;
    private readonly SceneService _sceneService;
    private readonly EcoQosService _eco;
    private readonly FocusPulseService _focusPulse;
    private readonly AutomationRulesStore _rulesStore;
    private readonly AutomationService _service;
    private readonly List<string?> _commands = new();
    private readonly List<string> _logs = new();
    private long _idleMs;

    private int _nextHandle = 1000;
    private uint _nextPid = 1;

    public AutomationServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _rules = new WindowRulesStore(_tempDir);
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock, _vds,
            useAsyncProjection: false);
        _coordinator = new WindowGestureCoordinator(
            _canvas, _wm, _input, _metadata, _rules, _api, _screens, () => false);
        _edgePan = new EdgePanService(
            _canvas, _wm, _screens, _config, _input, _coordinator, _clock,
            cursorReader: () => (10, 10));
        _positions = new WindowPositionStore(_tempDir);
        _workspaces = new WorkspaceManager(_canvas, _wm, _input, _screens, _config,
            positions: _positions);
        _suspend = new SuspendService(_canvas, _api, _metadata, null,
            new SessionStore(_tempDir), _capture, _launcher, _config);
        _scenes = new SceneStore(_tempDir);
        _scenes.Load();
        _sceneService = new SceneService(_scenes, _canvas, _api, _workspaces, _suspend,
            _launcher, _wm);
        _eco = new EcoQosService(_canvas, _api, _screens, _config, _throttleApi, _clock);
        _focusPulse = new FocusPulseService(_canvas, _api, _screens, _config, _input, _clock);
        _rulesStore = new AutomationRulesStore(_tempDir);
        _service = new AutomationService(_canvas, _api, _wm, _input, _screens, _config,
            _workspaces, _sceneService, _suspend, _eco, _edgePan, _launcher,
            virtualDesktops: _vds, clock: _clock, idleMsReader: () => _idleMs,
            command: id => _commands.Add(id), log: msg => _logs.Add(msg),
            rules: _rulesStore, focusPulse: _focusPulse);
    }

    public void Dispose()
    {
        _service.Dispose();
        _focusPulse.Dispose();
        _eco.Dispose();
        _edgePan.Dispose();
        _coordinator.Dispose();
        _workspaces.Dispose();
        _wm.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    /// <summary>
    /// Registers a window in both the api and the canvas — the shape every
    /// other service test uses.
    /// </summary>
    private IntPtr AddTrackedWindow(string processName, string title, double x, double y,
        double w = 300, double h = 200, bool pinned = false)
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        uint pid = _nextPid++;
        _api.AddWindow(hWnd, (int)x, (int)y, (int)w, (int)h, pid: pid, title: title);
        _api.Processes[pid] = (processName + ".exe", @"C:\" + processName + ".exe");
        _canvas.SetWindow(hWnd, x, y, w, h);
        if (pinned) _canvas.SetPinnedToScreen(hWnd, true);
        return hWnd;
    }

    private string RulesPath => Path.Combine(_tempDir, "automation_rules.json");

    private void ApplyRules(params AutomationRule[] rules)
    {
        File.WriteAllText(RulesPath,
            System.Text.Json.JsonSerializer.Serialize(rules));
        _service.Reload();
    }

    [Fact]
    public void FocusRule_MovesWindowToTheWorkspaceZone()
    {
        IntPtr hWnd = AddTrackedWindow("app", "Main", 100, 100);
        ApplyRules(AutomationTestData.Rule("move", process: "app*",
            actions: AutomationTestData.Action("move-workspace", slot: 2)));

        _input.RaiseWindowFocused(hWnd);

        var zone = _workspaces.Zone(2);
        Assert.Equal(zone.X, _canvas.Windows[hWnd].X);
        Assert.Equal(zone.Y, _canvas.Windows[hWnd].Y);
    }

    [Fact]
    public void RegistrationRule_CooldownSuppressesRapidRepeats()
    {
        ApplyRules(AutomationTestData.Rule("reg", trigger: "window-registered",
            actions: AutomationTestData.Action("run-command", command: "refresh")));

        _wm.RegisterWindow(AddTrackedWindow("app", "A", 0, 0));
        Assert.Single(_commands);

        // Same rule, same trigger, inside the default 1000ms cooldown.
        _wm.RegisterWindow(AddTrackedWindow("app", "B", 400, 0));
        Assert.Single(_commands);

        _clock.Now += 2000;
        _wm.RegisterWindow(AddTrackedWindow("app", "C", 800, 0));
        Assert.Equal(2, _commands.Count);
    }

    [Fact]
    public void FullscreenEnterPausesEffectsAndExitResumesThem()
    {
        IntPtr hWnd = AddTrackedWindow("game", "Game", 0, 0, w: 1920, h: 1080);
        ApplyRules(
            AutomationTestData.Rule("fs-in", trigger: "fullscreen-entered",
                actions: AutomationTestData.Action("pause-effects")),
            AutomationTestData.Rule("fs-out", trigger: "fullscreen-exited",
                actions: AutomationTestData.Action("resume-effects")));

        _service.PollFullscreen();
        Assert.True(_service.IsEffectsPaused);
        Assert.True(_edgePan.IsPaused);

        // Shrink below the monitor bounds: the exit transition restores.
        _api.AddWindow(hWnd, 0, 0, 1900, 1000, pid: (uint)(_nextPid - 1), title: "Game");
        _service.PollFullscreen();
        Assert.False(_service.IsEffectsPaused);
        Assert.False(_edgePan.IsPaused);
    }

    [Fact]
    public void MaximizedWindowDoesNotCountAsFullscreen()
    {
        // 1920x1040 is the working area — a maximized window stops there
        // and must not trip the game-mode triggers.
        AddTrackedWindow("game", "Game", 0, 0, w: 1920, h: 1040);
        ApplyRules(AutomationTestData.Rule("fs-in", trigger: "fullscreen-entered",
            actions: AutomationTestData.Action("pause-effects")));

        _service.PollFullscreen();
        Assert.False(_service.IsEffectsPaused);
    }

    [Fact]
    public void IdleRuleFiresOncePerEpisodeAndRearmsBelowThreshold()
    {
        var rule = AutomationTestData.Rule("idle", trigger: "user-idle",
            actions: AutomationTestData.Action("run-command", command: "eco-check"));
        rule.IdleMinutes = 1;
        ApplyRules(rule);

        _idleMs = 59_000;
        _service.PollIdle();
        Assert.Empty(_commands);

        _idleMs = 61_000;
        _service.PollIdle();
        Assert.Single(_commands);

        // Still idle: one fire per episode, not per poll.
        _service.PollIdle();
        Assert.Single(_commands);

        // User activity drops the idle time: the rule re-arms.
        _idleMs = 0;
        _service.PollIdle();
        Assert.Single(_commands);

        _clock.Now += 5000;   // past the default cooldown
        _idleMs = 61_000;
        _service.PollIdle();
        Assert.Equal(2, _commands.Count);
    }

    [Fact]
    public void SuspendAppActionClosesOnlyTheListedProcess()
    {
        IntPtr app = AddTrackedWindow("app", "Main", 100, 100);
        IntPtr other = AddTrackedWindow("other", "Log", 500, 100);
        ApplyRules(AutomationTestData.Rule("sus", process: "app*",
            actions: AutomationTestData.Action("suspend-app", process: "OTHER.EXE")));

        _input.RaiseWindowFocused(app);

        Assert.Contains(other, _api.ClosedWindows);
        Assert.DoesNotContain(app, _api.ClosedWindows);
    }

    [Fact]
    public void LaunchAppActionLaunchesAndLogsFailures()
    {
        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);
        _launcher.Fail.Add(@"C:\bad.exe");
        ApplyRules(AutomationTestData.Rule("launch", process: "app*",
            actions: new[]
            {
                AutomationTestData.Action("launch-app", exe: @"C:\ok.exe"),
                AutomationTestData.Action("launch-app", exe: @"C:\bad.exe"),
            }));

        _input.RaiseWindowFocused(hWnd);

        // The fake records the attempt either way; the Fail list is what
        // makes Launch hand back null, which the action logs as a skip.
        Assert.Contains(@"C:\ok.exe", _launcher.Launched);
        Assert.Contains(_logs, msg => msg.Contains("launch skipped"));
    }

    [Fact]
    public void PauseEffectsPausesEdgePanAndResumeRestoresIt()
    {
        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);
        ApplyRules(
            AutomationTestData.Rule("pause", process: "app*",
                actions: AutomationTestData.Action("pause-effects")),
            AutomationTestData.Rule("resume", trigger: "window-destroyed",
                actions: AutomationTestData.Action("resume-effects")));

        _input.RaiseWindowFocused(hWnd);
        Assert.True(_edgePan.IsPaused);
        Assert.True(_focusPulse.IsPaused);

        _input.RaiseWindowDestroyed(hWnd);
        Assert.False(_edgePan.IsPaused);
        Assert.False(_focusPulse.IsPaused);
    }

    [Fact]
    public void OpacityOverrideThenResumeRestoresTheConfiguredValue()
    {
        _config.UnfocusedOpacity = 0.5;
        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);

        ApplyRules(AutomationTestData.Rule("dim", process: "app*",
            actions: AutomationTestData.Action("unfocused-opacity", opacity: 1.0)));
        _input.RaiseWindowFocused(hWnd);
        Assert.Equal(1.0, _config.UnfocusedOpacity);

        ApplyRules(AutomationTestData.Rule("undim", process: "app*",
            actions: AutomationTestData.Action("resume-effects")));
        _input.RaiseWindowFocused(hWnd);
        Assert.Equal(0.5, _config.UnfocusedOpacity);
    }

    [Fact]
    public void DisposeRestoresAHeldOpacityOverride()
    {
        _config.UnfocusedOpacity = 0.5;
        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);
        // No opacity payload = "disable the dim" (1.0).
        ApplyRules(AutomationTestData.Rule("dim", process: "app*",
            actions: AutomationTestData.Action("unfocused-opacity")));

        _input.RaiseWindowFocused(hWnd);
        Assert.Equal(1.0, _config.UnfocusedOpacity);

        _service.Dispose();
        Assert.Equal(0.5, _config.UnfocusedOpacity);
    }

    [Fact]
    public void EcoQosActionFlipsTheConfigFlag()
    {
        _config.EnableEcoQos = true;
        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);
        ApplyRules(AutomationTestData.Rule("eco", process: "app*",
            actions: AutomationTestData.Action("eco-qos", enabled: false)));

        _input.RaiseWindowFocused(hWnd);
        Assert.False(_config.EnableEcoQos);
    }

    [Fact]
    public void BookmarkActionJumpsTheCamera()
    {
        _positions.SaveBookmark("3", "B", 500, 600, 1.0);
        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);
        ApplyRules(AutomationTestData.Rule("bm", process: "app*",
            actions: AutomationTestData.Action("bookmark", slot: 3)));

        _input.RaiseWindowFocused(hWnd);

        Assert.Equal(500.0, _canvas.CamX);
        Assert.Equal(600.0, _canvas.CamY);
    }

    [Fact]
    public void MoveMonitorClampsTheWindowInsideTheTargetMonitor()
    {
        _screens.Bounds.Add(new ScreenRect(1920, 0, 1920, 1080));
        IntPtr hWnd = AddTrackedWindow("app", "Main", 5000, 5000, w: 300, h: 200);
        ApplyRules(AutomationTestData.Rule("mon", process: "app*",
            actions: AutomationTestData.Action("move-monitor", monitor: 1)));

        _input.RaiseWindowFocused(hWnd);

        Assert.Equal(3540.0, _canvas.Windows[hWnd].X);   // 1920 + 1920 - 300
        Assert.Equal(880.0, _canvas.Windows[hWnd].Y);    // 0 + 1080 - 200
    }

    [Fact]
    public void DestroyedRuleFiresWithBestEffortContext()
    {
        ApplyRules(AutomationTestData.Rule("gone", trigger: "window-destroyed",
            actions: AutomationTestData.Action("run-command", command: "cleanup")));

        // Unknown handle: process/title degrade to empty, the unconditioned
        // rule still fires.
        _input.RaiseWindowDestroyed((IntPtr)777);
        Assert.Equal(new[] { "cleanup" }, _commands);
    }

    [Fact]
    public void DesktopSwitchRuleFiresOnVirtualDesktopChange()
    {
        ApplyRules(AutomationTestData.Rule("desk", trigger: "desktop-switched",
            actions: AutomationTestData.Action("run-command", command: "refresh")));

        _vds.SwitchTo(Guid.NewGuid());
        Assert.Equal(new[] { "refresh" }, _commands);
    }

    [Fact]
    public void HotReloadPicksUpNewRulesAndSurvivesBrokenJson()
    {
        Assert.Equal(0, _service.RuleCount);   // no file at construction

        File.WriteAllText(RulesPath, """
        [ { "name": "log-focus", "trigger": "window-focused", "process": "app*",
            "actions": [ { "kind": "run-command", "command": "refresh" } ] },
          { "name": "broken", "trigger": "teleport", "actions": [] } ]
        """);
        _service.Reload();
        Assert.Equal(1, _service.RuleCount);   // the invalid rule was dropped

        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);
        _input.RaiseWindowFocused(hWnd);
        Assert.Equal(new[] { "refresh" }, _commands);

        File.WriteAllText(RulesPath, "{ broken json");
        _service.Reload();
        Assert.Equal(1, _service.RuleCount);   // broken JSON keeps the last valid set
    }
}