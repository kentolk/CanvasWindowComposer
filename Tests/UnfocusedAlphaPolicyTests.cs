using Xunit;

namespace CanvasDesktop.Tests;

public class UnfocusedAlphaPolicyTests
{
    [Fact]
    public void TargetAlpha_FullOpacityIsOff()
    {
        Assert.Null(UnfocusedAlphaPolicy.TargetAlpha(1.0, false, false, false));
        Assert.Null(UnfocusedAlphaPolicy.TargetAlpha(1.5, false, false, false));
    }

    [Fact]
    public void TargetAlpha_SkipsPinnedAndMaximizedAndRuleOpacity()
    {
        Assert.Null(UnfocusedAlphaPolicy.TargetAlpha(0.8, true, false, false));
        Assert.Null(UnfocusedAlphaPolicy.TargetAlpha(0.8, false, true, false));
        Assert.Null(UnfocusedAlphaPolicy.TargetAlpha(0.8, false, false, true));
    }

    [Fact]
    public void TargetAlpha_ComputesRoundedAlpha()
    {
        // 0.8 * 255 = 204.
        Assert.Equal((byte)204, UnfocusedAlphaPolicy.TargetAlpha(0.8, false, false, false));
        // 0.5 * 255 = 127.5 rounds to 128.
        Assert.Equal((byte)128, UnfocusedAlphaPolicy.TargetAlpha(0.5, false, false, false));
    }

    [Fact]
    public void TargetAlpha_ClampsToRuleRange()
    {
        // Below 0.1 clamps up to the rule range floor: 0.1 * 255 = 25.5 -> 26.
        Assert.Equal((byte)26, UnfocusedAlphaPolicy.TargetAlpha(0.05, false, false, false));
        // Exactly 0.1 stays a valid dim.
        Assert.Equal((byte)26, UnfocusedAlphaPolicy.TargetAlpha(0.1, false, false, false));
    }

    [Fact]
    public void TargetAlpha_NeverReturnsFullyOpaque()
    {
        // 0.999 * 255 rounds to 255 -> the window needs no dim at all.
        Assert.Null(UnfocusedAlphaPolicy.TargetAlpha(0.999, false, false, false));
    }
}