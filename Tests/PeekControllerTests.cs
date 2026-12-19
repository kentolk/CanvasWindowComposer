using System;
using Xunit;

namespace CanvasDesktop.Tests;

public class PeekControllerTests
{
    private sealed class Harness
    {
        public FakeClock Clock = new();
        public PeekController Controller;
        public int ThresholdEvents;

        public Harness(long holdDelayMs = PeekController.DefaultHoldDelayMs)
        {
            Controller = new PeekController(Clock);
            Controller.HoldDelayMs = holdDelayMs;
            Controller.HoldThresholdReached += () => ThresholdEvents++;
        }

        public bool Begin(double camX = 10, double camY = 20, double zoom = 1.0, IntPtr? hwnd = null)
            => Controller.BeginHold(camX, camY, zoom, hwnd ?? new IntPtr(7));
    }

    // ==================== SNAPSHOT ====================

    [Fact]
    public void BeginHold_SnapshotsCameraAndWindow()
    {
        var h = new Harness();

        Assert.True(h.Begin(camX: 100, camY: -50, zoom: 0.5, hwnd: new IntPtr(42)));

        Assert.Equal(100, h.Controller.SavedCameraX);
        Assert.Equal(-50, h.Controller.SavedCameraY);
        Assert.Equal(0.5, h.Controller.SavedCameraZoom);
        Assert.Equal(new IntPtr(42), h.Controller.SavedHWnd);
        Assert.Equal(PeekPhase.Holding, h.Controller.Phase);
        Assert.True(h.Controller.IsGestureActive);
    }

    [Fact]
    public void BeginHold_WhileActive_IsANestedPressAndKeepsTheSnapshot()
    {
        var h = new Harness();
        h.Begin(camX: 1, camY: 2, zoom: 0.3);
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();
        Assert.Equal(PeekPhase.Peeking, h.Controller.Phase);

        Assert.False(h.Begin(camX: 999, camY: 999, zoom: 0.9, hwnd: new IntPtr(1)));

        // The original snapshot survives the nested press.
        Assert.Equal(1, h.Controller.SavedCameraX);
        Assert.Equal(2, h.Controller.SavedCameraY);
        Assert.Equal(0.3, h.Controller.SavedCameraZoom);
        Assert.Equal(new IntPtr(7), h.Controller.SavedHWnd);
    }

    // ==================== SHORT PRESS VS HOLD ====================

    [Fact]
    public void Release_BelowThreshold_IsAShortPress()
    {
        var h = new Harness();
        h.Begin();
        h.Clock.Advance(PeekController.DefaultHoldDelayMs - 1);

        Assert.True(h.Controller.Release());
        Assert.Equal(PeekPhase.Idle, h.Controller.Phase);
        Assert.False(h.Controller.IsGestureActive);
        Assert.Equal(0, h.ThresholdEvents);
    }

    [Fact]
    public void Tick_AtThreshold_BecomesAPeekAndFiresOnce()
    {
        var h = new Harness();
        h.Begin();

        h.Clock.Advance(PeekController.DefaultHoldDelayMs - 1);
        Assert.False(h.Controller.Tick());
        Assert.Equal(PeekPhase.Holding, h.Controller.Phase);
        Assert.Equal(0, h.ThresholdEvents);

        h.Clock.Advance(1);
        Assert.True(h.Controller.Tick());
        Assert.Equal(PeekPhase.Peeking, h.Controller.Phase);
        Assert.Equal(1, h.ThresholdEvents);

        // Further ticks never re-fire the threshold.
        h.Clock.Advance(1000);
        Assert.False(h.Controller.Tick());
        Assert.Equal(1, h.ThresholdEvents);
    }

    [Fact]
    public void Release_AfterThreshold_StartsTheReturn()
    {
        var h = new Harness();
        h.Begin();
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();

        Assert.False(h.Controller.Release());
        Assert.Equal(PeekPhase.Returning, h.Controller.Phase);
        Assert.Equal(1, h.ThresholdEvents);
    }

    [Fact]
    public void Release_WhileReturning_DoesNothing()
    {
        var h = new Harness();
        h.Begin();
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();
        h.Controller.Release();

        Assert.False(h.Controller.Release());
        Assert.Equal(PeekPhase.Returning, h.Controller.Phase);
    }

    [Fact]
    public void HoldDelayMs_IsConfigurable_AndIgnoresNonPositive()
    {
        var h = new Harness(holdDelayMs: 100);
        h.Begin();
        h.Clock.Advance(100);
        Assert.True(h.Controller.Tick());

        var h2 = new Harness();
        h2.Controller.HoldDelayMs = -5;
        Assert.Equal(PeekController.DefaultHoldDelayMs, h2.Controller.HoldDelayMs);
        h2.Begin();
        h2.Clock.Advance(PeekController.DefaultHoldDelayMs);
        Assert.True(h2.Controller.Tick());
    }

    // ==================== COMMIT / CANCEL ====================

    [Fact]
    public void CommitPeek_IdlesWithoutTouchingTheSnapshot()
    {
        var h = new Harness();
        h.Begin(camX: 5, camY: 6, zoom: 0.7);
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();

        h.Controller.CommitPeek();

        Assert.Equal(PeekPhase.Idle, h.Controller.Phase);
        Assert.False(h.Controller.IsGestureActive);
        // The snapshot stays readable so the caller can still log/inspect it.
        Assert.Equal(5, h.Controller.SavedCameraX);
        Assert.Equal(6, h.Controller.SavedCameraY);
        Assert.Equal(0.7, h.Controller.SavedCameraZoom);
    }

    [Fact]
    public void CommitPeek_WhileIdle_IsANoOp()
    {
        var h = new Harness();
        h.Controller.CommitPeek();
        Assert.Equal(PeekPhase.Idle, h.Controller.Phase);
    }

    [Fact]
    public void CancelPeek_IdlesFromEveryActivePhase()
    {
        var h = new Harness();
        h.Begin();
        h.Controller.CancelPeek();
        Assert.Equal(PeekPhase.Idle, h.Controller.Phase);

        h.Begin();
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();
        h.Controller.CancelPeek();
        Assert.Equal(PeekPhase.Idle, h.Controller.Phase);

        h.Begin();
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();
        h.Controller.Release();
        h.Controller.CancelPeek();
        Assert.Equal(PeekPhase.Idle, h.Controller.Phase);
    }

    [Fact]
    public void EndPeek_AfterTheReturnFlight_IdlesTheGesture()
    {
        var h = new Harness();
        h.Begin();
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();
        h.Controller.Release();

        h.Controller.EndPeek();

        Assert.Equal(PeekPhase.Idle, h.Controller.Phase);
        Assert.False(h.Controller.IsGestureActive);
    }

    // ==================== TICK GUARDS ====================

    [Fact]
    public void Tick_OutsideHolding_NeverAdvances()
    {
        var h = new Harness();

        // Idle.
        Assert.False(h.Controller.Tick());

        // Peeking / Returning: the threshold already fired, ticks are inert.
        h.Begin();
        h.Clock.Advance(PeekController.DefaultHoldDelayMs);
        h.Controller.Tick();
        Assert.False(h.Controller.Tick());
        h.Controller.Release();
        Assert.False(h.Controller.Tick());
        Assert.Equal(1, h.ThresholdEvents);
    }
}