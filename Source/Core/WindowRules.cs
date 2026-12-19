using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CanvasDesktop;

/// <summary>
/// Declarative per-window rule: optional match fields (logical AND,
/// case-insensitive) plus nullable behavior overrides. Pure model, no Win32.
/// </summary>
internal sealed class WindowRule
{
    // ---- Match fields (null = field does not constrain) ----

    /// <summary>Exact process name or wildcard pattern (* ?).</summary>
    public string? ProcessName { get; set; }

    /// <summary>Case-insensitive substring the executable path must contain.</summary>
    public string? ExePathContains { get; set; }

    /// <summary>Wildcard pattern, or 'regex:&lt;pattern&gt;' (100ms match timeout).</summary>
    public string? TitlePattern { get; set; }

    // ---- Behavior fields (null = inherit; later matching rules override) ----

    public bool? PassMouse { get; set; }
    public string[]? PassMouseCombos { get; set; }
    public bool? PassKeys { get; set; }
    public string[]? PassKeyCombos { get; set; }
    public bool? Pinned { get; set; }

    /// <summary>'none' | 'fixed' | 'movable'.</summary>
    public string? Widget { get; set; }

    public string? Output { get; set; }
    public string? Position { get; set; }
    public string? Size { get; set; }

    private double? _opacity;

    /// <summary>Clamped to [0.1, 1.0] on assignment.</summary>
    public double? Opacity
    {
        get => _opacity;
        set => _opacity = value.HasValue ? Math.Clamp(value.Value, 0.1, 1.0) : null;
    }

    /// <summary>'default' | 'minimal'.</summary>
    public string? BorderMode { get; set; }

    /// <summary>'default' | 'auto'.</summary>
    public string? Placement { get; set; }

    /// <summary>
    /// True keeps the window's process out of the EcoQoS throttle (step 20):
    /// when ANY window of a process carries an excluding rule, the whole
    /// process is protected while that window is tracked. The step-26
    /// auto-suspend sweep reuses this exclusion for its own protection.
    /// </summary>
    public bool? EcoQosExclude { get; set; }

    /// <summary>
    /// Companion link (step 26): process name (wildcards allowed) of the
    /// reference window to pull next to this one when this window registers.
    /// </summary>
    public string? CompanionProcess { get; set; }

    /// <summary>
    /// Companion link (step 26): executable to launch when no companion
    /// window is tracked yet; the window it opens lands next to this one.
    /// Optional — pull-only when absent.
    /// </summary>
    public string? CompanionExe { get; set; }
}

/// <summary>
/// Pure matching and merge logic for <see cref="WindowRule"/>.
/// </summary>
internal static class WindowRuleMatcher
{
    private const int RegexTimeoutMs = 100;

    /// <summary>
    /// True when every non-null match field of <paramref name="rule"/> matches
    /// the given window facts (logical AND, case-insensitive).
    /// </summary>
    public static bool Matches(WindowRule rule, string? processName, string? exePath, string? title)
    {
        if (rule.ProcessName is not null &&
            !MatchPattern(rule.ProcessName, processName ?? string.Empty))
            return false;

        if (rule.ExePathContains is not null &&
            (exePath ?? string.Empty).IndexOf(rule.ExePathContains, StringComparison.OrdinalIgnoreCase) < 0)
            return false;

        if (rule.TitlePattern is not null &&
            !MatchTitle(rule.TitlePattern, title ?? string.Empty))
            return false;

        return true;
    }

