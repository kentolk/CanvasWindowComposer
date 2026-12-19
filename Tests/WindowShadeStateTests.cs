using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class WindowShadePolicyTests
{
    [Fact]
    public void ResolveRegionOwner_OffScreenWithGreedyEnabled_GreedyClipWins()
    {
        Assert.Equal(ShadeRegionOwner.GreedyClip,
            WindowShadePolicy.ResolveRegionOwner(shaded: true, greedyEnabled: true, offScreen: true));
    }

    [Fact]
    public void ResolveRegionOwner_OffScreenGreedyDisabled_ShadedWindowKeepsItsStrip()
    {
        Assert.Equal(ShadeRegionOwner.ShadeStrip,
            WindowShadePolicy.ResolveRegionOwner(shaded: true, greedyEnabled: false, offScreen: true));
    }

    [Fact]
    public void ResolveRegionOwner_OnScreenShaded_ShadeStrip()
    {
        Assert.Equal(ShadeRegionOwner.ShadeStrip,
            WindowShadePolicy.ResolveRegionOwner(shaded: true, greedyEnabled: true, offScreen: false));
    }

    [Fact]
    public void ResolveRegionOwner_NotShaded_None()
    {
        Assert.Equal(ShadeRegionOwner.None,
            WindowShadePolicy.ResolveRegionOwner(shaded: false, greedyEnabled: true, offScreen: false));
        Assert.Equal(ShadeRegionOwner.None,
            WindowShadePolicy.ResolveRegionOwner(shaded: false, greedyEnabled: false, offScreen: true));
    }

    [Fact]
    public void IsEligible_NormalUnpinnedMovableWindow_Yes()
    {
        Assert.True(WindowShadePolicy.IsEligible(
            WindowState.Normal, pinnedToScreen: false, fixedWidget: false, w: 800, h: 600));
    }

    [Fact]
    public void IsEligible_Maximized_No()
    {
        Assert.False(WindowShadePolicy.IsEligible(
            WindowState.Maximized, pinnedToScreen: false, fixedWidget: false, w: 800, h: 600));
    }

    [Fact]
    public void IsEligible_Minimized_No()
    {
        Assert.False(WindowShadePolicy.IsEligible(
            WindowState.Minimized, pinnedToScreen: false, fixedWidget: false, w: 800, h: 600));
    }

    [Fact]
    public void IsEligible_PinnedToScreen_No()
    {
        Assert.False(WindowShadePolicy.IsEligible(
            WindowState.Normal, pinnedToScreen: true, fixedWidget: false, w: 800, h: 600));
    }

    [Fact]
    public void IsEligible_FixedWidget_No()
    {
        Assert.False(WindowShadePolicy.IsEligible(
            WindowState.Normal, pinnedToScreen: false, fixedWidget: true, w: 800, h: 600));
    }

    [Fact]
    public void IsEligible_DegenerateSize_No()
    {
        Assert.False(WindowShadePolicy.IsEligible(
            WindowState.Normal, pinnedToScreen: false, fixedWidget: false, w: 0, h: 600));
        Assert.False(WindowShadePolicy.IsEligible(
            WindowState.Normal, pinnedToScreen: false, fixedWidget: false, w: 800, h: -1));
    }
}

public sealed class WindowShadeStateTests
{
    private static IntPtr H(int n) => (IntPtr)n;

    [Fact]
    public void ToggleShade_EligibleWindow_ShadesItAtTheConfiguredHeight()
    {
        var state = new WindowShadeState();

        bool nowShaded = state.ToggleShade(H(1), eligible: true, stripHeight: 34);

        Assert.True(nowShaded);
        Assert.True(state.IsShaded(H(1)));
        Assert.Equal(34, state.StripHeightOf(H(1)));
        Assert.Equal(1, state.Count);
    }

    [Fact]
    public void ToggleShade_RepeatedCalls_ExpandThenShadeAgain()
    {
        var state = new WindowShadeState();
        state.ToggleShade(H(1), eligible: true, stripHeight: 34);

        Assert.False(state.ToggleShade(H(1), eligible: true, stripHeight: 34));
        Assert.Equal(0, state.Count);
        Assert.True(state.ToggleShade(H(1), eligible: true, stripHeight: 50));
        Assert.Equal(50, state.StripHeightOf(H(1)));
    }

    [Fact]
    public void ToggleShade_Refuses_IneligibleZeroHeightAndZeroHandle()
    {
        var state = new WindowShadeState();

        Assert.False(state.ToggleShade(H(1), eligible: false, stripHeight: 34));
        Assert.False(state.ToggleShade(H(2), eligible: true, stripHeight: 0));
        Assert.False(state.ToggleShade(IntPtr.Zero, eligible: true, stripHeight: 34));
        Assert.Equal(0, state.Count);
    }

    [Fact]
    public void Shade_AlreadyShadedWindow_StaysUnchanged()
    {
        var state = new WindowShadeState();

        Assert.True(state.Shade(H(1), 34));
        Assert.False(state.Shade(H(1), 60)); // idempotent: no height swap
        Assert.Equal(34, state.StripHeightOf(H(1)));
    }

    [Fact]
    public void Unshade_ReportsWhetherTheWindowWasShaded()
    {
        var state = new WindowShadeState();
        state.Shade(H(1), 34);

        Assert.True(state.Unshade(H(1)));
        Assert.False(state.Unshade(H(1)));
        Assert.Equal(0, state.StripHeightOf(H(1)));
    }

    [Fact]
    public void ExpandAll_ReturnsExactlyWhatItCleared()
    {
        var state = new WindowShadeState();
        state.Shade(H(1), 34);
        state.Shade(H(2), 34);

        List<IntPtr> cleared = state.ExpandAll();

        Assert.Equal(2, cleared.Count);
        Assert.Contains(H(1), cleared);
        Assert.Contains(H(2), cleared);
        Assert.Equal(0, state.Count);
        Assert.Empty(state.ExpandAll());
    }

    [Fact]
    public void PruneDead_DropsAndReturnsTheDeadWindows()
    {
        var state = new WindowShadeState();
        state.Shade(H(1), 34);
        state.Shade(H(2), 34);

        List<IntPtr> dead = state.PruneDead(h => h != H(1));

        Assert.Equal(new[] { H(1) }, dead);
        Assert.False(state.IsShaded(H(1)));
        Assert.True(state.IsShaded(H(2)));
    }
}