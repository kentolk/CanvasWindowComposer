using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class FocusFollowMouseServiceTests : IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowRulesStore _rules = new();
    private readonly FakeClock _clock = new(1000);
    private readonly FocusFollowMouseService _service;
    private (int X, int Y) _cursor = (150, 150);
    private bool _overviewHidden = true;
    private IntPtr _activated = IntPtr.Zero;
    private int _activationCount;

    private readonly IntPtr _hWnd = (IntPtr)42;

    public FocusFollowMouseServiceTests()
    {
        _api.AddWindow(_hWnd, 100, 100, 400, 300, pid: 7, title: "App");
        _api.Processes[7] = ("app.exe", @"C:\app.exe");
        _canvas.SetWindow(_hWnd, 0, 0, 400, 300);

        _service = new FocusFollowMouseService(
            _canvas, _api, _config, _clock,
            () => _overviewHidden,
            _metadata, _rules,
            activate: hWnd => { _activated = hWnd; _activationCount++; return true; },
            readCursor: () => _cursor);
    }

    public void Dispose() => _service.Dispose();

    // ==================== TIMER GATING ====================

    [Fact]
    public void Timer_RunsOnlyWhenFlagOn()
    {
        Assert.False(_service.IsTimerRunning);

        _config.FocusFollowsMouse = true;
        _config.RaiseChanged();
        Assert.True(_service.IsTimerRunning);

        _config.FocusFollowsMouse = false;
        _config.RaiseChanged();
        Assert.False(_service.IsTimerRunning);
    }

    [Fact]
    public void Tick_FlagOff_NeverActivates()
    {
        _service.Tick();
        _clock.Advance(500);
        _service.Tick();

        Assert.Equal(0, _activationCount);
    }

    // ==================== DWELL ACTIVATION ====================

    [Fact]
    public void Tick_ActivatesOnceDwellElapses()
    {
        _config.FocusFollowsMouse = true;
        _service.Tick();                      // dwell starts at 1000
        _clock.Advance(99);
        _service.Tick();
        Assert.Equal(0, _activationCount);

        _clock.Advance(1);
        _service.Tick();
        Assert.Equal(1, _activationCount);
        Assert.Equal(_hWnd, _activated);
    }

    [Fact]
    public void Tick_CursorLeavesWindow_RestartsDwell()
    {
        _service.Tick();
        _clock.Advance(60);
        _service.Tick();

        _cursor = (2000, 2000);               // nothing under the cursor
        _service.Tick();
        _clock.Advance(99);
        _service.Tick();
        Assert.Equal(0, _activationCount);
    }

    [Fact]
    public void Tick_AlreadyForeground_NeverActivates()
    {
        _api.ForegroundWindow = _hWnd;

        _service.Tick();
        _clock.Advance(500);
        _service.Tick();

        Assert.Equal(0, _activationCount);
    }

    [Fact]
    public void Tick_NoTrackedWindowUnderCursor_DoesNothing()
    {
        _canvas.RemoveWindow(_hWnd);

        _service.Tick();
        _clock.Advance(500);
        _service.Tick();

        Assert.Equal(0, _activationCount);
    }

    // ==================== GATING ====================

    [Fact]
    public void Tick_OverviewOpen_NeverActivates()
    {
        _overviewHidden = false;

        _service.Tick();
        _clock.Advance(500);
        _service.Tick();

        Assert.Equal(0, _activationCount);
    }

    [Fact]
    public void Tick_FixedWidget_NeverActivates()
    {
        _metadata.Set(_hWnd, WidgetMode.Fixed);

        _service.Tick();
        _clock.Advance(500);
        _service.Tick();

        Assert.Equal(0, _activationCount);
    }

    [Fact]
    public void Tick_PassMouseRule_NeverActivates()
    {
        _rules.SetRules(new[] { new WindowRule { ProcessName = "app.exe", PassMouse = true } });

        _service.Tick();
        _clock.Advance(500);
        _service.Tick();

        Assert.Equal(0, _activationCount);
    }

    [Fact]
    public void Tick_OtherRuleStillEligible()
    {
        _config.FocusFollowsMouse = true;
        _rules.SetRules(new[] { new WindowRule { ProcessName = "app.exe", PassKeys = false } });

        _service.Tick();
        _clock.Advance(500);
        _service.Tick();

        Assert.Equal(1, _activationCount);
    }

    // ==================== PAN/ZOOM RECHECK ====================

    [Fact]
    public void Tick_CommitResetsDwell()
    {
        _config.FocusFollowsMouse = true;
        _service.Tick();                      // dwell starts
        _clock.Advance(80);
        _service.Tick();

        _canvas.Commit();                     // pan/zoom settled
        _clock.Advance(99);
        _service.Tick();                      // dwell restarts at 1179, not 1000
        Assert.Equal(0, _activationCount);

        _clock.Advance(100);
        _service.Tick();
        Assert.Equal(1, _activationCount);
    }

    [Fact]
    public void Dispose_StopsTimer()
    {
        _config.FocusFollowsMouse = true;
        _config.RaiseChanged();
        Assert.True(_service.IsTimerRunning);

        _service.Dispose();
        Assert.False(_service.IsTimerRunning);
    }
}