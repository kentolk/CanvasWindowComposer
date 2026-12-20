using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class WindowShadeServiceTests : IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeClock _clock = new();
    private readonly WindowShadeService _service;
    private readonly List<string> _log = new();
    private int _nextHandle = 60;

    public WindowShadeServiceTests()
    {
        _config.EnableWindowShade = true;
        _config.ShadeStripHeightPx = 34;
        // Headless: the plate overlay is UI (manual check), tests cover the
        // geometry bookkeeping only — same spirit as TabStack's strip:null.
        _service = new WindowShadeService(_canvas, _api, _input, _config,
            createStrip: _ => null, log: s => _log.Add(s));
    }

    public void Dispose()
    {
        _service.Dispose();
    }

    private IntPtr AddWindow(int x, int y, int w = 200, int h = 200, string title = "Test")
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        _api.AddWindow(hWnd, x, y, w, h, pid: 1, manageable: true, title: title);
        _canvas.SetWindow(hWnd, x, y, w, h);
        return hWnd;
    }

    [Fact]
    public void ToggleShade_ResizesTheWindowToTheStrip_AndTheCanvasFollows()
    {
        IntPtr hWnd = AddWindow(100, 100, w: 400, h: 300);

        bool nowShaded = _service.ToggleShade(hWnd);

        Assert.True(nowShaded);
        Assert.True(_service.State.IsShaded(hWnd));
        // The window really is the strip now — nothing can paint below it.
        var (x, y, w, h) = _api.GetWindowRect(hWnd);
        Assert.Equal((100, 100, 400, 34), (x, y, w, h));
        var world = _canvas.Windows[hWnd];
        Assert.Equal(400d, world.W);
        Assert.Equal(34d, world.H);
    }

    [Fact]
    public void ClampedResize_RefusesTheShadeAndLogsIt()
    {
        // An app with a minimum size clamps SetWindowPos; the window would
        // stay taller than the plate and poke out under it — refuse cleanly.
        IntPtr hWnd = AddWindow(0, 0);
        _api.MinResizeHeightPx = 200;

        Assert.False(_service.ToggleShade(hWnd));

        Assert.False(_service.State.IsShaded(hWnd));
        var (_, _, _, h) = _api.GetWindowRect(hWnd);
        Assert.Equal(200, h);
        Assert.Contains(_log, s => s.Contains("shade refused"));
    }

    [Fact]
    public void ToggleShade_Twice_RestoresTheOriginalSize()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        Assert.False(_service.ToggleShade(hWnd));

        Assert.False(_service.State.IsShaded(hWnd));
        var (_, _, w, h) = _api.GetWindowRect(hWnd);
        Assert.Equal((200, 200), (w, h));
        Assert.Equal(200d, _canvas.Windows[hWnd].H);
    }

    [Fact]
    public void FlagOff_RefusesEveryShade()
    {
        _config.EnableWindowShade = false;
        IntPtr hWnd = AddWindow(0, 0);

        Assert.False(_service.ToggleShade(hWnd));

        Assert.Equal(0, _service.State.Count);
        Assert.Equal((0, 0, 200, 200), _api.GetWindowRect(hWnd));
    }

    [Fact]
    public void ZeroStripHeight_RefusesShade()
    {
        _config.ShadeStripHeightPx = 0;
        IntPtr hWnd = AddWindow(0, 0);

        Assert.False(_service.ToggleShade(hWnd));
        Assert.Equal(0, _service.State.Count);
    }

    [Fact]
    public void MaximizedWindow_IsRefused()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _canvas.MaximizeWindow(hWnd);

        Assert.False(_service.ToggleShade(hWnd));
        Assert.False(_service.State.IsShaded(hWnd));
    }

    [Fact]
    public void MaximizeChanged_AutoExpandsAShadedWindow()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _canvas.MaximizeWindow(hWnd);

        Assert.False(_service.State.IsShaded(hWnd));
        Assert.Equal(200, _api.GetWindowRect(hWnd).h);
    }

    [Fact]
    public void PinnedChanged_AutoExpandsAShadedWindowWhenPinned()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _canvas.SetPinnedToScreen(hWnd, true);

        Assert.False(_service.State.IsShaded(hWnd));
        Assert.Equal(200, _api.GetWindowRect(hWnd).h);
    }

    [Fact]
    public void WindowFocused_AutoExpandsAShadedWindow()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _input.RaiseWindowFocused(hWnd);

        Assert.False(_service.State.IsShaded(hWnd));
        Assert.Equal(200, _api.GetWindowRect(hWnd).h);
    }

    [Fact]
    public void WindowDestroyed_ForgetsTheShade()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _input.RaiseWindowDestroyed(hWnd);

        Assert.False(_service.State.IsShaded(hWnd));
    }

    [Fact]
    public void ConfigOff_ExpandsEverything()
    {
        IntPtr a = AddWindow(0, 0);
        IntPtr b = AddWindow(500, 0);
        _service.ToggleShade(a);
        _service.ToggleShade(b);

        _config.EnableWindowShade = false;
        _config.RaiseChanged();

        Assert.Equal(0, _service.State.Count);
        Assert.Equal(200, _api.GetWindowRect(a).h);
        Assert.Equal(200, _api.GetWindowRect(b).h);
    }

    [Fact]
    public void Dispose_ExpandsEverything()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _service.Dispose();

        Assert.Equal(0, _service.State.Count);
        Assert.Equal(200, _api.GetWindowRect(hWnd).h);
    }

    [Fact]
    public void ToggleShadeFocused_UsesTheForegroundWindow()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _api.ForegroundWindow = hWnd;

        _service.ToggleShadeFocused();

        Assert.True(_service.State.IsShaded(hWnd));
    }
}