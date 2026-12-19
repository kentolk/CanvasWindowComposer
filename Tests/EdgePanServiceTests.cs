using System;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

public class EdgePanServiceTests : IDisposable
{
    private const int ThickFrame = (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_THICKFRAME;

    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeScreens _screens = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly FakeClock _clock = new(1000);
    private readonly WindowRulesStore _rules;
    private readonly WindowManager _wm;
    private readonly WindowGestureCoordinator _coordinator;
    private readonly EdgePanService _service;
    private (int X, int Y) _cursor = (500, 500);

    public EdgePanServiceTests()
    {
        _rules = new WindowRulesStore(Path.GetTempPath());
        _wm = new WindowManager(_canvas, _api, _config, _input,
            clock: null, vds: null, useAsyncProjection: false,
            rules: _rules, metadata: _metadata);
        _coordinator = new WindowGestureCoordinator(
            _canvas, _wm, _input, _metadata, _rules, _api, _screens, () => false);
        _service = new EdgePanService(
            _canvas, _wm, _screens, _config, _input, _coordinator, _clock,
            cursorReader: () => _cursor);
    }

    public void Dispose()
    {
        _service.Dispose();
        _coordinator.Dispose();
        _wm.Dispose();
    }

    private IntPtr AddTrackedWindow(int x = 100, int y = 100, int w = 400, int h = 300,
        int style = ThickFrame, uint pid = 1)
    {
        var hWnd = (IntPtr)42;
        _api.AddWindow(hWnd, x, y, w, h, pid, style, manageable: true, title: "Test");
        _api.HitTest = (_, _) => hWnd;
        _wm.RegisterWindow(hWnd);
        return hWnd;
    }

    // ==================== TIMER GATING ====================

    [Fact]
    public void Timer_RunsOnlyWhenCursorPanEnabledOrGestureActive()
    {
        Assert.False(_service.IsTimerRunning);

        _config.EnableCursorPan = true;
        _service.ApplyConfig();
        Assert.True(_service.IsTimerRunning);

        _config.EnableCursorPan = false;
        _service.ApplyConfig();
        Assert.False(_service.IsTimerRunning);

        AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        Assert.True(_service.IsTimerRunning);
        _input.RaiseWindowGestureEnded();
        Assert.False(_service.IsTimerRunning);
    }

    [Fact]
    public void ConfigChanged_ReappliesTimerGating()
    {
        _config.EnableCursorPan = true;
        _config.RaiseChanged();
        Assert.True(_service.IsTimerRunning);

        _config.EnableCursorPan = false;
        _config.RaiseChanged();
        Assert.False(_service.IsTimerRunning);
    }

    // ==================== CURSOR PAN ====================

    [Fact]
    public void Tick_WithoutCursorPanOrGesture_DoesNotPan()
    {
        _cursor = (1918, 500);
        _service.Tick();
        _clock.Advance(16);
        _service.Tick();

        Assert.Equal(0, _canvas.CamX);
        Assert.Equal(0, _canvas.CamY);
        Assert.False(_wm.SuspendReconcile);
        Assert.False(_service.IsTimerRunning);
    }

    [Fact]
    public void Tick_CursorPanEnabled_PansAtRightScreenEdgeAndReleasesAfterwards()
    {
        _config.EnableCursorPan = true;
        _service.ApplyConfig();

        _cursor = (1918, 500);
        _service.Tick();
        _clock.Advance(16);
        _service.Tick();

        Assert.True(_canvas.CamX > 0);
        Assert.Equal(0, _canvas.CamY);
        Assert.True(_wm.SuspendReconcile);

        _cursor = (500, 500);
        _service.Tick();

        Assert.False(_wm.SuspendReconcile);
    }

    [Fact]
    public void InputDisabled_StopsPanningAndReleasesSuspension()
    {
        _config.EnableCursorPan = true;
        _service.ApplyConfig();

        _cursor = (1918, 500);
        _service.Tick();
        _clock.Advance(16);
        _service.Tick();
        Assert.True(_canvas.CamX > 0);
        Assert.True(_wm.SuspendReconcile);

        _input.Enabled = false;
        _service.Tick();

        Assert.False(_service.IsTimerRunning);
        Assert.False(_wm.SuspendReconcile);
    }

    // ==================== DRAG-PAST-EDGE SCROLLING ====================

    [Fact]
    public void Tick_DraggingWindowPastScreenEdge_PansAndKeepsWindowUnderCursor()
    {
        IntPtr hWnd = AddTrackedWindow(100, 100, 400, 300);

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(1918, 300);
        Assert.Equal(1818, _api.Windows[hWnd].X);
        Assert.Equal(200, _api.Windows[hWnd].Y);

        _cursor = (1918, 300);
        _service.Tick();
        _clock.Advance(16);
        _service.Tick();

        Assert.True(_canvas.CamX > 0);
        Assert.Equal(0, _canvas.CamY);
        WindowRect screen = _canvas.WorldToScreen(_canvas.Windows[hWnd]);
        Assert.Equal(1818, screen.X);
        Assert.Equal(200, screen.Y);
        Assert.Equal(1818, _api.Windows[hWnd].X);
        Assert.True(_wm.SuspendReconcile);

        _input.RaiseWindowGestureEnded();
        Assert.False(_wm.SuspendReconcile);
    }

    [Fact]
    public void Tick_TopEdgePoke_MaximizesEvenWhileEdgePanScrollsUp()
    {
        IntPtr hWnd = AddTrackedWindow(100, 100, 400, 300);

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        // The cursor sits 2px below the monitor top: inside both the poke zone
        // (#11, 20px) and the edge-pan band (4px).
        _input.RaiseWindowGestureMoved(200, 2);
        Assert.Equal(0, _api.Windows[hWnd].X);
        Assert.Equal(0, _api.Windows[hWnd].Y);
        Assert.Equal(1920, _api.Windows[hWnd].W);
        Assert.Equal(1040, _api.Windows[hWnd].H);

        _cursor = (200, 2);
        _service.Tick();
        _clock.Advance(16);
        _service.Tick();

        Assert.True(_canvas.CamY < 0);
        WindowRect screen = _canvas.WorldToScreen(_canvas.Windows[hWnd]);
        Assert.Equal(0, screen.X);
        Assert.Equal(0, screen.Y);
        Assert.Equal(0, _api.Windows[hWnd].Y);
        Assert.True(_wm.SuspendReconcile);

        _input.RaiseWindowGestureEnded();
        Assert.False(_wm.SuspendReconcile);
    }

    [Fact]
    public void Tick_ResizeGesture_DoesNotPanCanvas()
    {
        AddTrackedWindow(100, 100, 400, 300);

        Assert.True(_input.AltRightDownFilter!(480, 250));
        Assert.True(_coordinator.IsGestureActive);
        Assert.False(_coordinator.IsDragGesture);

        _cursor = (1918, 250);
        _service.Tick();
        _clock.Advance(16);
        _service.Tick();

        Assert.Equal(0, _canvas.CamX);
        Assert.Equal(0, _canvas.CamY);

        _input.RaiseWindowGestureEnded();
    }
}