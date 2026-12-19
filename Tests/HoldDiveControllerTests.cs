using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// The pure hold-and-dive FSM (step 15): short tap vs hold past the
/// threshold, auto-repeat and duplicate presses ignored, Esc/timeout cancel,
/// and the commit lifecycle.
/// </summary>
public class HoldDiveControllerTests
{
    private sealed class Harness
    {
        public FakeClock Clock = new();
        public HoldDiveController Controller;
        public int ThresholdReached;
        public int TapReleased;
        public int DiveCommitted;
        public int DiveCancelled;

        public Harness()
        {
            Controller = new HoldDiveController(Clock);
            Controller.HoldThresholdReached += () => ThresholdReached++;
            Controller.TapReleased += () => TapReleased++;
            Controller.DiveCommitted += () => DiveCommitted++;
            Controller.DiveCancelled += () => DiveCancelled++;
        }

        public void Press() => Controller.OnKeyDown(isRepeat: false);
    }

    // ==================== short tap ====================

    [Fact]
    public void ShortTap_ReleaseBeforeThreshold_IsATap()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(100);
        h.Controller.Tick();

        h.Controller.OnKeyUp();

        Assert.Equal(1, h.TapReleased);
        Assert.Equal(0, h.DiveCommitted);
        Assert.Equal(0, h.ThresholdReached);
        Assert.Equal(HoldDivePhase.Idle, h.Controller.Phase);
    }

    [Fact]
    public void Release_JustBelowTheThreshold_IsStillATap()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(HoldDiveController.HoldThresholdMs - 1);
        h.Controller.Tick();

        h.Controller.OnKeyUp();

        Assert.Equal(1, h.TapReleased);
        Assert.Equal(0, h.DiveCommitted);
    }

    // ==================== hold ====================

    [Fact]
    public void Hold_PastTheThreshold_EntersDiving()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(HoldDiveController.HoldThresholdMs);
        h.Controller.Tick();

        Assert.Equal(HoldDivePhase.Diving, h.Controller.Phase);
        Assert.Equal(1, h.ThresholdReached);
        Assert.Equal(0, h.TapReleased);
    }

    [Fact]
    public void Hold_ThenRelease_CommitsTheDive()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(HoldDiveController.HoldThresholdMs);
        h.Controller.Tick();

        h.Controller.OnKeyUp();

        Assert.Equal(1, h.DiveCommitted);
        Assert.Equal(0, h.TapReleased);
        Assert.Equal(HoldDivePhase.Committing, h.Controller.Phase);

        h.Controller.Complete();
        Assert.Equal(HoldDivePhase.Idle, h.Controller.Phase);
    }

    // ==================== auto-repeat / duplicate presses ====================

    [Fact]
    public void AutoRepeat_DoesNotRestartTheHoldTimer()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(100);
        h.Controller.OnKeyDown(isRepeat: true); // Windows repeat — must be ignored

        // The threshold hits HoldThresholdMs after the FIRST press even
        // though the repeat arrived at 100ms; a restarted timer would still
        // be WaitingHold.
        h.Clock.Advance(HoldDiveController.HoldThresholdMs - 100);
        h.Controller.Tick();

        Assert.Equal(HoldDivePhase.Diving, h.Controller.Phase);
        Assert.Equal(1, h.ThresholdReached);
    }

    [Fact]
    public void SecondNonRepeatPress_WhileActive_IsIgnored()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(50);
        h.Press(); // duplicate physical press — swallowed

        h.Clock.Advance(100); // 150ms since the FIRST press: below threshold
        h.Controller.Tick();

        Assert.Equal(HoldDivePhase.WaitingHold, h.Controller.Phase);
        Assert.Equal(0, h.ThresholdReached);
    }

    // ==================== cancel ====================

    [Fact]
    public void Cancel_DuringWaitingHold_FiresDiveCancelled()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(50);

        h.Controller.Cancel();

        Assert.Equal(HoldDivePhase.Cancelled, h.Controller.Phase);
        Assert.Equal(1, h.DiveCancelled);
        Assert.Equal(0, h.TapReleased);

        // A release after cancelling is inert — the gesture is already dead.
        h.Controller.OnKeyUp();
        Assert.Equal(0, h.TapReleased);
        Assert.Equal(0, h.DiveCommitted);
    }

    [Fact]
    public void Cancel_DuringDiving_FiresDiveCancelled()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(HoldDiveController.HoldThresholdMs);
        h.Controller.Tick();

        h.Controller.Cancel();

        Assert.Equal(HoldDivePhase.Cancelled, h.Controller.Phase);
        Assert.Equal(1, h.DiveCancelled);
        Assert.Equal(0, h.DiveCommitted);
    }

    [Fact]
    public void Cancel_WhenIdle_DoesNothing()
    {
        var h = new Harness();

        h.Controller.Cancel();

        Assert.Equal(HoldDivePhase.Idle, h.Controller.Phase);
        Assert.Equal(0, h.DiveCancelled);
    }

    [Fact]
    public void PressAfterCancel_ArmsAFreshHold()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(50);
        h.Controller.Cancel();

        h.Press();
        h.Clock.Advance(HoldDiveController.HoldThresholdMs);
        h.Controller.Tick();

        Assert.Equal(HoldDivePhase.Diving, h.Controller.Phase);
        Assert.Equal(1, h.ThresholdReached);
    }

    [Fact]
    public void MaxHoldTimeout_CancelsAStuckHold()
    {
        var h = new Harness();
        h.Press();

        h.Clock.Advance(1000);
        h.Controller.Tick();
        Assert.Equal(HoldDivePhase.Diving, h.Controller.Phase);

        h.Clock.Advance(HoldDiveController.MaxHoldMs - 900);
        h.Controller.Tick();

        Assert.Equal(HoldDivePhase.Cancelled, h.Controller.Phase);
        Assert.Equal(1, h.DiveCancelled);
    }

    // ==================== inert states ====================

    [Fact]
    public void Tick_WhenIdle_DoesNothing()
    {
        var h = new Harness();

        h.Controller.Tick();

        Assert.Equal(HoldDivePhase.Idle, h.Controller.Phase);
        Assert.Equal(0, h.ThresholdReached);
    }

    [Fact]
    public void OnKeyUp_WhenIdleOrCancelled_RaisesNothing()
    {
        var h = new Harness();
        h.Controller.OnKeyUp();
        h.Controller.Cancel();
        h.Controller.OnKeyUp();

        Assert.Equal(0, h.TapReleased);
        Assert.Equal(0, h.DiveCommitted);
    }

    [Fact]
    public void Complete_WhenNotCommitting_LeavesThePhaseAlone()
    {
        var h = new Harness();
        h.Press();
        h.Clock.Advance(HoldDiveController.HoldThresholdMs);
        h.Controller.Tick();

        h.Controller.Complete();

        Assert.Equal(HoldDivePhase.Diving, h.Controller.Phase);
    }

    // ==================== IsActive ====================

    [Fact]
    public void IsActive_TracksTheGesturePhases()
    {
        var h = new Harness();
        Assert.False(h.Controller.IsActive);

        h.Press();
        Assert.True(h.Controller.IsActive);

        h.Clock.Advance(HoldDiveController.HoldThresholdMs);
        h.Controller.Tick();
        Assert.True(h.Controller.IsActive);

        h.Controller.OnKeyUp();
        Assert.True(h.Controller.IsActive); // Committing still owns the key

        h.Controller.Complete();
        Assert.False(h.Controller.IsActive);
    }
}