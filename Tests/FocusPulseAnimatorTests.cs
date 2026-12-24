using System;
using System.Collections.Generic;
using System.Drawing;
using Xunit;

namespace CanvasDesktop.Tests;

public class FocusPulseAnimatorTests
{
    private static IntPtr H(int n) => (IntPtr)n;

    // ==================== Trigger / cooldown ====================

    [Fact]
    public void Trigger_ZeroHandle_IsRefused()
    {
        var animator = new FocusPulseAnimator();
        Assert.False(animator.Trigger(IntPtr.Zero, 0));
        Assert.False(animator.IsActive);
    }

    [Fact]
    public void Trigger_SameWindowWithinCooldown_IsRefused()
    {
        var animator = new FocusPulseAnimator(cooldownMs: 600);

        Assert.True(animator.Trigger(H(1), 0));
        // The Alt+Tab strobe case: the same window comes back too soon.
        Assert.False(animator.Trigger(H(1), 500));
        // Past the cooldown the window may pulse again.
        Assert.True(animator.Trigger(H(1), 650));
    }

    [Fact]
    public void Trigger_DifferentWindow_PulsesImmediately()
    {
        var animator = new FocusPulseAnimator(cooldownMs: 600);

        Assert.True(animator.Trigger(H(1), 0));
        Assert.True(animator.Trigger(H(2), 100));
        Assert.Equal(H(2), animator.CurrentHWnd);
    }

    // ==================== Curve ====================

    [Fact]
    public void Rise_IsMonotonicallyIncreasing_UpToMaxAlpha()
    {
        var animator = new FocusPulseAnimator(durationMs: 500, fadeInMs: 160, maxAlpha: 0.25);
        Assert.True(animator.Trigger(H(1), 0));

        double previous = -1;
        for (int t = 0; t <= 160; t += 8)
        {
            double alpha = animator.Tick(t);
            Assert.InRange(alpha, 0.0, 0.25);
            Assert.True(alpha >= previous, $"alpha dropped during the rise at t={t}");
            previous = alpha;
        }
        // The rise peaks exactly at MaxAlpha when the fade-in ends.
        Assert.Equal(0.25, animator.Tick(160), 6);
    }

    [Fact]
    public void Fall_IsMonotonicallyDecreasing_ToZero()
    {
        var animator = new FocusPulseAnimator(durationMs: 500, fadeInMs: 160, maxAlpha: 0.25);
        Assert.True(animator.Trigger(H(1), 0));
        Assert.Equal(0.25, animator.Tick(160), 6);

        double previous = 0.25;
        for (int t = 168; t < 500; t += 8)
        {
            double alpha = animator.Tick(t);
            Assert.InRange(alpha, 0.0, 0.25);
            Assert.True(alpha <= previous + 1e-9, $"alpha rose during the fall at t={t}");
            previous = alpha;
        }
    }

    [Fact]
    public void Pulse_CompletesOnce_AtTheFullDuration()
    {
        var animator = new FocusPulseAnimator(durationMs: 500, fadeInMs: 160);
        Assert.True(animator.Trigger(H(1), 1000));

        // The last millisecond inside the pulse is still inside — just
        // almost fully faded.
        Assert.True(animator.Tick(1499) < 0.001);
        Assert.True(animator.IsActive);
        Assert.Equal(0, animator.Tick(1500));  // the pulse ends here
        Assert.False(animator.IsActive);
        // Further ticks stay silent instead of re-arming anything.
        Assert.Equal(0, animator.Tick(2000));
    }

    [Fact]
    public void Tick_BeforeTheTriggeredInstant_ClampsToTheStart()
    {
        var animator = new FocusPulseAnimator();
        Assert.True(animator.Trigger(H(1), 5000));
        // A clock that ran backwards must not produce negative alpha.
        Assert.Equal(0, animator.Tick(4900));
        Assert.True(animator.IsActive);
    }

    [Fact]
    public void Cancel_StopsThePulseMidFlight()
    {
        var animator = new FocusPulseAnimator();
        Assert.True(animator.Trigger(H(1), 0));
        animator.Tick(80);

        animator.Cancel();
        Assert.False(animator.IsActive);
        Assert.Equal(0, animator.Tick(100));
    }

    [Fact]
    public void Constructor_ClampsOutOfRangeParameters()
    {
        var animator = new FocusPulseAnimator(durationMs: 1, fadeInMs: 5000, maxAlpha: 5.0);
        Assert.Equal(1.0, animator.MaxAlpha);
        Assert.True(animator.Trigger(H(1), 0));
        // Degenerate durations still complete cleanly.
        Assert.Equal(0, animator.Tick(2));
        Assert.False(animator.IsActive);
    }
}

