using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure topology-profile tests for step 24: the key must be stable under
/// monitor enumeration order, numeric (not lexicographic) under sorting,
/// sensitive to geometry and DPI changes, and the snapshot store must
/// survive a 1-to-2-monitor switch.
/// </summary>
public sealed class DisplayTopologyProfileTests
{
    private static ScreenRect Mon(int x, int y = 0, int w = 1920, int h = 1080) => new(x, y, w, h);

    [Fact]
    public void Key_IsStableRegardlessOfMonitorEnumerationOrder()
    {
        var first = new[] { Mon(0), Mon(1920), Mon(-1920, 0, 1280, 1024) };
        var shuffled = new[] { Mon(-1920, 0, 1280, 1024), Mon(1920), Mon(0) };

        Assert.Equal(
            DisplayTopologyProfile.BuildKey(first, 96),
            DisplayTopologyProfile.BuildKey(shuffled, 96));
    }

    [Fact]
    public void Key_SortsNumericallyNotLexicographically()
    {
        // "10" would sort BEFORE "9" as text; the numeric sort must not.
        var key = DisplayTopologyProfile.BuildKey(new[] { Mon(10, 0, 800, 600), Mon(9, 0, 800, 600) }, 96);
        Assert.StartsWith("9,0,800,600;10,0,800,600", key);
    }

    [Fact]
    public void Key_HandlesNegativeCoordinatesAndIsOrderStable()
    {
        string key = DisplayTopologyProfile.BuildKey(
            new[] { Mon(0, -1080, 1920, 1080), Mon(-1920, 0, 1920, 1080) }, 144);

        Assert.StartsWith("-1920,0,1920,1080;0,-1080,1920,1080", key);
        Assert.EndsWith("|dpi:144", key);
        Assert.Equal(key, DisplayTopologyProfile.BuildKey(
            new[] { Mon(-1920, 0, 1920, 1080), Mon(0, -1080, 1920, 1080) }, 144));
    }

    [Fact]
    public void Key_DistinguishesGeometryAndDpiChanges()
    {
        string one = DisplayTopologyProfile.BuildKey(new[] { Mon(0) }, 96);
        string two = DisplayTopologyProfile.BuildKey(new[] { Mon(0), Mon(1920) }, 96);
        string scaled = DisplayTopologyProfile.BuildKey(new[] { Mon(0, 0, 2560, 1440) }, 96);
        string otherDpi = DisplayTopologyProfile.BuildKey(new[] { Mon(0) }, 144);

        Assert.NotEqual(one, two);
        Assert.NotEqual(one, scaled);
        Assert.NotEqual(one, otherDpi);
    }

    [Fact]
    public void Store_SaveTryGetRemoveRoundTrip()
    {
        var store = new TopologyProfileStore();
        var snapshot = new TopologySnapshot(10, 20, 0.8, new[]
        {
            new TopologyWindow("app.exe", "Main", 1, 2, 3, 4),
        });

        store.Save("key", snapshot);
        Assert.Equal(1, store.Count);
        Assert.True(store.TryGet("key", out TopologySnapshot? loaded));
        Assert.Same(snapshot, loaded);
        Assert.Equal(10, loaded!.CameraX);

        Assert.True(store.Remove("key"));
        Assert.False(store.Remove("key"));
        Assert.False(store.TryGet("key", out _));
    }

    [Fact]
    public void Store_ProfilesSurviveASingleToDualMonitorSwitch()
    {
        string oneMonitor = DisplayTopologyProfile.BuildKey(new[] { Mon(0) }, 96);
        string twoMonitors = DisplayTopologyProfile.BuildKey(new[] { Mon(0), Mon(1920) }, 96);

        var store = new TopologyProfileStore();
        store.Save(oneMonitor, new TopologySnapshot(0, 0, 1.0, Array.Empty<TopologyWindow>()));

        // Dual-monitor layout has no profile yet...
        Assert.False(store.TryGet(twoMonitors, out _));
        // ...but the single-monitor one is still there when the monitor returns.
        Assert.True(store.TryGet(oneMonitor, out _));
    }
}

