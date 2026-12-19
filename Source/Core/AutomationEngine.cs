using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CanvasDesktop;

/// <summary>
/// Events an automation rule can react to (step 23). Window-scoped triggers
/// carry an <see cref="AutomationContext"/>; the rest fire with an empty one.
/// </summary>
internal enum AutomationTrigger
{
    WindowRegistered,
    WindowFocused,
    WindowDestroyed,
    DesktopSwitched,
    FullscreenEntered,
    FullscreenExited,
    AudioStarted,
    AudioStopped,
    UserIdle,
}

/// <summary>What an automation rule does when it fires (step 23).</summary>
internal enum AutomationActionKind
{
    MoveWorkspace,
    MoveMonitor,
    Bookmark,
    Scene,
    EcoQos,
    UnfocusedOpacity,
    PauseEffects,
    ResumeEffects,
    LaunchApp,
    SuspendApp,
    RunCommand,
}

/// <summary>
/// JSON token <-> enum mapping for triggers and action kinds. Tokens are the
/// stable wire format of automation_rules.json; the engine never matches on
/// raw strings itself.
/// </summary>
internal static class AutomationKinds
{
    public static bool TryParseTrigger(string? token, out AutomationTrigger trigger)
    {
        trigger = default;
        if (string.IsNullOrWhiteSpace(token)) return false;

        switch (token.Trim().ToLowerInvariant())
        {
            case "window-registered": trigger = AutomationTrigger.WindowRegistered; return true;
            case "window-focused": trigger = AutomationTrigger.WindowFocused; return true;
            case "window-destroyed": trigger = AutomationTrigger.WindowDestroyed; return true;
            case "desktop-switched": trigger = AutomationTrigger.DesktopSwitched; return true;
            case "fullscreen-entered": trigger = AutomationTrigger.FullscreenEntered; return true;
            case "fullscreen-exited": trigger = AutomationTrigger.FullscreenExited; return true;
            case "audio-started": trigger = AutomationTrigger.AudioStarted; return true;
            case "audio-stopped": trigger = AutomationTrigger.AudioStopped; return true;
            case "user-idle": trigger = AutomationTrigger.UserIdle; return true;
            default: return false;
        }
    }

    public static bool TryParseActionKind(string? token, out AutomationActionKind kind)
    {
        kind = default;
        if (string.IsNullOrWhiteSpace(token)) return false;

        switch (token.Trim().ToLowerInvariant())
        {
            case "move-workspace": kind = AutomationActionKind.MoveWorkspace; return true;
            case "move-monitor": kind = AutomationActionKind.MoveMonitor; return true;
            case "bookmark": kind = AutomationActionKind.Bookmark; return true;
            case "scene": kind = AutomationActionKind.Scene; return true;
            case "eco-qos": kind = AutomationActionKind.EcoQos; return true;
            case "unfocused-opacity": kind = AutomationActionKind.UnfocusedOpacity; return true;
            case "pause-effects": kind = AutomationActionKind.PauseEffects; return true;
            case "resume-effects": kind = AutomationActionKind.ResumeEffects; return true;
            case "launch-app": kind = AutomationActionKind.LaunchApp; return true;
            case "suspend-app": kind = AutomationActionKind.SuspendApp; return true;
            case "run-command": kind = AutomationActionKind.RunCommand; return true;
            default: return false;
        }
    }
}

/// <summary>
/// Window identity a trigger fired for. Process/title are best-effort — a
/// trigger whose window is already gone (or a non-window trigger) carries an
/// empty context, so rules with process/title conditions simply do not match.
/// </summary>
internal readonly record struct AutomationContext(IntPtr HWnd, string? Process, string? Title);

/// <summary>
/// One "event -> actions" rule as it lives in automation_rules.json. The
/// trigger/action tokens stay raw strings for System.Text.Json; the engine
/// parses them once during <see cref="AutomationEngine.SetRules"/> and drops
/// rules that do not parse. <see cref="Process"/>/<see cref="Title"/> reuse
/// the window-rule matching semantics (wildcards, and 'regex:' for titles).
/// </summary>
internal sealed class AutomationRule
{
    public const int DefaultIdleMinutes = 5;
    public const int DefaultCooldownMs = 1000;

