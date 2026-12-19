using Xunit;

namespace CanvasDesktop.Tests;

public class FocusFollowPolicyTests
{
    // ==================== ELIGIBILITY ====================

    [Fact]
    public void Eligible_OverviewHiddenAndNoExclusions()
    {
        Assert.True(FocusFollowPolicy.Eligible(overviewHidden: true, isFixedWidget: false, passMouseRule: false));
    }

    [Fact]
    public void Eligible_SkipsWhileOverviewOpen()
    {
        Assert.False(FocusFollowPolicy.Eligible(overviewHidden: false, isFixedWidget: false, passMouseRule: false));
    }

    [Fact]
    public void Eligible_SkipsFixedWidgetsAndPassMouseWindows()
    {
        Assert.False(FocusFollowPolicy.Eligible(overviewHidden: true, isFixedWidget: true, passMouseRule: false));
        Assert.False(FocusFollowPolicy.Eligible(overviewHidden: true, isFixedWidget: false, passMouseRule: true));
        Assert.False(FocusFollowPolicy.Eligible(overviewHidden: false, isFixedWidget: true, passMouseRule: true));
    }

    // ==================== DWELL ====================

    [Fact]
    public void Dwell_NewCandidateNeedsFullDwell()
    {
        var tracker = new FocusDwellTracker();
        var hWnd = (IntPtr)1;

        Assert.False(tracker.Update(hWnd, 1000));
        Assert.False(tracker.Update(hWnd, 1099));
        Assert.True(tracker.Update(hWnd, 1100));
    }

    [Fact]
    public void Dwell_SwitchingCandidateRestarts()
    {
        var tracker = new FocusDwellTracker();
        var a = (IntPtr)1;
        var b = (IntPtr)2;

        Assert.False(tracker.Update(a, 1000));
        Assert.False(tracker.Update(a, 1080));
        Assert.False(tracker.Update(b, 1090));   // candidate switched
        Assert.False(tracker.Update(a, 1100));   // and switched back: dwell restarts
        Assert.False(tracker.Update(b, 1189));   // switched to b again: restart
        Assert.False(tracker.Update(b, 1288));
        Assert.True(tracker.Update(b, 1289));
    }

    [Fact]
    public void Dwell_ZeroWindowAndResetClear()
    {
        var tracker = new FocusDwellTracker();
        var hWnd = (IntPtr)1;

        Assert.False(tracker.Update(hWnd, 1000));
        tracker.Update(IntPtr.Zero, 1050);
        Assert.False(tracker.Update(hWnd, 1060)); // restarted by the zero hit

        Assert.False(tracker.Update(hWnd, 1070));
        tracker.Reset();
        Assert.False(tracker.Update(hWnd, 1080)); // full dwell required again
        Assert.True(tracker.Update(hWnd, 1180));
    }

    [Fact]
    public void Dwell_CustomDuration()
    {
        var tracker = new FocusDwellTracker();
        var hWnd = (IntPtr)7;

        Assert.False(tracker.Update(hWnd, 0, dwellMs: 250));
        Assert.False(tracker.Update(hWnd, 249, dwellMs: 250));
        Assert.True(tracker.Update(hWnd, 250, dwellMs: 250));
    }
}