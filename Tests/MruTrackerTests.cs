using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class MruTrackerTests
{
    [Fact]
    public void FrontChanged_MovesWindowToTheFrontAndCycleCommitsSelection()
    {
        var canvas = new Canvas();
        canvas.SetWindow((IntPtr)1, 0, 0, 100, 100);
        canvas.SetWindow((IntPtr)2, 200, 0, 100, 100);
        using var tracker = new MruTracker(canvas);

        canvas.BringToForeground((IntPtr)1);
        tracker.BeginCycle();
        Assert.Equal((IntPtr)1, tracker.CurrentSelection);
        Assert.Equal((IntPtr)2, tracker.Step(forward: true));
        Assert.Equal((IntPtr)1, tracker.Step(forward: false));
        Assert.Equal((IntPtr)1, tracker.Commit());
        Assert.Null(tracker.CurrentSelection);
    }

    [Fact]
    public void Cancel_DiscardsCycleWithoutChangingRecentOrder()
    {
        var canvas = new Canvas();
        canvas.SetWindow((IntPtr)1, 0, 0, 100, 100);
        canvas.SetWindow((IntPtr)2, 200, 0, 100, 100);
        using var tracker = new MruTracker(canvas);
        IntPtr[] before = { tracker.RecentWindows[0], tracker.RecentWindows[1] };

        tracker.BeginCycle();
        tracker.Step(forward: true);
        tracker.Cancel();

        Assert.Null(tracker.CurrentSelection);
        Assert.Equal(before, tracker.RecentWindows);
    }

    [Fact]
    public void WindowRemoved_DropsWindowFromRecentListAndActiveCycle()
    {
        var canvas = new Canvas();
        canvas.SetWindow((IntPtr)1, 0, 0, 100, 100);
        canvas.SetWindow((IntPtr)2, 200, 0, 100, 100);
        canvas.SetWindow((IntPtr)3, 400, 0, 100, 100);
        using var tracker = new MruTracker(canvas);
        tracker.BeginCycle();
        tracker.Step(forward: true);

        canvas.RemoveWindow((IntPtr)2);

        Assert.DoesNotContain((IntPtr)2, tracker.RecentWindows);
        Assert.NotEqual((IntPtr)2, tracker.CurrentSelection);
    }

    [Fact]
    public void BeginCycle_SkipsMinimizedPinnedAndBothWidgetModes()
    {
        var canvas = new Canvas();
        for (int id = 1; id <= 5; id++)
            canvas.SetWindow((IntPtr)id, id * 100, 0, 100, 100);
        canvas.CollapseWindow((IntPtr)2);
        canvas.SetPinnedToScreen((IntPtr)3, true);
        var metadata = new TrackedWindowMetadata();
        metadata.Set((IntPtr)4, WidgetMode.Fixed);
        metadata.Set((IntPtr)5, WidgetMode.Movable);
        using var tracker = new MruTracker(canvas, metadata);

        tracker.BeginCycle();

        Assert.Equal(new[] { (IntPtr)1 }, tracker.RecentWindows);
        Assert.Equal((IntPtr)1, tracker.CurrentSelection);
        Assert.Equal((IntPtr)1, tracker.Step(forward: true));
    }

    [Fact]
    public void IncludeMinimized_AllowsMinimizedWindowsWhenRequested()
    {
        var canvas = new Canvas();
        canvas.SetWindow((IntPtr)1, 0, 0, 100, 100);
        canvas.SetWindow((IntPtr)2, 200, 0, 100, 100);
        canvas.CollapseWindow((IntPtr)2);
        using var tracker = new MruTracker(canvas, includeMinimized: true);

        Assert.Contains((IntPtr)2, tracker.RecentWindows);
    }
}
