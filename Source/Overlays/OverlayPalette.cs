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

    // Base values of the tokens High Contrast adapts, kept so
    // ConfigureHighContrast can toggle back. Declared first: static
    // initializers run in textual order and the properties below seed
    // from them.
    private static readonly Color BaseTextMuted = Color.FromArgb(150, 150, 158);
    private static readonly Color BaseTextHint = Color.FromArgb(120, 120, 120);
    private static readonly Color BaseButtonBorder = Color.FromArgb(90, 90, 96);

    // Text.
    public static readonly Color TextPrimary = Color.FromArgb(228, 228, 232);
    public static readonly Color TextBright = Color.White;
    public static Color TextMuted { get; private set; } = BaseTextMuted;
    public static Color TextHint { get; private set; } = BaseTextHint;
    public static readonly Color TextOnAccent = Color.FromArgb(20, 20, 20);

    // Accents and borders.
    public static readonly Color Accent = Color.FromArgb(70, 105, 190);           // pin checked fill
    public static readonly Color AccentBorder = Color.FromArgb(130, 160, 235);    // pin checked border
    public static Color ButtonBorder { get; private set; } = BaseButtonBorder;
    public static readonly Color CardBand = Color.FromArgb(235, 16, 18, 22);      // ghost-card title band

    private static bool _highContrast;

    /// <summary>
    /// Switch the dim tokens to their high-contrast variants (or back).
    /// Called once at startup from the SPI_GETHIGHCONTRAST read.
    /// </summary>
    public static void ConfigureHighContrast(bool on)
    {
        _highContrast = on;
        TextHint = on ? Color.FromArgb(205, 205, 205) : BaseTextHint;
        TextMuted = on ? Color.FromArgb(200, 200, 208) : BaseTextMuted;
        ButtonBorder = on ? Color.FromArgb(190, 190, 196) : BaseButtonBorder;
    }

    /// <summary>
    /// Form opacity for overlay chrome. Alpha compositing on top of an
    /// arbitrary canvas defeats a high-contrast theme's guaranteed pairing,
    /// so HC forces fully opaque overlays.
    /// </summary>
    public static double OpacityFor(double opacity) => _highContrast ? 1.0 : opacity;
}