    public string Name { get; set; } = "";
    public string Trigger { get; set; } = "";

    /// <summary>Process-name pattern; null/absent = any process.</summary>
    public string? Process { get; set; }

    /// <summary>Title pattern; null/absent = any title. Supports 'regex:'.</summary>
    public string? Title { get; set; }

    /// <summary>Idle threshold for the user-idle trigger, in minutes.</summary>
    public int IdleMinutes { get; set; } = DefaultIdleMinutes;

    /// <summary>Minimum gap between two fires of this rule; 0 disables it.</summary>
    public int CooldownMs { get; set; } = DefaultCooldownMs;

    public List<AutomationAction> Actions { get; set; } = new();

    internal bool TryGetTrigger(out AutomationTrigger trigger) =>
        AutomationKinds.TryParseTrigger(Trigger, out trigger);

    /// <summary>A rule only runs when its name, trigger and every action parse.</summary>
    internal bool IsValid =>
        !string.IsNullOrWhiteSpace(Name) &&
        TryGetTrigger(out _) &&
        // "actions": null in JSON must not throw — it reads as invalid.
        Actions is { Count: > 0 } &&
        Actions.TrueForAll(action => action is not null && action.IsValid);
}

/// <summary>
/// One action of an automation rule. Payload fields stay zero/null for kinds
/// that do not use them; <see cref="Opacity"/> null means "disable the dim"
/// (1.0) for the unfocused-opacity kind.
/// </summary>
internal sealed class AutomationAction
{
    public string Kind { get; set; } = "";

    /// <summary>move-workspace / bookmark: 1-based slot.</summary>
    public int Slot { get; set; }

    /// <summary>move-monitor: 0-based index into IScreens.AllBounds.</summary>
    public int Monitor { get; set; }

    /// <summary>scene name / launch path hint.</summary>
    public string? Name { get; set; }

    /// <summary>launch-app: executable path.</summary>
    public string? Exe { get; set; }

    /// <summary>suspend-app: process name (".exe" optional).</summary>
    public string? Process { get; set; }

    /// <summary>run-command: a LauncherCommands id.</summary>
    public string? Command { get; set; }

    /// <summary>unfocused-opacity: temporary layered alpha (null = 1.0).</summary>
    public double? Opacity { get; set; }

    /// <summary>eco-qos: throttle on/off (null = on).</summary>
    public bool? Enabled { get; set; }

    internal bool TryGetKind(out AutomationActionKind kind) =>
        AutomationKinds.TryParseActionKind(Kind, out kind);

    internal bool IsValid => TryGetKind(out _);
}

/// <summary>
/// Pure event-to-rule matching for the step-23 automation engine: no Win32,
/// no UI, no timers. The service side feeds triggers in, walks the matched
/// rules and executes their actions; this class decides scope (trigger +
/// AND-conditions), enforces the loop guards (per-rule cooldown, action-chain
/// depth limit) and owns the cooldown bookkeeping.
/// </summary>
internal sealed class AutomationEngine
{
    /// <summary>How many action chains may nest before the engine goes quiet.</summary>
    public const int MaxChainDepth = 3;

    private readonly List<AutomationRule> _rules = new();
    private readonly Dictionary<string, long> _lastFired = new(StringComparer.Ordinal);
    private int _chainDepth;

    public IReadOnlyList<AutomationRule> Rules => _rules;

    /// <summary>Replaces the rule set. Invalid rules (blank name, unparseable
    /// trigger, empty or broken action list) are dropped, never executed.</summary>
    public void SetRules(IEnumerable<AutomationRule>? rules)
    {
        _rules.Clear();
        if (rules is null) return;

        foreach (AutomationRule rule in rules)
        {
            if (rule is null || !rule.IsValid) continue;
            if (rule.IdleMinutes < 1) rule.IdleMinutes = 1;
            if (rule.CooldownMs < 0) rule.CooldownMs = 0;
            _rules.Add(rule);
        }
    }

