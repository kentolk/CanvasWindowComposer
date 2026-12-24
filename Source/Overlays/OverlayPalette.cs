using System.Drawing;

namespace CanvasDesktop;

/// <summary>
/// Shared surface / text / accent tokens for overlay chrome. Before this, each
/// overlay carried its own magic numbers and drifted into near-duplicate
/// darks — (45,45,45) beside (45,45,48), (228,228,232) beside (235,240,245) —
/// that read as accidental inconsistency rather than a decision. Values are
/// converged one-per-meaning; component-specific accents (selected row,
/// launcher kind badges, the FocusPulse frame) stay local to the component
/// that owns them, and the FocusPulse frame is user-configurable anyway.
/// </summary>
internal static class OverlayPalette
{
    // Surfaces, darkest to lightest.
    public static readonly Color SurfaceBackdrop = Color.FromArgb(15, 15, 15);    // overview base
    public static readonly Color SurfacePanel = Color.FromArgb(30, 30, 30);       // search / portal forms
    public static readonly Color SurfaceStrip = Color.FromArgb(32, 32, 36);       // shade / tab strips
    public static readonly Color SurfaceCard = Color.FromArgb(38, 42, 50);        // ghost-card tint
    public static readonly Color SurfaceList = Color.FromArgb(40, 40, 40);        // search result rows
    public static readonly Color SurfaceInput = Color.FromArgb(45, 45, 45);       // search box, hint label
    public static readonly Color SurfaceToast = Color.FromArgb(45, 45, 48);       // HUD toast
    public static readonly Color SurfaceButton = Color.FromArgb(52, 52, 58);      // strip buttons
    public static readonly Color SurfaceControl = Color.FromArgb(55, 55, 55);     // portal buttons, unchecked pin

    // Text.
    public static readonly Color TextPrimary = Color.FromArgb(228, 228, 232);
    public static readonly Color TextBright = Color.White;
    public static readonly Color TextMuted = Color.FromArgb(150, 150, 158);
    public static readonly Color TextHint = Color.FromArgb(120, 120, 120);
    public static readonly Color TextOnAccent = Color.FromArgb(20, 20, 20);

    // Accents and borders.
    public static readonly Color Accent = Color.FromArgb(70, 105, 190);           // pin checked fill
    public static readonly Color AccentBorder = Color.FromArgb(130, 160, 235);    // pin checked border
    public static readonly Color ButtonBorder = Color.FromArgb(90, 90, 96);
    public static readonly Color CardBand = Color.FromArgb(235, 16, 18, 22);      // ghost-card title band
}