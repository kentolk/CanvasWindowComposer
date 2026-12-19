using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class WindowManagerUnfocusedAlphaTests
{
    private static (Canvas canvas, FakeWindowApi api, WindowManager wm, FakeInputRouter input) Create(
        FakeAppConfig? config = null, WindowRulesStore? rules = null)
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        var input = new FakeInputRouter();
        var wm = new WindowManager(canvas, api, config ?? new FakeAppConfig(),
            input, new FakeClock(), vds: null, useAsyncProjection: false, rules: rules);
        return (canvas, api, wm, input);
    }

    [Fact]
    public void FocusChange_DimsEveryOtherWindow()
    {
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);

        Assert.Equal((byte)204, api.Opacities[(IntPtr)2]);
        Assert.False(api.Opacities.ContainsKey((IntPtr)1));
        wm.Dispose();
    }

    [Fact]
    public void Refocus_RestoresToOpaque()
    {
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);
        Assert.Equal((byte)204, api.Opacities[(IntPtr)2]);

        api.ForegroundWindow = (IntPtr)2;
        input.RaiseWindowFocused((IntPtr)2);

        Assert.False(api.Opacities.ContainsKey((IntPtr)2));
        Assert.Contains((hWnd: (IntPtr)2, alpha: (byte)255), api.OpacityCalls);
        Assert.Equal((byte)204, api.Opacities[(IntPtr)1]);
        wm.Dispose();
    }

    [Fact]
    public void PinnedWindow_IsNeverDimmed()
    {
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetPinnedToScreen((IntPtr)2, true);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);

        Assert.Empty(api.Opacities);
        wm.Dispose();
    }

    [Fact]
    public void MaximizedWindow_IsNeverDimmed()
    {
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.MaximizeWindow((IntPtr)2);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);

        Assert.False(api.Opacities.ContainsKey((IntPtr)2));
        wm.Dispose();
    }

    [Fact]
    public void RuleOpacityWindow_KeepsItsRuleAlpha()
    {
        var rules = new WindowRulesStore();
        rules.SetRules(new[] { new WindowRule { ProcessName = "app.exe", Opacity = 0.5 } });
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 }, rules);
        api.Processes[7] = ("app.exe", @"C:\app.exe");
        api.AddWindow((IntPtr)1, 0, 0, 400, 300, pid: 1);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300, pid: 7, title: "App");

        api.ForegroundWindow = (IntPtr)1;
        wm.DiscoverNewWindows();
        input.RaiseWindowFocused((IntPtr)1);

        // Window 2 carries its rule alpha (0.5 -> 128), never the unfocused dim.
        Assert.Equal((byte)128, api.Opacities[(IntPtr)2]);
        wm.Dispose();
    }

    [Fact]
    public void RemoveWindow_RestoresToOpaque()
    {
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);
        Assert.Equal((byte)204, api.Opacities[(IntPtr)2]);

        wm.RemoveWindow((IntPtr)2);

        Assert.False(api.Opacities.ContainsKey((IntPtr)2));
        wm.Dispose();
    }

    [Fact]
    public void Reset_RestoresAllWindows()
    {
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)3;
        input.RaiseWindowFocused((IntPtr)3);
        Assert.Equal((byte)204, api.Opacities[(IntPtr)1]);
        Assert.Equal((byte)204, api.Opacities[(IntPtr)2]);

        wm.Reset();

        Assert.False(api.Opacities.ContainsKey((IntPtr)1));
        Assert.False(api.Opacities.ContainsKey((IntPtr)2));
        wm.Dispose();
    }

    [Fact]
    public void Dispose_RestoresAllWindows()
    {
        var (canvas, api, wm, input) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);
        Assert.Equal((byte)204, api.Opacities[(IntPtr)2]);

        wm.Dispose();

        Assert.False(api.Opacities.ContainsKey((IntPtr)2));
    }

    [Fact]
    public void DefaultConfig_NeverDims()
    {
        var (canvas, api, wm, input) = Create();
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);

        Assert.Empty(api.OpacityCalls);
        wm.Dispose();
    }

    [Fact]
    public void ConfigChange_ResweepsDimAndRestore()
    {
        var config = new FakeAppConfig();
        var (canvas, api, wm, input) = Create(config);
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);
        canvas.SetWindow((IntPtr)1, 0, 0, 400, 300);
        canvas.SetWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)1;
        input.RaiseWindowFocused((IntPtr)1);
        Assert.Empty(api.OpacityCalls);

        config.UnfocusedOpacity = 0.6;
        config.RaiseChanged();
        Assert.Equal((byte)153, api.Opacities[(IntPtr)2]);

        config.UnfocusedOpacity = 1.0;
        config.RaiseChanged();
        Assert.False(api.Opacities.ContainsKey((IntPtr)2));
        Assert.Contains((hWnd: (IntPtr)2, alpha: (byte)255), api.OpacityCalls);
        wm.Dispose();
    }

    [Fact]
    public void DiscoverNewWindows_DimsFreshlyRegisteredWindow()
    {
        var (canvas, api, wm, _) = Create(new FakeAppConfig { UnfocusedOpacity = 0.8 });
        api.AddWindow((IntPtr)1, 0, 0, 400, 300);
        api.AddWindow((IntPtr)2, 500, 0, 400, 300);

        api.ForegroundWindow = (IntPtr)1;
        wm.DiscoverNewWindows();

        Assert.Equal((byte)204, api.Opacities[(IntPtr)2]);
        Assert.False(api.Opacities.ContainsKey((IntPtr)1));
        wm.Dispose();
    }
}