    /// <summary>Current nesting depth of action chains (0 = idle).</summary>
    public int ChainDepth => _chainDepth;

    /// <summary>
    /// Opens a level of the action chain. False when the depth limit is
    /// already reached — the caller must then skip the rule's actions, which
    /// is what breaks event->action->event loops.
    /// </summary>
    public bool BeginActionChain()
    {
        if (_chainDepth >= MaxChainDepth) return false;
        _chainDepth++;
        return true;
    }

    public void EndActionChain()
    {
        if (_chainDepth > 0) _chainDepth--;
    }

    /// <summary>Clears cooldown state (test hook / full reset).</summary>
    public void Reset()
    {
        _lastFired.Clear();
        _chainDepth = 0;
    }

    /// <summary>
    /// Rules whose trigger matches, whose AND-conditions (process/title) the
    /// context satisfies and whose cooldown has elapsed. Each fired rule's
    /// cooldown stamp is updated here; an empty list comes back while the
    /// chain depth limit is reached.
    /// </summary>
    public IReadOnlyList<AutomationRule> Match(
        AutomationTrigger trigger, AutomationContext context, long nowMs)
    {
        if (_chainDepth >= MaxChainDepth) return Array.Empty<AutomationRule>();

        var fired = new List<AutomationRule>();
        foreach (AutomationRule rule in _rules)
        {
            if (!rule.TryGetTrigger(out AutomationTrigger ruleTrigger) ||
                ruleTrigger != trigger)
                continue;

            if (!ConditionsMatch(rule, context)) continue;

            if (_lastFired.TryGetValue(rule.Name, out long last) &&
                nowMs - last < rule.CooldownMs)
                continue;

            _lastFired[rule.Name] = nowMs;
            fired.Add(rule);
        }
        return fired;
    }

    /// <summary>
    /// AND of the optional process/title conditions, matched with the window
    /// rule semantics (wildcards; 'regex:' titles). A null side matched
    /// against an empty context string, so specific patterns simply do not
    /// fire for window-less triggers.
    /// </summary>
    private static bool ConditionsMatch(AutomationRule rule, AutomationContext context)
    {
        if (rule.Process is not null &&
            !WindowRuleMatcher.MatchPattern(rule.Process, context.Process ?? string.Empty))
            return false;

        if (rule.Title is not null &&
            !WindowRuleMatcher.MatchTitle(rule.Title, context.Title ?? string.Empty))
            return false;

        return true;
    }
}

/// <summary>
/// Loads automation_rules.json (step 23) from %APPDATA%\CanvasWindowComposer.
/// Missing file = empty rules; malformed JSON keeps the last valid set;
/// individual rules that do not parse are dropped so one typo cannot silence
/// the whole file.
/// </summary>
internal sealed class AutomationRulesStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private List<AutomationRule> _rules = new();

    public AutomationRulesStore(string? directory = null)
    {
        _filePath = Path.Combine(directory ?? AppConfig.ConfigDir, "automation_rules.json");
    }

    public string FilePath => _filePath;

    public IReadOnlyList<AutomationRule> Rules => _rules;

    /// <summary>Test hook: inject rules without touching the file.</summary>
    public void SetRules(IEnumerable<AutomationRule> rules) => _rules = rules.ToList();

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            _rules = new List<AutomationRule>();
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            _rules = JsonSerializer.Deserialize<List<AutomationRule>>(json, SerializerOptions)
                      ?? new List<AutomationRule>();
        }
        catch (JsonException)
        {
            // Malformed JSON: keep the last valid rules, do not crash.
        }
        catch (IOException)
        {
            // A transient file error must not take down startup or a hot
            // reload — same contract as the sibling stores.
        }
    }
}