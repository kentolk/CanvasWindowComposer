using System;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class WindowManagerRuleTests
{
    private static (Canvas canvas, FakeWindowApi api, WindowManager wm,
        WindowRulesStore store, TrackedWindowMetadata metadata) Create(
        FakeAppConfig? config = null, WindowRulesStore? store = null,
        TrackedWindowMetadata? metadata = null)
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        store ??= new WindowRulesStore();
        metadata ??= new TrackedWindowMetadata();
        var wm = new WindowManager(canvas, api, config ?? new FakeAppConfig(),
            new FakeInputRouter(), new FakeClock(), vds: null,
            useAsyncProjection: false, rules: store, metadata: metadata);
        return (canvas, api, wm, store, metadata);
    }

    private static void AddProcess(FakeWindowApi api, uint pid, string name, string exe)
        => api.Processes[pid] = (name, exe);

    // ==================== FakeWindowApi opacity ====================

    [Fact]
    public void FakeWindowApi_SetWindowOpacity_RecordsAndRestores()
    {
        var api = new FakeWindowApi();
        api.AddWindow((IntPtr)1, 0, 0, 100, 100);

        api.SetWindowOpacity((IntPtr)1, 128);
        Assert.Equal((byte)128, api.Opacities[(IntPtr)1]);

        api.SetWindowOpacity((IntPtr)1, 255);
        Assert.Empty(api.Opacities);
        Assert.Equal(2, api.OpacityCalls.Count);
    }

    // ==================== DiscoverNewWindows rule application ====================

    [Fact]
    public void DiscoverNewWindows_NoRules_LeavesWindowUntouched()
    {
        var (canvas, api, wm, _, metadata) = Create();
        api.AddWindow((IntPtr)1, 50, 60, 400, 300, pid: 7, title: "App");

        wm.DiscoverNewWindows();

        Assert.True(canvas.HasWindow((IntPtr)1));
        Assert.Equal(50, api.Windows[(IntPtr)1].X);
        Assert.Equal(WidgetMode.None, metadata.GetWidgetMode((IntPtr)1));
        Assert.Empty(api.Opacities);
    }

    [Fact]
    public void DiscoverNewWindows_PinnedRule_PinsWindow()
    {
        var (canvas, api, wm, store, _) = Create();
        store.SetRules(new[] { new WindowRule { ProcessName = "app", Pinned = true } });
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "App");
        AddProcess(api, 7, "app", "app.exe");

        wm.DiscoverNewWindows();

        Assert.True(canvas.IsPinnedToScreen((IntPtr)1));
    }

    [Fact]
    public void DiscoverNewWindows_OpacityRule_AppliesAlphaAndResetRestores()
    {
        var (_, api, wm, store, _) = Create();
        store.SetRules(new[] { new WindowRule { ProcessName = "app", Opacity = 0.5 } });
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "App");
        AddProcess(api, 7, "app", "app.exe");

        wm.DiscoverNewWindows();

        Assert.Equal((byte)128, api.Opacities[(IntPtr)1]);

        wm.Reset();
        Assert.Empty(api.Opacities);
    }

    [Fact]
    public void DiscoverNewWindows_OpacityRule_DisposeRestores()
    {
        var (_, api, wm, store, _) = Create();
        store.SetRules(new[] { new WindowRule { ProcessName = "app", Opacity = 1.0 } });
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "App");
        AddProcess(api, 7, "app", "app.exe");

        wm.DiscoverNewWindows();
        // Opacity 1.0 -> alpha 255 -> recorded then immediately restored.
        Assert.Empty(api.Opacities);

        wm.Dispose();
    }

    [Fact]
    public void DiscoverNewWindows_WidgetRule_RecordsMetadata()
    {
        var (_, api, wm, store, metadata) = Create();
        store.SetRules(new[]
        {
            new WindowRule { ProcessName = "fixedapp", Widget = "fixed" },
            new WindowRule { ProcessName = "movableapp", Widget = "movable" },
        });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300, pid: 7, title: "F");
        api.AddWindow((IntPtr)2, 0, 0, 400, 300, pid: 8, title: "M");
        AddProcess(api, 7, "fixedapp", "fixedapp.exe");
        AddProcess(api, 8, "movableapp", "movableapp.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(WidgetMode.Fixed, metadata.GetWidgetMode((IntPtr)1));
        Assert.True(metadata.IsExcludedFromNavigation((IntPtr)1));
        Assert.Equal(WidgetMode.Movable, metadata.GetWidgetMode((IntPtr)2));
        Assert.False(metadata.IsExcludedFromNavigation((IntPtr)2));
    }

    [Fact]
    public void DiscoverNewWindows_PlacementAuto_RulePlacesNextToExistingWindow()
    {
        var (canvas, api, wm, store, _) = Create();
        store.SetRules(new[] { new WindowRule { ProcessName = "*", Placement = "auto" } });

        // Existing tracked window the new one should nestle against.
        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "Existing");
        AddProcess(api, 7, "existing", "existing.exe");

        // New, untracked window discovered at (0,0).
        api.AddWindow((IntPtr)2, 0, 0, 400, 300, pid: 8, title: "New");
        AddProcess(api, 8, "new", "new.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(505, api.Windows[(IntPtr)2].X); // 100 + 400 + 5
        Assert.Equal(100, api.Windows[(IntPtr)2].Y);
        // Canvas world coords stay in sync with the moved window.
        var world = canvas.Windows[(IntPtr)2];
        Assert.Equal(505, world.X);
        Assert.Equal(100, world.Y);
    }

    [Fact]
    public void DiscoverNewWindows_PlacementAuto_GlobalConfigApplies()
    {
        var store = new WindowRulesStore();
        // A matching rule is still required for rule processing to run; it adds
        // no geometry fields, so the global config drives placement.
        store.SetRules(new[] { new WindowRule { ProcessName = "*" } });
        var (canvas, api, wm, _, _) = Create(
            config: new FakeAppConfig { WindowPlacement = "auto" }, store: store);

        canvas.SetWindow((IntPtr)1, 100, 100, 400, 300);
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "Existing");
        AddProcess(api, 7, "existing", "existing.exe");
        api.AddWindow((IntPtr)2, 0, 0, 400, 300, pid: 8, title: "New");
        AddProcess(api, 8, "new", "new.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(505, api.Windows[(IntPtr)2].X);
    }

    [Fact]
    public void DiscoverNewWindows_SizeRule_ResizesWindow()
    {
        var (_, api, wm, store, _) = Create();
        store.SetRules(new[] { new WindowRule { ProcessName = "app", Size = "800x600" } });
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "App");
        AddProcess(api, 7, "app", "app.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(800, api.Windows[(IntPtr)1].W);
        Assert.Equal(600, api.Windows[(IntPtr)1].H);
    }

    [Fact]
    public void DiscoverNewWindows_PositionRule_TopRight()
    {
        var (_, api, wm, store, _) = Create();
        store.SetRules(new[] { new WindowRule { ProcessName = "app", Position = "top-right" } });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300, pid: 7, title: "App");
        AddProcess(api, 7, "app", "app.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(1520, api.Windows[(IntPtr)1].X); // 1920 - 400
        Assert.Equal(0, api.Windows[(IntPtr)1].Y);
    }

    [Fact]
    public void DiscoverNewWindows_OutputRule_SelectsMonitor()
    {
        var (_, api, wm, store, _) = Create();
        api.ScreenAreas = new() { (0, 0, 1920, 1080), (1920, 0, 1920, 1080) };
        store.SetRules(new[] { new WindowRule { ProcessName = "app", Output = "1", Position = "top-left" } });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300, pid: 7, title: "App");
        AddProcess(api, 7, "app", "app.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(1920, api.Windows[(IntPtr)1].X);
        Assert.Equal(0, api.Windows[(IntPtr)1].Y);
    }

    [Fact]
    public void DiscoverNewWindows_RuleByTitlePattern_Applies()
    {
        var (_, api, wm, store, _) = Create();
        store.SetRules(new[] { new WindowRule { TitlePattern = "settings*", Size = "640x480" } });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300, pid: 7, title: "Settings");
        api.AddWindow((IntPtr)2, 0, 0, 400, 300, pid: 8, title: "Other");

        wm.DiscoverNewWindows();

        Assert.Equal(640, api.Windows[(IntPtr)1].W);
        Assert.Equal(480, api.Windows[(IntPtr)1].H);
        Assert.Equal(400, api.Windows[(IntPtr)2].W); // unmatched rule: untouched
    }

    [Fact]
    public void RemoveWindow_ClearsMetadataAndOpacityTracking()
    {
        var (_, api, wm, store, metadata) = Create();
        store.SetRules(new[] { new WindowRule { ProcessName = "app", Widget = "fixed", Opacity = 0.5 } });
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "App");
        AddProcess(api, 7, "app", "app.exe");

        wm.DiscoverNewWindows();
        Assert.Equal(WidgetMode.Fixed, metadata.GetWidgetMode((IntPtr)1));

        wm.RemoveWindow((IntPtr)1);

        Assert.Equal(WidgetMode.None, metadata.GetWidgetMode((IntPtr)1));
        // Bug-hunt retarget (was: alpha stays recorded at 128): removal now
        // hands the window back its own style — the saved ex-style entry in
        // Win32WindowApi cannot be stranded for HWND reuse — so a later Reset
        // finds nothing to restore and the opacity record is gone.
        wm.Reset();
        Assert.False(api.Opacities.ContainsKey((IntPtr)1));
    }

    // ==================== OverviewWindowList Fixed widgets ====================

    [Fact]
    public void OverviewWindowList_FixedWidget_SkippedInNavigation()
    {
        var (canvas, api, _, _, metadata) = Create();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        metadata.Set((IntPtr)2, WidgetMode.Fixed, excludeFromNavigation: true);

        var list = new OverviewWindowList(canvas, api, metadata);
        list.Refresh();
        Assert.Equal(3, list.Count);

        list.SelectNext(); Assert.Equal(0, list.SelectedIndex);
        list.SelectNext(); Assert.Equal(2, list.SelectedIndex); // index 1 (window 2) skipped
        list.SelectNext(); Assert.Equal(0, list.SelectedIndex);
    }

    [Fact]
    public void OverviewWindowList_FixedWidget_SkippedInPrevNavigation()
    {
        var (canvas, api, _, _, metadata) = Create();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        metadata.Set((IntPtr)2, WidgetMode.Fixed, excludeFromNavigation: true);

        var list = new OverviewWindowList(canvas, api, metadata);
        list.Refresh();

        list.SelectPrev(); Assert.Equal(2, list.SelectedIndex); // from unselected: last
        list.SelectPrev(); Assert.Equal(0, list.SelectedIndex); // index 1 skipped
        list.SelectPrev(); Assert.Equal(2, list.SelectedIndex);
    }

    [Fact]
    public void OverviewWindowList_FixedWidget_ResizeAtIsNoOp()
    {
        var (canvas, api, _, _, metadata) = Create();
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        metadata.Set((IntPtr)1, WidgetMode.Fixed, excludeFromNavigation: true);

        var list = new OverviewWindowList(canvas, api, metadata);
        list.Refresh();

        list.ResizeAt(0, 999, 999);

        Assert.Equal(400, list.Windows[0].World.W);
        Assert.Equal(300, list.Windows[0].World.H);
    }

    [Fact]
    public void OverviewWindowList_WithoutMetadata_NavigationUnaffected()
    {
        var (canvas, api, _, _, _) = Create();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }

        var list = new OverviewWindowList(canvas, api);
        list.Refresh();

        list.SelectNext(); Assert.Equal(0, list.SelectedIndex);
        list.SelectNext(); Assert.Equal(1, list.SelectedIndex);
        list.ResizeAt(0, 999, 999);
        Assert.Equal(999, list.Windows[0].World.W);
    }

    [Fact]
    public void OverviewWindowList_ExcludeFromNavigationOnly_AlsoSkipped()
    {
        var (canvas, api, _, _, metadata) = Create();
        for (int i = 1; i <= 3; i++)
        {
            canvas.SetWindow((IntPtr)i, 0, 0, 400, 300);
            api.AddWindow((IntPtr)i, 0, 0, 400, 300);
        }
        // Movable widget but explicitly excluded from navigation.
        metadata.Set((IntPtr)2, WidgetMode.Movable, excludeFromNavigation: true);

        var list = new OverviewWindowList(canvas, api, metadata);
        list.Refresh();

        list.SelectNext(); Assert.Equal(0, list.SelectedIndex);
        list.SelectNext(); Assert.Equal(2, list.SelectedIndex);
    }
}