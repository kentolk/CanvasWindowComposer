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
    public void ToggleShade_ParksTheWindowOffScreen_AndTheCanvasFollows()
    {
        IntPtr hWnd = AddWindow(100, 100, w: 400, h: 300);

        bool nowShaded = _service.ToggleShade(hWnd);

        Assert.True(nowShaded);
        Assert.True(_service.State.IsShaded(hWnd));
        // The window keeps its full size but is parked far below the
        // working area; the canvas world rect follows it there.
        var world = _canvas.Windows[hWnd];
        Assert.Equal(100d, world.X);
        Assert.Equal(100d - 100_000d, world.Y);
        Assert.Equal(400d, world.W);
        Assert.Equal(300d, world.H);
        var (x, y, w, h) = _api.GetWindowRect(hWnd);
        Assert.Equal((100, -99_900, 400, 300), (x, y, w, h));
    }

    [Fact]
    public void AppMinimumHeight_DoesNotRefuseTheShade()
    {
        // The user's live windows clamp resizes to 243px/103px minimums —
        // a resize-based shade was refused on them (flash + snap back).
        // Parking moves the window only, so minimum sizes are irrelevant.
        IntPtr hWnd = AddWindow(0, 0, w: 400, h: 300);
        _api.MinResizeHeightPx = 243;

        Assert.True(_service.ToggleShade(hWnd));

        Assert.True(_service.State.IsShaded(hWnd));
        Assert.Equal(-100_000, _api.GetWindowRect(hWnd).y);
        Assert.Equal(300d, _canvas.Windows[hWnd].H);
    }

    [Fact]
    public void ToggleShade_Twice_RestoresTheOriginalSpot()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        Assert.False(_service.ToggleShade(hWnd));

        Assert.False(_service.State.IsShaded(hWnd));
        var (x, y, w, h) = _api.GetWindowRect(hWnd);
        Assert.Equal((0, 0, 200, 200), (x, y, w, h));
        Assert.Equal(0d, _canvas.Windows[hWnd].Y);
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
        Assert.Equal((0, 0, 200, 200), _api.GetWindowRect(hWnd));
    }

    [Fact]
    public void PinnedChanged_AutoExpandsAShadedWindowWhenPinned()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _canvas.SetPinnedToScreen(hWnd, true);

        Assert.False(_service.State.IsShaded(hWnd));
        Assert.Equal((0, 0, 200, 200), _api.GetWindowRect(hWnd));
    }

    [Fact]
    public void WindowFocused_AutoExpandsAShadedWindow()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _input.RaiseWindowFocused(hWnd);

        Assert.False(_service.State.IsShaded(hWnd));
        Assert.Equal((0, 0, 200, 200), _api.GetWindowRect(hWnd));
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
        Assert.Equal((0, 0, 200, 200), _api.GetWindowRect(a));
        Assert.Equal((500, 0, 200, 200), _api.GetWindowRect(b));
    }

    [Fact]
    public void Dispose_ExpandsEverything()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _service.Dispose();

        Assert.Equal(0, _service.State.Count);
        Assert.Equal((0, 0, 200, 200), _api.GetWindowRect(hWnd));
    }

    [Fact]
    public void ToggleShadeFocused_UsesTheForegroundWindow()
    {
        IntPtr hWnd = AddWindow(0, 0);
        _api.ForegroundWindow = hWnd;

        _service.ToggleShadeFocused();

        Assert.True(_service.State.IsShaded(hWnd));
    }

    [Fact]
    public void PlateMoved_ThenExpand_PutsTheWindowAtTheNewSpot()
    {
        // Dragging the plate moves the shaded window's home: expand must
        // put the window back under the plate, not at its old spot.
        IntPtr hWnd = AddWindow(0, 0);
        _service.ToggleShade(hWnd);

        _service.ApplyPlatePosition(hWnd, new System.Drawing.Point(300, 150));
        _service.ToggleShade(hWnd);

        Assert.False(_service.State.IsShaded(hWnd));
        var (x, y, w, h) = _api.GetWindowRect(hWnd);
        Assert.Equal((300, 150, 200, 200), (x, y, w, h));
    }
}