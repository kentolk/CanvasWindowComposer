using System;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Service-level tests for <see cref="AudioHighlightService"/>: timer gating,
/// the pid-to-window binding (including the multi-window browser case), the
/// threshold pass-through, the change event and the disable path.
/// </summary>
public class AudioHighlightServiceTests : IDisposable
{
    private const uint BrowserPid = 7;
    private const uint OtherPid = 9;

    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeAudioActivityProvider _provider = new();
    private readonly FakeClock _clock = new(1000);
    private readonly AudioHighlightService _service;

    private readonly IntPtr _browserA = (IntPtr)42;
    private readonly IntPtr _browserB = (IntPtr)43;
    private readonly IntPtr _other = (IntPtr)44;

    private int _highlightChanges;

    public AudioHighlightServiceTests()
    {
        _config.EnableAudioHighlight = true;

        // Two windows of one browser process plus one window of another: the
        // multi-window binding must light both browser windows together.
        _api.AddWindow(_browserA, 0, 0, 100, 100, pid: BrowserPid, title: "Browser A");
        _api.AddWindow(_browserB, 200, 0, 100, 100, pid: BrowserPid, title: "Browser B");
        _api.AddWindow(_other, 400, 0, 100, 100, pid: OtherPid, title: "Other");
        _api.Processes[BrowserPid] = ("browser.exe", @"C:\browser.exe");
        _api.Processes[OtherPid] = ("other.exe", @"C:\other.exe");
        _canvas.SetWindow(_browserA, 0, 0, 100, 100);
        _canvas.SetWindow(_browserB, 200, 0, 100, 100);
        _canvas.SetWindow(_other, 400, 0, 100, 100);

        _service = new AudioHighlightService(_canvas, _api, _provider, _config, _clock);
        _service.HighlightChanged += () => _highlightChanges++;
    }

    public void Dispose() => _service.Dispose();

    /// <summary>Sound the browser past the tracker's on delay.</summary>
    private void SoundBrowser()
    {
        _provider.SetSounding(BrowserPid);
        _service.Tick();                        // streak starts
        _clock.Advance(AudioHighlightTracker.OnDelayMs);
        _service.Tick();                        // streak >= OnDelayMs
    }

    // ==================== timer gating ====================

    [Fact]
    public void Timer_RunsOnlyWhenFlagOn()
    {
        Assert.True(_service.IsTimerRunning);

        _config.EnableAudioHighlight = false;
        _config.RaiseChanged();
        Assert.False(_service.IsTimerRunning);

        _config.EnableAudioHighlight = true;
        _config.RaiseChanged();
        Assert.True(_service.IsTimerRunning);
    }

    [Fact]
    public void Tick_FlagOff_DoesNotPoll()
    {
        _config.EnableAudioHighlight = false;
        _config.RaiseChanged();
        _service.Tick();

        Assert.Equal(0, _provider.CallCount);
    }

    // ==================== binding ====================

    [Fact]
    public void Tick_LightsEveryWindowOfTheSoundingPid()
    {
        SoundBrowser();

        Assert.Contains(_browserA, _service.HighlightedWindows);
        Assert.Contains(_browserB, _service.HighlightedWindows);
        Assert.DoesNotContain(_other, _service.HighlightedWindows);
        Assert.Equal(1, _highlightChanges);
    }

    [Fact]
    public void Tick_StableSet_DoesNotFireAgain()
    {
        SoundBrowser();
        _service.Tick();
        _service.Tick();

        Assert.Equal(1, _highlightChanges);
    }

    [Fact]
    public void Tick_SilenceBelowOffDelay_StaysLitWithoutEvent()
    {
        SoundBrowser();

        // The silence streak starts at the first silent poll; one millisecond
        // short of the off delay the windows are still lit, no event.
        _provider.SetSounding();
        _service.Tick();
        _clock.Advance(AudioHighlightTracker.OffDelayMs - 1);
        _service.Tick();

        Assert.Contains(_browserA, _service.HighlightedWindows);
        Assert.Equal(1, _highlightChanges);
    }

    [Fact]
    public void Tick_SilenceBeyondOffDelay_ClearsAndFires()
    {
        SoundBrowser();

        _provider.SetSounding();
        _service.Tick();                       // silence streak starts here
        _clock.Advance(AudioHighlightTracker.OffDelayMs + 1);
        _service.Tick();

        Assert.Empty(_service.HighlightedWindows);
        Assert.Equal(2, _highlightChanges);
    }

    // ==================== config plumbing ====================

    [Fact]
    public void Tick_ThresholdGoesToTheProvider()
    {
        _service.Tick();
        Assert.Equal(_config.AudioPeakThreshold, _provider.LastThreshold);

        _config.AudioPeakThreshold = 0.5;
        _service.Tick();
        Assert.Equal(0.5, _provider.LastThreshold);
    }

    [Fact]
    public void Disable_ClearsHighlightsAndStopsTimer()
    {
        SoundBrowser();
        Assert.Contains(_browserA, _service.HighlightedWindows);

        _config.EnableAudioHighlight = false;
        _config.RaiseChanged();

        Assert.False(_service.IsTimerRunning);
        Assert.Empty(_service.HighlightedWindows);
        Assert.Equal(2, _highlightChanges);
    }

    [Fact]
    public void Dispose_StopsTimerAndIgnoresConfigChanges()
    {
        _service.Dispose();
        Assert.False(_service.IsTimerRunning);

        // A late config event after disposal must not resurrect anything.
        _config.EnableAudioHighlight = false;
        _config.RaiseChanged();
        Assert.False(_service.IsTimerRunning);
    }
}