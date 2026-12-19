using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure hysteresis tests for <see cref="AudioHighlightTracker"/>: the
/// on/off delays, the flicker guard against track-gap pauses, per-pid
/// independence and the reset path.
/// </summary>
public class AudioHighlightTrackerTests
{
    private static HashSet<uint> Sounding(params uint[] pids) => new(pids);

    [Fact]
    public void LightsUp_OnlyAfterContinuousOnDelay()
    {
        var tracker = new AudioHighlightTracker();

        tracker.Update(Sounding(7), 0);
        tracker.Update(Sounding(7), AudioHighlightTracker.OnDelayMs - 1);
        Assert.Empty(tracker.HighlightedPids);

        tracker.Update(Sounding(7), AudioHighlightTracker.OnDelayMs);
        Assert.Contains(7u, tracker.HighlightedPids);
    }

    [Fact]
    public void Extinguishes_AfterOffDelaySilence()
    {
        var tracker = new AudioHighlightTracker();
        tracker.Update(Sounding(7), 0);
        tracker.Update(Sounding(7), AudioHighlightTracker.OnDelayMs);
        Assert.Contains(7u, tracker.HighlightedPids);

        // Silence starts at 800; one millisecond short of the off delay the
        // pid is still lit.
        tracker.Update(Sounding(), AudioHighlightTracker.OnDelayMs);
        tracker.Update(Sounding(),
            AudioHighlightTracker.OnDelayMs + AudioHighlightTracker.OffDelayMs - 1);
        Assert.Contains(7u, tracker.HighlightedPids);

        tracker.Update(Sounding(),
            AudioHighlightTracker.OnDelayMs + AudioHighlightTracker.OffDelayMs);
        Assert.Empty(tracker.HighlightedPids);
    }

    [Fact]
    public void ShortPause_StaysLit_ThenRelightsWithoutFullDelay()
    {
        var tracker = new AudioHighlightTracker();
        tracker.Update(Sounding(7), 0);
        tracker.Update(Sounding(7), AudioHighlightTracker.OnDelayMs);
        Assert.Contains(7u, tracker.HighlightedPids);

        // A 100ms track gap: silence below the off delay, then sound again.
        tracker.Update(Sounding(), 1000);
        tracker.Update(Sounding(7), 1100);
        tracker.Update(Sounding(7), 20_000);
        Assert.Contains(7u, tracker.HighlightedPids);
    }

    [Fact]
    public void BrokenStreak_RestartsTheOnDelay()
    {
        var tracker = new AudioHighlightTracker();

        // 700ms of sound, a pause, then sound again: the second streak needs
        // its own full 800ms from the resound.
        tracker.Update(Sounding(7), 0);
        tracker.Update(Sounding(), 700);
        tracker.Update(Sounding(7), 700);
        tracker.Update(Sounding(7), 1400);
        Assert.Empty(tracker.HighlightedPids);

        tracker.Update(Sounding(7), 1500);
        Assert.Contains(7u, tracker.HighlightedPids);
    }

    [Fact]
    public void EmptySet_NeverLightsUp()
    {
        var tracker = new AudioHighlightTracker();

        for (long t = 0; t <= 10_000; t += 250)
            tracker.Update(Sounding(), t);

        Assert.Empty(tracker.HighlightedPids);
    }

    [Fact]
    public void MultiplePids_TrackIndependentStreaks()
    {
        var tracker = new AudioHighlightTracker();

        tracker.Update(Sounding(1, 2), 0);
        tracker.Update(Sounding(1), 800);
        Assert.Contains(1u, tracker.HighlightedPids);
        Assert.DoesNotContain(2u, tracker.HighlightedPids);

        // Pid 2 resounds later: its streak starts fresh at 1700.
        tracker.Update(Sounding(1, 2), 1700);
        tracker.Update(Sounding(1, 2), 2499);
        Assert.DoesNotContain(2u, tracker.HighlightedPids);
        tracker.Update(Sounding(1, 2), 2500);
        Assert.Contains(2u, tracker.HighlightedPids);
    }

    [Fact]
    public void Reset_ClearsStateAndStreaks()
    {
        var tracker = new AudioHighlightTracker();
        tracker.Update(Sounding(7), 0);
        tracker.Update(Sounding(7), 800);
        Assert.Contains(7u, tracker.HighlightedPids);

        tracker.Reset();
        Assert.Empty(tracker.HighlightedPids);

        // The old streak is gone: sound from 5000 needs its own full delay.
        tracker.Update(Sounding(7), 5000);
        tracker.Update(Sounding(7), 5799);
        Assert.Empty(tracker.HighlightedPids);
        tracker.Update(Sounding(7), 5800);
        Assert.Contains(7u, tracker.HighlightedPids);
    }

    [Fact]
    public void ExtinguishedPid_RelaightsOnlyAfterFullOnDelay()
    {
        var tracker = new AudioHighlightTracker();
        tracker.Update(Sounding(7), 0);
        tracker.Update(Sounding(7), 800);
        tracker.Update(Sounding(), 800);
        tracker.Update(Sounding(), 2000);
        Assert.Empty(tracker.HighlightedPids);

        // Relight: the streak from 2100 needs 800ms of its own.
        tracker.Update(Sounding(7), 2100);
        tracker.Update(Sounding(7), 2899);
        Assert.Empty(tracker.HighlightedPids);
        tracker.Update(Sounding(7), 2900);
        Assert.Contains(7u, tracker.HighlightedPids);
    }
}