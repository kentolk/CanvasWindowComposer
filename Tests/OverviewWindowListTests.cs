using System;
using System.Collections.Generic;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class OverviewWindowListTests
{
    private static (Canvas canvas, FakeWindowApi api, OverviewWindowList list) Make()
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        var list = new OverviewWindowList(canvas, api);
        return (canvas, api, list);
    }

    [Fact]
    public void Refresh_PopulatesFromCanvasInZOrder()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 100, 400, 300);
        canvas.SetWindow((IntPtr)3, 900, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)2, 500, 100, 400, 300);
        api.AddWindow((IntPtr)3, 900, 100, 400, 300);
        // EnumWindows order = topmost first
        api.EnumOrder = new() { (IntPtr)2, (IntPtr)3, (IntPtr)1 };

        list.Refresh();

        Assert.Equal(3, list.Count);
        Assert.Equal((IntPtr)2, list.Windows[0].HWnd);
        Assert.Equal((IntPtr)3, list.Windows[1].HWnd);
        Assert.Equal((IntPtr)1, list.Windows[2].HWnd);
    }

    [Fact]
    public void Refresh_HidesWindowsThePredicateExcludes()
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        // Step 13: inactive tab-stack members stay out of the overview.
        var list = new OverviewWindowList(canvas, api, hiddenStackMember: h => h == (IntPtr)2);
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)2, 500, 100, 400, 300);

        list.Refresh();

        Assert.Single(list.Windows);
        Assert.Equal((IntPtr)1, list.Windows[0].HWnd);
    }

    [Fact]
    public void Refresh_SkipsCollapsedCanvasWindows()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 100, 400, 300);
        canvas.CollapseWindow((IntPtr)1);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 0, 0, 400, 300);

        list.Refresh();

        Assert.Single(list.Windows);
        Assert.Equal((IntPtr)2, list.Windows[0].HWnd);
    }

    [Fact]
    public void Refresh_SkipsPinnedWindowsByDefault()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        canvas.SetPinnedToScreen((IntPtr)1, true);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);

        list.Refresh();

        Assert.Empty(list.Windows);
    }

    [Fact]
    public void Refresh_IncludesPinnedWindowsWhenScreenFixedAllowed()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        canvas.SetPinnedToScreen((IntPtr)1, true);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);

        list.Refresh(includeScreenFixedWindows: true);

        Assert.Single(list.Windows);
        Assert.Equal((IntPtr)1, list.Windows[0].HWnd);
        Assert.True(list.Windows[0].ScreenFixed);
    }

    [Fact]
    public void Refresh_IncludesMaximizedWindowsWhenScreenFixedAllowed()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        canvas.MaximizeWindow((IntPtr)1);
        api.AddWindow((IntPtr)1, 0, 0, 1920, 1080);

        list.Refresh(includeScreenFixedWindows: true);

        Assert.Single(list.Windows);
        Assert.Equal((IntPtr)1, list.Windows[0].HWnd);
        Assert.True(list.Windows[0].ScreenFixed);
    }

    [Fact]
    public void Refresh_IncludesUntrackedMaximizedWindowsWhenScreenFixedAllowed()
    {
        var (_, api, list) = Make();
        api.AddWindow((IntPtr)1, 0, 0, 1920, 1080,
            pid: 4242u,
            style: (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_MAXIMIZE);

        list.Refresh(includeScreenFixedWindows: true);

        Assert.Single(list.Windows);
        Assert.Equal((IntPtr)1, list.Windows[0].HWnd);
        Assert.True(list.Windows[0].ScreenFixed);
        Assert.Equal(WindowState.Maximized, list.Windows[0].World.State);
    }

    [Fact]
    public void Refresh_SkipsWindowsNotInCanvas()
    {
        var (_, api, list) = Make();
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 0, 0, 400, 300);

        list.Refresh();

        Assert.Empty(list.Windows);
    }

    [Fact]
    public void Refresh_ResetsSelection()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();
        list.SelectNext();
        Assert.Equal(0, list.SelectedIndex);

        list.Refresh();
        Assert.Equal(-1, list.SelectedIndex);
    }

    [Fact]
    public void ClusterFilter_TogglesBetweenConnectedWindowsAndFullList()
    {
        var (canvas, api, list) = Make();
        for (int i = 1; i <= 3; i++)
        {
            double x = i == 1 ? 0 : i == 2 ? 105 : 500;
            canvas.SetWindow((IntPtr)i, x, 0, 100, 100);
            api.AddWindow((IntPtr)i, (int)x, 0, 100, 100);
        }
        list.Refresh();

        list.ToggleClusterOnly((IntPtr)1);
        list.Refresh();
        Assert.True(list.IsClusterOnly);
        Assert.Equal(2, list.Count);
        Assert.DoesNotContain(list.Windows, entry => entry.HWnd == (IntPtr)3);

        list.ToggleClusterOnly((IntPtr)1);
        list.Refresh();
        Assert.False(list.IsClusterOnly);
        Assert.Equal(3, list.Count);
    }

    [Fact]
    public void ClusterTranslationAndResizeUpdateOnlySelectedMembers()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 100, 100);
        canvas.SetWindow((IntPtr)2, 105, 0, 100, 100);
        canvas.SetWindow((IntPtr)3, 500, 0, 100, 100);
        for (int i = 1; i <= 3; i++)
            api.AddWindow((IntPtr)i, i * 100, 0, 100, 100);
        list.Refresh();

        list.TranslateCluster(new[] { (IntPtr)1, (IntPtr)2 }, 20, -10);
        Assert.Equal(20, list.Windows[list.IndexOfHwnd((IntPtr)1)].World.X);
        Assert.Equal(125, list.Windows[list.IndexOfHwnd((IntPtr)2)].World.X);
        Assert.Equal(500, list.Windows[list.IndexOfHwnd((IntPtr)3)].World.X);

        list.ApplyClusterRects(new Dictionary<IntPtr, WindowRect>
        {
            [(IntPtr)1] = new WindowRect(20, -10, 200, 100),
            [(IntPtr)2] = new WindowRect(225, -10, 100, 100)
        });
        Assert.Equal(200, list.Windows[list.IndexOfHwnd((IntPtr)1)].World.W);
        Assert.Equal(100, list.Windows[list.IndexOfHwnd((IntPtr)2)].World.W);
        Assert.Equal(100, list.Windows[list.IndexOfHwnd((IntPtr)3)].World.W);
    }

    [Fact]
    public void SelectNext_WrapsAround()
    {
        var (canvas, api, list) = Make();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        list.Refresh();

        list.SelectNext(); Assert.Equal(0, list.SelectedIndex);
        list.SelectNext(); Assert.Equal(1, list.SelectedIndex);
        list.SelectNext(); Assert.Equal(2, list.SelectedIndex);
        list.SelectNext(); Assert.Equal(0, list.SelectedIndex);
    }

    [Fact]
    public void SelectPrev_WrapsBackward()
    {
        var (canvas, api, list) = Make();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        list.Refresh();
        list.SelectNext(); // index 0
        Assert.Equal(0, list.SelectedIndex);

        list.SelectPrev(); Assert.Equal(2, list.SelectedIndex);
        list.SelectPrev(); Assert.Equal(1, list.SelectedIndex);
    }

    [Fact]
    public void SelectPrev_FromUnselected_LandsOnLastIndex()
    {
        var (canvas, api, list) = Make();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        list.Refresh();
        Assert.Equal(-1, list.SelectedIndex);

        list.SelectPrev();
        Assert.Equal(2, list.SelectedIndex);
    }

    [Fact]
    public void SelectNext_OnEmptyList_StaysUnselected()
    {
        var (_, _, list) = Make();
        list.SelectNext();
        Assert.Equal(-1, list.SelectedIndex);
    }

    [Fact]
    public void HitTest_InsideRect_ReturnsIndex()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);
        list.Refresh();

        Assert.Equal(0, list.HitTest(200, 150));
    }

    [Fact]
    public void HitTest_OutsideAllRects_ReturnsMinusOne()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);
        list.Refresh();

        Assert.Equal(-1, list.HitTest(5000, 5000));
    }

    [Fact]
    public void HitTest_ChecksTopmostFirst()
    {
        var (canvas, api, list) = Make();
        // Two overlapping windows; #2 is topmost
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 400);
        canvas.SetWindow((IntPtr)2, 0, 0, 400, 400);
        api.AddWindow((IntPtr)1, 0, 0, 400, 400);
        api.AddWindow((IntPtr)2, 0, 0, 400, 400);
        api.EnumOrder = new() { (IntPtr)2, (IntPtr)1 };
        list.Refresh();

        // (200, 200) is inside both — topmost (#2) wins, which is index 0
        Assert.Equal(0, list.HitTest(200, 200));
        Assert.Equal((IntPtr)2, list.Windows[0].HWnd);
    }

    [Fact]
    public void MoveToFront_MovesIndexToZero()
    {
        var (canvas, api, list) = Make();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        api.EnumOrder = new() { (IntPtr)1, (IntPtr)2, (IntPtr)3 };
        list.Refresh();

        list.MoveToFront(2);

        Assert.Equal((IntPtr)3, list.Windows[0].HWnd);
        Assert.Equal((IntPtr)1, list.Windows[1].HWnd);
        Assert.Equal((IntPtr)2, list.Windows[2].HWnd);
    }

    [Fact]
    public void MoveToFront_OnIndexZero_IsNoOp()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 0, 0, 400, 300);
        list.Refresh();

        list.MoveToFront(0);

        Assert.Equal((IntPtr)1, list.Windows[0].HWnd);
        Assert.Equal((IntPtr)2, list.Windows[1].HWnd);
    }

    [Fact]
    public void TranslateAt_ShiftsWorldPosition()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);
        list.Refresh();

        list.TranslateAt(0, 50, -25);

        var w = list.Windows[0].World;
        Assert.Equal(150, w.X);
        Assert.Equal(75, w.Y);
        Assert.Equal(400, w.W);
        Assert.Equal(300, w.H);
    }

    [Fact]
    public void Clear_EmptiesAndDeselects()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();
        list.SelectNext();

        list.Clear();

        Assert.Equal(0, list.Count);
        Assert.Equal(-1, list.SelectedIndex);
    }

    // ==================== ResizeAt (RMB hold-to-resize) ====================

    [Fact]
    public void ResizeAt_SetsWorldSize_LeavesPositionAnchored()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300);
        list.Refresh();

        list.ResizeAt(0, 500, 400);

        var w = list.Windows[0].World;
        Assert.Equal(500, w.W);
        Assert.Equal(400, w.H);
        // Top-left anchored: X/Y must not move.
        Assert.Equal(100, w.X);
        Assert.Equal(100, w.Y);
    }

    [Fact]
    public void ResizeAt_ClampsToWorldFloor()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();

        list.ResizeAt(0, 10, 10);

        var w = list.Windows[0].World;
        Assert.Equal(OverviewWindowList.ResizeMinWidth, w.W);
        Assert.Equal(OverviewWindowList.ResizeMinHeight, w.H);
    }

    [Fact]
    public void ResizeAt_OnOutOfRangeIndex_IsNoOp()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();

        list.ResizeAt(5, 999, 999);

        Assert.Equal(400, list.Windows[0].World.W);
        Assert.Equal(300, list.Windows[0].World.H);
    }

    // ==================== ResolveCloseTargetHwnd (F15 close) ====================

    [Fact]
    public void ResolveCloseTargetHwnd_FallsBackToSelectedIndex()
    {
        var (canvas, api, list) = Make();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        api.EnumOrder = new() { (IntPtr)1, (IntPtr)2, (IntPtr)3 };
        list.Refresh();

        // No hover (-1), selection on index 1 -> that window's HWND.
        Assert.Equal((IntPtr)2, list.ResolveCloseTargetHwnd(-1, 1));
    }

    [Fact]
    public void ResolveCloseTargetHwnd_HoverWinsOverSelection()
    {
        var (canvas, api, list) = Make();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        api.EnumOrder = new() { (IntPtr)1, (IntPtr)2, (IntPtr)3 };
        list.Refresh();

        // Hover index 2 wins even though selection is index 0.
        Assert.Equal((IntPtr)3, list.ResolveCloseTargetHwnd(2, 0));
    }

    [Fact]
    public void ResolveCloseTargetHwnd_NoTarget_ReturnsZero()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();

        Assert.Equal(IntPtr.Zero, list.ResolveCloseTargetHwnd(-1, -1));
    }

    [Fact]
    public void ResolveCloseTargetHwnd_OutOfRange_ReturnsZero()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();

        Assert.Equal(IntPtr.Zero, list.ResolveCloseTargetHwnd(5, -1));
    }

    // ==================== IndexOfHwnd ====================

    [Fact]
    public void IndexOfHwnd_FindsEntry()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 0, 0, 400, 300);
        api.EnumOrder = new() { (IntPtr)2, (IntPtr)1 };
        list.Refresh();

        Assert.Equal(0, list.IndexOfHwnd((IntPtr)2));
        Assert.Equal(1, list.IndexOfHwnd((IntPtr)1));
    }

    [Fact]
    public void IndexOfHwnd_MissingEntry_ReturnsMinusOne()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();

        Assert.Equal(-1, list.IndexOfHwnd((IntPtr)999));
    }

    // ==================== IsLastNavigable / IsFirstNavigable (ghost handover) ====================

    [Fact]
    public void IsLastAndFirstNavigable_TrackSelectionPosition()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)3, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 0, 0, 400, 300);
        api.AddWindow((IntPtr)3, 0, 0, 400, 300);
        list.Refresh();

        // No selection: neither end is reachable yet.
        Assert.False(list.IsLastNavigable());
        Assert.False(list.IsFirstNavigable());

        list.SelectNext(); // -> 0
        Assert.False(list.IsLastNavigable());
        Assert.True(list.IsFirstNavigable());

        list.SelectNext(); // -> 1
        Assert.False(list.IsLastNavigable());
        Assert.False(list.IsFirstNavigable());

        list.SelectNext(); // -> 2 (last)
        Assert.True(list.IsLastNavigable());
        Assert.False(list.IsFirstNavigable());

        // Wrapping forward from the last entry keeps IsLastNavigable true.
        list.SelectNext(); // -> 0
        Assert.True(list.IsFirstNavigable());
        Assert.False(list.IsLastNavigable());
    }

    [Fact]
    public void IsLastNavigable_SingleWindow_IsTrue()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        list.Refresh();
        list.SelectNext();

        // The only entry is simultaneously the first and the last.
        Assert.True(list.IsLastNavigable());
        Assert.True(list.IsFirstNavigable());
    }

    [Fact]
    public void Deselect_NextSelectRestartsFromCycleEnds()
    {
        var (canvas, api, list) = Make();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)3, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 0, 0, 400, 300);
        api.AddWindow((IntPtr)3, 0, 0, 400, 300);
        list.Refresh();
        list.SelectNext();
        list.SelectNext();
        Assert.Equal(1, list.SelectedIndex);

        // The ghost-zone handover relies on this: after Deselect, forward
        // lands on the first navigable entry and backward on the last.
        list.Deselect();
        Assert.Equal(-1, list.SelectedIndex);

        list.SelectNext();
        Assert.Equal(0, list.SelectedIndex);

        list.Deselect();
        list.SelectPrev();
        Assert.Equal(2, list.SelectedIndex);
    }
}
