using System.Drawing;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class HighContrastTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]       // other HIGHCONTRAST bits are not the "on" flag
    [InlineData(0x101, true)]
    public void FlagsIndicateHighContrast_ReadsOnlyTheOnBit(int fFlags, bool expected) =>
        Assert.Equal(expected, HighContrastDetector.FlagsIndicateHighContrast(fFlags));

    [Fact]
    public void ConfigureHighContrast_BrightensDimTokens_AndToggleOffRestoresThem()
    {
        Color hintOff = OverlayPalette.TextHint;
        Color mutedOff = OverlayPalette.TextMuted;
        Color borderOff = OverlayPalette.ButtonBorder;
        try
        {
            OverlayPalette.ConfigureHighContrast(true);
            Assert.True(OverlayPalette.TextHint.R > hintOff.R);
            Assert.True(OverlayPalette.TextMuted.R > mutedOff.R);
            Assert.True(OverlayPalette.ButtonBorder.R > borderOff.R);

            OverlayPalette.ConfigureHighContrast(false);
            Assert.Equal(hintOff, OverlayPalette.TextHint);
            Assert.Equal(mutedOff, OverlayPalette.TextMuted);
            Assert.Equal(borderOff, OverlayPalette.ButtonBorder);
        }
        finally
        {
            OverlayPalette.ConfigureHighContrast(false);
        }
    }

    [Fact]
    public void OpacityFor_ForcesFullOpacityUnderHighContrast()
    {
        try
        {
            OverlayPalette.ConfigureHighContrast(false);
            Assert.Equal(0.6, OverlayPalette.OpacityFor(0.6));

            OverlayPalette.ConfigureHighContrast(true);
            Assert.Equal(1.0, OverlayPalette.OpacityFor(0.6));
            Assert.Equal(1.0, OverlayPalette.OpacityFor(0.92));
        }
        finally
        {
            OverlayPalette.ConfigureHighContrast(false);
        }
    }
}