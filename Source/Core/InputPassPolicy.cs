using System;

namespace CanvasDesktop;

/// <summary>
/// Pure decision helper for low-level hook pass-through: given the effective
/// <see cref="WindowRule"/> for a window (null when no rule matched), decides
/// whether a mouse/key combo reaches the target application untouched.
///
/// Semantics: with no matching rule, input always passes (the hooks never
/// change default behaviour). A matching rule blocks only when it explicitly
/// sets PassMouse/PassKeys to false; PassMouseCombos/PassKeyCombos then list
/// the individual combos that still pass through. Combo names are compared
/// case-insensitively and trimmed.
/// </summary>
internal static class InputPassPolicy
{
    /// <summary>
    /// True when a mouse combo (e.g. "left", "alt+middle") should bypass the
    /// hook for the window described by <paramref name="effective"/>.
    /// </summary>
    public static bool ShouldPassMouse(WindowRule? effective, string? combo)
    {
        if (effective is null) return true;
        if (effective.PassMouse == true) return true;
        if (ContainsCombo(effective.PassMouseCombos, combo)) return true;
        return effective.PassMouse != false;
    }

    /// <summary>
    /// True when a key combo (e.g. "ctrl+b", "alt+left") should bypass the
    /// hook for the window described by <paramref name="effective"/>.
    /// </summary>
    public static bool ShouldPassKeys(WindowRule? effective, string? combo)
    {
        if (effective is null) return true;
        if (effective.PassKeys == true) return true;
        if (ContainsCombo(effective.PassKeyCombos, combo)) return true;
        return effective.PassKeys != false;
    }

    /// <summary>
    /// Routing convenience: resolve the effective rule for the window facts,
    /// then decide whether a mouse combo passes through.
    /// </summary>
    public static bool ShouldPassMouse(
        System.Collections.Generic.IReadOnlyList<WindowRule> rules,
        string? processName, string? exePath, string? title, string? combo)
        => ShouldPassMouse(WindowRuleMatcher.ResolveEffective(rules, processName, exePath, title), combo);

    /// <summary>
    /// Routing convenience: resolve the effective rule for the window facts,
    /// then decide whether a key combo passes through.
    /// </summary>
    public static bool ShouldPassKeys(
        System.Collections.Generic.IReadOnlyList<WindowRule> rules,
        string? processName, string? exePath, string? title, string? combo)
        => ShouldPassKeys(WindowRuleMatcher.ResolveEffective(rules, processName, exePath, title), combo);

    /// <summary>
    /// True only when a rule explicitly hands this combo to the application
    /// (PassMouse == true, or the combo is listed in PassMouseCombos). The
    /// Alt+LMB/Alt+RMB gesture coordinator uses this to decide whether the
    /// combo belongs to the app or to the gesture system: no matching rule
    /// (null) means the gesture owns the combo by default.
    /// </summary>
    public static bool ExplicitlyPassesMouse(WindowRule? effective, string? combo) =>
        effective is not null && (effective.PassMouse == true || ContainsCombo(effective.PassMouseCombos, combo));

    private static bool ContainsCombo(string[]? combos, string? combo)
    {
        if (combos is null || combos.Length == 0) return false;

        string? needle = combo?.Trim();
        foreach (string entry in combos)
        {
            if (string.Equals(entry?.Trim(), needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}