    /// <summary>
    /// Merges all rules matching the window facts into one effective rule:
    /// later rules override earlier non-null fields, combo lists merge
    /// deduplicated (first occurrence wins, case-insensitive).
    /// Returns null when no rule matches.
    /// </summary>
    public static WindowRule? ResolveEffective(
        IReadOnlyList<WindowRule> rules, string? processName, string? exePath, string? title)
    {
        WindowRule? effective = null;
        List<string>? mouseCombos = null;
        List<string>? keyCombos = null;

        foreach (WindowRule rule in rules)
        {
            if (!Matches(rule, processName, exePath, title))
                continue;

            effective ??= new WindowRule();
            if (rule.PassMouse.HasValue) effective.PassMouse = rule.PassMouse;
            if (rule.PassKeys.HasValue) effective.PassKeys = rule.PassKeys;
            if (rule.Pinned.HasValue) effective.Pinned = rule.Pinned;
            if (rule.Widget is not null) effective.Widget = rule.Widget;
            if (rule.Output is not null) effective.Output = rule.Output;
            if (rule.Position is not null) effective.Position = rule.Position;
            if (rule.Size is not null) effective.Size = rule.Size;
            if (rule.Opacity.HasValue) effective.Opacity = rule.Opacity;
            if (rule.BorderMode is not null) effective.BorderMode = rule.BorderMode;
            if (rule.Placement is not null) effective.Placement = rule.Placement;
            if (rule.EcoQosExclude.HasValue) effective.EcoQosExclude = rule.EcoQosExclude;
            if (rule.CompanionProcess is not null) effective.CompanionProcess = rule.CompanionProcess;
            if (rule.CompanionExe is not null) effective.CompanionExe = rule.CompanionExe;

            MergeCombos(ref mouseCombos, rule.PassMouseCombos);
            MergeCombos(ref keyCombos, rule.PassKeyCombos);
        }

        if (effective is null)
            return null;

        effective.PassMouseCombos = mouseCombos?.ToArray();
        effective.PassKeyCombos = keyCombos?.ToArray();
        return effective;
    }

    /// <summary>
    /// Case-insensitive wildcard match supporting '*' and '?'.
    /// </summary>
    internal static bool WildcardMatch(string pattern, string input)
    {
        int p = 0, i = 0;
        int starP = -1, starI = 0;

        while (i < input.Length)
        {
            if (p < pattern.Length &&
                (pattern[p] == '?' ||
                 char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(input[i])))
            {
                p++; i++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                starP = p; p++; starI = i;
            }
            else if (starP >= 0)
            {
                p = starP + 1;
                i = ++starI;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;

        return p == pattern.Length;
    }

    // Internal so the step-23 automation rules reuse the exact same
    // wildcard/regex matching semantics as window rules.
    internal static bool MatchPattern(string pattern, string input)
    {
        if (pattern.Any(c => c == '*' || c == '?'))
            return WildcardMatch(pattern, input);

        return string.Equals(pattern, input, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchTitle(string pattern, string input)
    {
        if (pattern.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
        {
            string body = pattern.Substring("regex:".Length);
            try
            {
                var regex = new Regex(
                    body, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(RegexTimeoutMs));
                return regex.IsMatch(input);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                // Invalid regex syntax: treat as non-match, never crash.
                return false;
            }
        }

        return MatchPattern(pattern, input);
    }

    private static void MergeCombos(ref List<string>? target, string[]? additions)
    {
        if (additions is null)
            return;

        target ??= new List<string>();
        foreach (string combo in additions)
        {
            if (!target.Any(c => string.Equals(c, combo, StringComparison.OrdinalIgnoreCase)))
                target.Add(combo);
        }
    }
}

/// <summary>
/// Loads/saves window_rules.json next to config.ini. Missing file = empty
/// rules; malformed JSON keeps the last valid rules without crashing.
/// </summary>
internal sealed class WindowRulesStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private List<WindowRule> _rules = new();

    public WindowRulesStore(string? directory = null)
    {
        _filePath = Path.Combine(directory ?? AppConfig.ConfigDir, "window_rules.json");
    }

    public string FilePath => _filePath;

    public IReadOnlyList<WindowRule> Rules => _rules;

    public void SetRules(IEnumerable<WindowRule> rules) => _rules = rules.ToList();

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            _rules = new List<WindowRule>();
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            _rules = JsonSerializer.Deserialize<List<WindowRule>>(json, SerializerOptions)
                      ?? new List<WindowRule>();
        }
        catch (JsonException)
        {
            // Malformed JSON: keep the last valid rules, do not crash.
        }
        catch (IOException)
        {
            // A transient file error (AV scan, sync client holding the file)
            // must not take down startup or a hot reload — same contract as
            // the sibling stores.
        }
    }

    public void Save()
    {
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_rules, SerializerOptions));
    }
}