/// <summary>
/// Service-level tests for the topology switcher: same topology is a no-op,
/// a lost monitor pulls fully-off-screen windows back into view (pinned and
/// partially visible windows stay), and a returning monitor restores the
/// saved camera and layout — including through the process-only tier when
/// a window title changed in between.
/// </summary>
public sealed class TopologyProfileServiceTests : IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeScreens _screens = new();
    private readonly FakeClock _clock = new();
    private readonly TopologyProfileStore _store = new();
    private readonly WindowManager _wm;
    private readonly WorkspaceManager _workspaces;
    private TopologyProfileService _service;
    private readonly List<string> _logs = new();

    private int _nextHandle = 1000;
    private uint _nextPid = 1;

    public TopologyProfileServiceTests()
    {
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock);
        _workspaces = new WorkspaceManager(_canvas, _wm, _input, _screens, _config);
        _service = new TopologyProfileService(_canvas, _api, _wm, _workspaces, _screens,
            _store, dpiReader: () => 96, log: msg => _logs.Add(msg));
    }

    public void Dispose()
    {
        _service.Dispose();
        _workspaces.Dispose();
        _wm.Dispose();
    }

    private static ScreenRect Mon(int x, int y = 0, int w = 1920, int h = 1080) => new(x, y, w, h);

    private IntPtr AddWindow(string processName, string title, int x, int y,
        int w = 300, int h = 200, bool pinned = false)
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        uint pid = _nextPid++;
        _api.AddWindow(hWnd, x, y, w, h, pid: pid, title: title);
        _api.Processes[pid] = (processName + ".exe", @"C:\" + processName + ".exe");
        _canvas.SetWindow(hWnd, x, y, w, h);
        if (pinned) _canvas.SetPinnedToScreen(hWnd, true);
        return hWnd;
    }

    private void SetDualMonitorLayout()
    {
        _screens.Bounds.Clear();
        _screens.Bounds.Add(Mon(0));
        _screens.Bounds.Add(Mon(1920));
        _screens.Virtual = Mon(0, 0, 3840, 1080);
    }

    private void SetSingleMonitorLayout()
    {
        _screens.Bounds.Clear();
        _screens.Bounds.Add(Mon(0));
        _screens.Virtual = Mon(0);
    }

    [Fact]
    public void SameTopology_EvaluationIsANoOp()
    {
        // Already outside the visible area when the service was built: an
        // evaluation of the unchanged topology must not touch it.
        IntPtr hWnd = AddWindow("app", "Main", 3000, 100);

        _service.EvaluateTopology();

        Assert.Equal(3000, _canvas.Windows[hWnd].X);
        Assert.Empty(_logs);
    }

    [Fact]
    public void MonitorRemoved_PullsFullyOffScreenWindowsIntoView()
    {
        SetDualMonitorLayout();
        IntPtr hWnd = AddWindow("app", "Main", 3000, 100);
        _service = ReplaceService();

        SetSingleMonitorLayout();
        _service.EvaluateTopology();

        Assert.Equal(1620, _canvas.Windows[hWnd].X);   // clamped to virtual-right - width
        Assert.Equal(100, _canvas.Windows[hWnd].Y);    // y was inside, stays
        Assert.Contains(_logs, msg => msg.Contains("pulled windows into view"));
    }

    [Fact]
    public void PartiallyVisibleAndPinnedWindowsStay()
    {
        SetDualMonitorLayout();
        IntPtr partial = AddWindow("app", "Partial", 1800, 100);   // straddles the boundary
        IntPtr pinned = AddWindow("wall", "Pinned", 3000, 100, pinned: true);
        _service = ReplaceService();

        SetSingleMonitorLayout();
        _service.EvaluateTopology();

        Assert.Equal(1800, _canvas.Windows[partial].X);
        Assert.Equal(3000, _canvas.Windows[pinned].X);
    }

    [Fact]
    public void MonitorReturns_RestoresSavedCameraAndLayout()
    {
        SetDualMonitorLayout();
        IntPtr hWnd = AddWindow("app", "Main", 3000, 100);
        _service = ReplaceService();
        _canvas.SetView(100, 50, 0.8);

        SetSingleMonitorLayout();
        _service.EvaluateTopology();                       // saves the dual profile, pulls
        Assert.Equal(1620, _canvas.Windows[hWnd].X);

        SetDualMonitorLayout();
        _service.EvaluateTopology();                       // restores the dual profile

        Assert.Equal(3000, _canvas.Windows[hWnd].X);
        Assert.Equal(100, _canvas.Windows[hWnd].Y);
        Assert.Equal(100, _canvas.CamX);
        Assert.Equal(50, _canvas.CamY);
        Assert.Equal(0.8, _canvas.Zoom);
        Assert.Contains(_logs, msg => msg.Contains("restored the saved profile"));
    }

    [Fact]
    public void RestoreFallsBackToProcessTierWhenTheTitleChanged()
    {
        SetDualMonitorLayout();
        IntPtr hWnd = AddWindow("app", "Main", 3000, 100);
        _service = ReplaceService();

        SetSingleMonitorLayout();
        _service.EvaluateTopology();

        // The window renamed itself while on the single-monitor layout.
        _api.AddWindow(hWnd, 1620, 100, 300, 200, pid: (uint)(_nextPid - 1), title: "Renamed");

        SetDualMonitorLayout();
        _service.EvaluateTopology();

        // Process-only tier still finds it: the saved rect comes back.
        Assert.Equal(3000, _canvas.Windows[hWnd].X);
    }

    /// <summary>
    /// Rebuilds the service so its baseline key matches the CURRENT screen
    /// list (the constructor captured the default single monitor).
    /// </summary>
    private TopologyProfileService ReplaceService()
    {
        _service.Dispose();
        return new TopologyProfileService(_canvas, _api, _wm, _workspaces, _screens,
            _store, dpiReader: () => 96, log: msg => _logs.Add(msg));
    }
}