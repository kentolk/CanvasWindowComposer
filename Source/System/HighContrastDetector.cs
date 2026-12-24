using System;

namespace CanvasDesktop;

/// <summary>
/// Reads the system-wide Windows High Contrast mode via SPI_GETHIGHCONTRAST.
/// Overlays dim secondary text and chrome through alpha; under a high-contrast
/// theme that dimming becomes a contrast risk, so <see cref="OverlayPalette"/>
/// brightens its dim tokens and forces full opacity while HC is on.
///
/// Read once at startup (TrayApp ctor) — like the mouse-curve settings, live
/// WM_SETTINGCHANGE tracking is deliberately out of scope.
/// </summary>
internal static class HighContrastDetector
{
    // Win32 constants (same pattern as MouseCurveScaler: cast the raw SPI id).
    private const uint SPI_GETHIGHCONTRAST = 0x0042;
    private const uint HCF_HIGHCONTRASTON = 0x1;

    public static unsafe bool IsHighContrastOn()
    {
        // HIGHCONTRAST struct: DWORD cbSize, DWORD fFlags. cbSize must be
        // filled in or the API fails with ERROR_INVALID_PARAMETER.
        int* spiParams = stackalloc int[2];
        spiParams[0] = 2 * sizeof(int);
        if (!PInvoke.SystemParametersInfo((SYSTEM_PARAMETERS_INFO_ACTION)SPI_GETHIGHCONTRAST, 0, spiParams, 0))
            return false;
        return FlagsIndicateHighContrast(spiParams[1]);
    }

    /// <summary>Pure testable core: the fFlags bit that means HC is on.</summary>
    public static bool FlagsIndicateHighContrast(int fFlags) =>
        (fFlags & (int)HCF_HIGHCONTRASTON) != 0;
}