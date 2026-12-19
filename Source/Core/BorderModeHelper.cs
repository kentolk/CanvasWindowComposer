using System;

namespace CanvasDesktop;

/// <summary>
/// Step 9.2 pure style bit math for the opt-in minimal border mode. Applied
/// ONLY to windows whose rule explicitly asks for it; <see cref="WindowManager"/>
/// owns the Win32 calls and the per-HWND original-style bookkeeping.
/// </summary>
internal static class BorderModeHelper
{
    public const int WsCaption = (int)WINDOW_STYLE.WS_CAPTION;
    public const int WsThickFrame = (int)WINDOW_STYLE.WS_THICKFRAME;

    /// <summary>True when a rule explicitly asks for the minimal border.</summary>
    public static bool IsMinimalRequest(string? borderMode) =>
        string.Equals(borderMode, "minimal", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the style currently carries a caption bar.</summary>
    public static bool HasCaption(int style) => (style & WsCaption) != 0;

    /// <summary>
    /// The minimal style: WS_CAPTION stripped, WS_THICKFRAME kept when
    /// present (resizable windows keep their resize border). A style without
    /// a caption comes back unchanged.
    /// </summary>
    public static int StripCaption(int style) => style & ~WsCaption;
}