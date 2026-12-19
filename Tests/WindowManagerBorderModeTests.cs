using System;
using System.Linq;
using Xunit;
using WinMsg = Windows.Win32.UI.WindowsAndMessaging;

namespace CanvasDesktop.Tests;

public class WindowManagerBorderModeTests
{
    private const int FullStyle = (int)(WinMsg.WINDOW_STYLE.WS_CAPTION
        | WinMsg.WINDOW_STYLE.WS_THICKFRAME | WinMsg.WINDOW_STYLE.WS_SYSMENU
        | WinMsg.WINDOW_STYLE.WS_VISIBLE);
    private const uint FrameChanged = (uint)WinMsg.SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED;

    private static (Canvas canvas, FakeWindowApi api, WindowManager wm,
        WindowRulesStore store, FakeAppConfig config) Create(string? borderMode = null)
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        var config = new FakeAppConfig();
        var store = new WindowRulesStore();
        if (borderMode is not null)
            store.SetRules(new[] { new WindowRule { ProcessName = "app", BorderMode = borderMode } });
        api.Processes[7] = ("app", @"C:\app.exe");
        api.AddWindow((IntPtr)1, 100, 100, 400, 300, pid: 7, title: "App", style: FullStyle);
        var wm = new WindowManager(canvas, api, config, new FakeInputRouter(),
            new FakeClock(), vds: null, useAsyncProjection: false, rules: store);
        return (canvas, api, wm, store, config);
    }

    private static bool FrameChangedSent(FakeWindowApi api) =>
        api.SetPositionCalls.Any(c => (c.flags & FrameChanged) != 0);

    // ==================== APPLICATION ====================

    [Fact]
    public void Discover_MinimalRule_StripsCaptionAndKeepsThickFrame()
    {
        var (_, api, wm, _, _) = Create("minimal");

        wm.DiscoverNewWindows();

        int style = api.Windows[(IntPtr)1].Style;
        Assert.Equal(0, style & BorderModeHelper.WsCaption);
        Assert.NotEqual(0, style & BorderModeHelper.WsThickFrame);
        Assert.True(FrameChangedSent(api));
        wm.Dispose();
    }

    [Fact]
    public void Discover_NoRule_LeavesStyleUntouched()
    {
        var (_, api, wm, _, _) = Create();

        wm.DiscoverNewWindows();

        Assert.Equal(FullStyle, api.Windows[(IntPtr)1].Style);
        Assert.False(FrameChangedSent(api));
        wm.Dispose();
    }

    [Fact]
    public void Discover_ExplicitDefault_LeavesStyleUntouched()
    {
        var (_, api, wm, _, _) = Create("default");

        wm.DiscoverNewWindows();

        Assert.Equal(FullStyle, api.Windows[(IntPtr)1].Style);
        wm.Dispose();
    }

    [Fact]
    public void Discover_MinimalRule_WindowWithoutCaption_IsLeftAlone()
    {
        var (_, api, wm, _, _) = Create("minimal");
        api.Windows[(IntPtr)1].Style = FullStyle & ~BorderModeHelper.WsCaption;
        api.SetPositionCalls.Clear();

        wm.DiscoverNewWindows();

        Assert.Equal(FullStyle & ~BorderModeHelper.WsCaption, api.Windows[(IntPtr)1].Style);
        Assert.False(FrameChangedSent(api));
        wm.Dispose();
    }

    // ==================== RESTORATION ====================

    [Fact]
    public void RemoveWindow_RestoresOriginalStyle()
    {
        var (_, api, wm, _, _) = Create("minimal");
        wm.DiscoverNewWindows();
        Assert.NotEqual(FullStyle, api.Windows[(IntPtr)1].Style);
        api.SetPositionCalls.Clear();

        wm.RemoveWindow((IntPtr)1);

        Assert.Equal(FullStyle, api.Windows[(IntPtr)1].Style);
        Assert.True(FrameChangedSent(api));
        wm.Dispose();
    }

    [Fact]
    public void Reset_RestoresOriginalStyles()
    {
        var (_, api, wm, _, _) = Create("minimal");
        wm.DiscoverNewWindows();

        wm.Reset();

        Assert.Equal(FullStyle, api.Windows[(IntPtr)1].Style);
        wm.Dispose();
    }

    [Fact]
    public void Dispose_RestoresOriginalStyles()
    {
        var (_, api, wm, _, _) = Create("minimal");
        wm.DiscoverNewWindows();

        wm.Dispose();

        Assert.Equal(FullStyle, api.Windows[(IntPtr)1].Style);
    }

    // ==================== RULE CHANGE ====================

    [Fact]
    public void RefreshBorderModes_RuleNoLongerMinimal_Restores()
    {
        var (_, api, wm, store, _) = Create("minimal");
        wm.DiscoverNewWindows();
        api.SetPositionCalls.Clear();

        store.SetRules(new[] { new WindowRule { ProcessName = "app", BorderMode = "default" } });
        wm.RefreshBorderModes();

        Assert.Equal(FullStyle, api.Windows[(IntPtr)1].Style);
        Assert.True(FrameChangedSent(api));
        wm.Dispose();
    }

    [Fact]
    public void RefreshBorderModes_NewlyMinimal_Strips()
    {
        var (_, api, wm, store, _) = Create();
        wm.DiscoverNewWindows();

        store.SetRules(new[] { new WindowRule { ProcessName = "app", BorderMode = "minimal" } });
        wm.RefreshBorderModes();

        Assert.Equal(0, api.Windows[(IntPtr)1].Style & BorderModeHelper.WsCaption);
        wm.Dispose();
    }

    [Fact]
    public void RefreshBorderModes_StillMinimal_KeepsSavedOriginal()
    {
        var (_, api, wm, _, _) = Create("minimal");
        wm.DiscoverNewWindows();
        int stripped = api.Windows[(IntPtr)1].Style;

        // Re-evaluation must not re-strip (which would save the stripped
        // style as the "original" and lose the caption for good).
        wm.RefreshBorderModes();
        wm.RefreshBorderModes();
        Assert.Equal(stripped, api.Windows[(IntPtr)1].Style);

        // The saved original is still the full style: switching the rule off
        // hands back the caption.
        wm.Dispose();
        Assert.Equal(FullStyle, api.Windows[(IntPtr)1].Style);
    }
}