public sealed class FocusPulseServiceTests : IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeScreens _screens = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeClock _clock = new();
    private readonly List<(double Alpha, Rectangle Rect)> _renders = new();
    private int _hideCount;
    private readonly FocusPulseService _service;
    private int _nextHandle = 40;

    public FocusPulseServiceTests()
    {
        _config.EnableFocusPulse = true;
        _service = new FocusPulseService(_canvas, _api, _screens, _config, _input, _clock,
            render: (alpha, rect) => _renders.Add((alpha, rect)),
            hide: () => _hideCount++);
    }

    public void Dispose() => _service.Dispose();

    private IntPtr AddWindow(int x = 100, int y = 100, int w = 400, int h = 300)
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        _api.AddWindow(hWnd, x, y, w, h, pid: 1, title: "Test");
        _canvas.SetWindow(hWnd, x, y, w, h);
        return hWnd;
    }

    [Fact]
    public void FlagOff_DoesNothing()
    {
        _config.EnableFocusPulse = false;
        IntPtr hWnd = AddWindow();

        _input.RaiseWindowFocused(hWnd);

        Assert.Empty(_renders);
        Assert.False(_service.IsPulseActive);
    }

    [Fact]
    public void ReduceMotion_SuppressesThePulse()
    {
        _config.ReduceMotion = true;
        IntPtr hWnd = AddWindow();

        _input.RaiseWindowFocused(hWnd);

        Assert.Empty(_renders);
        Assert.False(_service.IsPulseActive);
    }

    [Fact]
    public void FocusOnTrackedWindow_RendersTheFrameAtItsScreenRect()
    {
        IntPtr hWnd = AddWindow();

        _input.RaiseWindowFocused(hWnd);

        Assert.True(_service.IsPulseActive);
        Assert.NotEmpty(_renders);
        Assert.Equal(new Rectangle(100, 100, 400, 300), _renders[0].Rect);
    }

    [Fact]
    public void Pulse_RisesAndThenHidesItselfOnCompletion()
    {
        IntPtr hWnd = AddWindow();
        _input.RaiseWindowFocused(hWnd);
        Assert.Equal(0, _renders[0].Alpha); // the very first frame sits at zero

        _clock.Advance(80);
        _service.TickOnce();
        double rising = _renders[^1].Alpha;
        Assert.InRange(rising, 0.001, 0.25);

        _clock.Advance(340); // deep into the fall (t=420 of 500)
        _service.TickOnce();
        Assert.True(_renders[^1].Alpha < rising);

        _clock.Advance(100); // past the 500ms total
        _service.TickOnce();
        Assert.False(_service.IsPulseActive);
        Assert.True(_hideCount >= 1);
    }

    [Fact]
    public void RefocusOfTheSameWindow_WithinCooldown_DoesNotRestart()
    {
        IntPtr hWnd = AddWindow();
        _input.RaiseWindowFocused(hWnd);
        int rendersAfterFirst = _renders.Count;

        _clock.Advance(100);
        _input.RaiseWindowFocused(hWnd);

        // No new pulse was armed: the render count stays where it was.
        Assert.Equal(rendersAfterFirst, _renders.Count);
        Assert.True(_service.IsPulseActive);
    }

    [Fact]
    public void FocusOnAnotherWindow_RetriggersImmediately()
    {
        IntPtr first = AddWindow();
        IntPtr second = AddWindow(600, 200, 300, 200);
        _input.RaiseWindowFocused(first);

        _clock.Advance(50);
        _input.RaiseWindowFocused(second);

        Assert.True(_service.IsPulseActive);
        Assert.Equal(new Rectangle(600, 200, 300, 200), _renders[^1].Rect);
    }

    [Fact]
    public void Pulse_FramesTheNativeWindowRect_NotTheWorldProjection()
    {
        // The world rect drifts to (5000,5000) — an async move, an external
        // drag or a maximized window the canvas never re-syncs. The frame
        // must land on the window as it really is, not where the canvas
        // believes it to be.
        IntPtr hWnd = AddWindow();
        _canvas.SetWindow(hWnd, 5000, 5000, 400, 300);

        _input.RaiseWindowFocused(hWnd);

        Assert.Equal(new Rectangle(100, 100, 400, 300), _renders[0].Rect);
    }

    [Fact]
    public void Pulse_MaximizedWindow_FramesTheRealWorkArea()
    {
        // Maximized = the whole work area (1040px high, the taskbar takes
        // the rest) — not "covers any monitor", so the pulse does fire.
        IntPtr hWnd = AddWindow(0, 0, 1920, 1040);
        _canvas.SetWindow(hWnd, 5000, 5000, 400, 300);

        _input.RaiseWindowFocused(hWnd);

        Assert.Equal(new Rectangle(0, 0, 1920, 1040), _renders[0].Rect);
    }

    [Fact]
    public void Pulse_FollowsTheWindowWhenItMovesMidFlight()
    {
        IntPtr hWnd = AddWindow();
        _input.RaiseWindowFocused(hWnd);
        Assert.Equal(new Rectangle(100, 100, 400, 300), _renders[0].Rect);

        // The user drags the window while the pulse is still in flight.
        _api.Windows[hWnd].X = 300;
        _api.Windows[hWnd].Y = 250;
        _clock.Advance(100);
        _service.TickOnce();

        Assert.Equal(new Rectangle(300, 250, 400, 300), _renders[^1].Rect);
    }

    [Fact]
    public void MinimizedWindow_IsSkipped()
    {
        IntPtr hWnd = AddWindow();
        _canvas.CollapseWindow(hWnd);

        _input.RaiseWindowFocused(hWnd);

        Assert.Empty(_renders);
    }

    [Fact]
    public void PinnedWindow_IsSkipped()
    {
        IntPtr hWnd = AddWindow();
        _canvas.SetPinnedToScreen(hWnd, true);

        _input.RaiseWindowFocused(hWnd);

        Assert.Empty(_renders);
    }

    [Fact]
    public void FullscreenWindow_IsSkipped()
    {
        // Covers the whole (0,0,1920,1080) monitor — a game/video.
        IntPtr hWnd = AddWindow(0, 0, 1920, 1080);

        _input.RaiseWindowFocused(hWnd);

        Assert.Empty(_renders);
    }

    [Fact]
    public void UntrackedWindow_IsSkipped()
    {
        _input.RaiseWindowFocused((IntPtr)999);
        Assert.Empty(_renders);
    }

    [Fact]
    public void SetPaused_HoldsNewPulsesAndCancelsTheInFlightOne()
    {
        IntPtr hWnd = AddWindow();
        _input.RaiseWindowFocused(hWnd);
        Assert.True(_service.IsPulseActive);

        _service.SetPaused(true);
        Assert.False(_service.IsPulseActive);
        Assert.True(_hideCount >= 1);

        IntPtr other = AddWindow(600, 100, 300, 300);
        int rendersWhilePaused = _renders.Count;
        _clock.Advance(1000); // cooldown is over — only the pause blocks
        _input.RaiseWindowFocused(other);
        Assert.Equal(rendersWhilePaused, _renders.Count);

        _service.SetPaused(false);
        _input.RaiseWindowFocused(other);
        Assert.True(_service.IsPulseActive);
    }

    [Fact]
    public void Dispose_StopsRespondingToFocus()
    {
        IntPtr hWnd = AddWindow();
        _service.Dispose();

        _input.RaiseWindowFocused(hWnd);

        Assert.Empty(_renders);
    }

    [Fact]
    public void ConfigChange_EndsAnInFlightPulse()
    {
        IntPtr hWnd = AddWindow();
        _input.RaiseWindowFocused(hWnd);
        Assert.True(_service.IsPulseActive);

        _config.EnableFocusPulse = false;
        _config.RaiseChanged();

        Assert.False(_service.IsPulseActive);
        Assert.True(_hideCount >= 1);
    }

    [Theory]
    [InlineData("#8AB4F8", 0x8A, 0xB4, 0xF8)]
    [InlineData("#8ab4f8", 0x8A, 0xB4, 0xF8)]
    [InlineData("8AB4F8", 0x8A, 0xB4, 0xF8)]
    [InlineData("  #FF0000  ", 0xFF, 0x00, 0x00)]
    public void ParsePulseColor_AcceptsHex(string raw, int r, int g, int b)
    {
        Color parsed = FocusPulseService.ParsePulseColor(raw);
        Assert.Equal(Color.FromArgb(255, r, g, b), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#GGG")]
    [InlineData("#12345")]     // five digits
    [InlineData("not-a-color")]
    public void ParsePulseColor_FallsBackToTheDefault(string? raw)
    {
        Assert.Equal(Color.FromArgb(255, 0x8A, 0xB4, 0xF8), FocusPulseService.ParsePulseColor(raw));
    }
}
