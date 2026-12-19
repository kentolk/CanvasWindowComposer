using System;

namespace CanvasDesktop;

/// <summary>
/// Step 9.1: the alpha an unfocused window should carry. Pure decision
/// logic — the caller (WindowManager) owns the Win32 calls and the
/// applied-window bookkeeping.
/// </summary>
internal static class UnfocusedAlphaPolicy
{
    /// <summary>
    /// The layered alpha for an unfocused window, or null when it must be
    /// left alone: the feature is off (opacity >= 1.0), the window is
    /// pinned/screen-fixed, maximized (this codebase's closest detection of
    /// fullscreen — there is no separate fullscreen query), managed by an
    /// explicit per-window Opacity rule, or the computed alpha would be 255.
    /// Clamped to the same [0.1, 1.0] range as <see cref="WindowRule.Opacity"/>.
    /// </summary>
    public static byte? TargetAlpha(
        double unfocusedOpacity, bool pinnedToScreen, bool maximized, bool ruleOpacityApplied)
    {
        if (unfocusedOpacity >= 1.0 || pinnedToScreen || maximized || ruleOpacityApplied)
            return null;

        int alpha = (int)Math.Round(Math.Clamp(unfocusedOpacity, 0.1, 1.0) * 255.0);
        if (alpha >= 255) return null;
        return (byte)Math.Max(alpha, 1);
    }
}