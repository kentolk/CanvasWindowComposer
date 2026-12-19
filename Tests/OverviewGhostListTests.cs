using System;
using System.Collections.Generic;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

public class OverviewGhostListTests
{
    private static SuspendedWindowEntry Entry(int pid, int x, int y, int w = 100, int h = 50,
        string title = "App", string? snapshot = null) =>
        new(pid, @"C:\apps\app.exe", title, new WindowRect(x, y, w, h), snapshot);

    private static WorldRect Identity(WindowRect r) =>
        new() { X = r.X, Y = r.Y, W = r.W, H = r.H };

    [Fact]
    public void Refresh_BuildsOneGhostPerEntry_WithConvertedWorldRect()
    {
        var list = new OverviewGhostList();
        list.Refresh(
            new[] { Entry(11, 200, 100), Entry(22, 0, 0, 640, 480, "Docs", "snap.png") },
            Identity);

        Assert.Equal(2, list.Count);
        Assert.Equal(11, list.Ghosts[0].Pid);
        Assert.Equal(new WorldRect { X = 200, Y = 100, W = 100, H = 50 }, list.Ghosts[0].World);
        Assert.Equal("App", list.Ghosts[0].Title);
        Assert.Null(list.Ghosts[0].SnapshotPath);
        Assert.Equal(22, list.Ghosts[1].Pid);
        Assert.Equal("Docs", list.Ghosts[1].Title);
        Assert.Equal("snap.png", list.Ghosts[1].SnapshotPath);
    }

    [Fact]
    public void Refresh_ReplacesPreviousContent()
    {
        var list = new OverviewGhostList();
        list.Refresh(new[] { Entry(11, 0, 0), Entry(22, 0, 0) }, Identity);
        list.Refresh(new[] { Entry(33, 0, 0) }, Identity);

        Assert.Equal(1, list.Count);
        Assert.Equal(33, list.Ghosts[0].Pid);
    }

    [Fact]
    public void Refresh_Empty_ResultsInEmptyList()
    {
        var list = new OverviewGhostList();
        list.Refresh(new[] { Entry(11, 0, 0) }, Identity);
        list.Refresh(Array.Empty<SuspendedWindowEntry>(), Identity);

        Assert.Equal(0, list.Count);
        Assert.Equal(-1, list.HitTest(0, 0));
    }

    [Fact]
    public void HitTest_FindsGhostContainingThePoint()
    {
        var list = new OverviewGhostList();
        list.Refresh(new[] { Entry(11, 100, 100, 200, 100) }, Identity);

        Assert.Equal(0, list.HitTest(150, 150));
    }

    [Fact]
    public void HitTest_CountsTheEdgesAsInside()
    {
        var list = new OverviewGhostList();
        list.Refresh(new[] { Entry(11, 100, 100, 200, 100) }, Identity);

        // Same inclusive-edge semantics as OverviewWindowList.HitTest.
        Assert.Equal(0, list.HitTest(100, 100));
        Assert.Equal(0, list.HitTest(300, 200));
    }

    [Fact]
    public void HitTest_MissesOutsideEveryGhost()
    {
        var list = new OverviewGhostList();
        list.Refresh(new[] { Entry(11, 100, 100, 200, 100), Entry(22, 500, 500) }, Identity);

        Assert.Equal(-1, list.HitTest(0, 0));
        Assert.Equal(-1, list.HitTest(350, 150));
        Assert.Equal(-1, list.HitTest(499.9, 499.9));
    }

    [Fact]
    public void HitTest_FirstGhostWinsWhenTheyOverlap()
    {
        var list = new OverviewGhostList();
        list.Refresh(
            new[] { Entry(11, 0, 0, 300, 300), Entry(22, 100, 100, 300, 300) },
            Identity);

        Assert.Equal(0, list.HitTest(150, 150));
    }

    [Fact]
    public void IndexOfPid_FindsAndMisses()
    {
        var list = new OverviewGhostList();
        list.Refresh(new[] { Entry(11, 0, 0), Entry(22, 0, 0) }, Identity);

        Assert.Equal(1, list.IndexOfPid(22));
        Assert.Equal(-1, list.IndexOfPid(33));
    }

    [Fact]
    public void Clear_EmptiesTheList()
    {
        var list = new OverviewGhostList();
        list.Refresh(new[] { Entry(11, 0, 0) }, Identity);
        list.Clear();

        Assert.Equal(0, list.Count);
        Assert.Equal(-1, list.HitTest(0, 0));
        Assert.Equal(-1, list.IndexOfPid(11));
    }
}