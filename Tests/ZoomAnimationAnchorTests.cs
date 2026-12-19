namespace CanvasDesktop.Tests;

public class ZoomAnimationAnchorTests
{
    private const double Min = 0.05;
    private const double Max = 1.0;

    private static ZoomAnimationAnchor New(FakeClock clock) => new(clock);

    [Fact]
    public void Tick_BeforeStart_ReturnsNull()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);

        Assert.False(anchor.IsAnimating);
        Assert.Null(anchor.Tick());
    }

    [Fact]
    public void Start_SameZoom_DoesNotAnimate()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        anchor.Start(0.5, 0.5, 100, 100, 10, 10, Min, Max);

        Assert.False(anchor.IsAnimating);
        Assert.Null(anchor.Tick());
    }

    [Fact]
    public void Start_ClampsBothEnds_AndKeepsAnimating()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        // Target beyond max clamps to max but still differs from start.
        anchor.Start(0.9, 5.0, 0, 0, 0, 0, Min, Max);
        Assert.True(anchor.IsAnimating);

        clock.Advance(1000);
        ZoomFrame? frame = anchor.Tick();
        Assert.NotNull(frame);
        Assert.Equal(Max, frame.Value.Zoom, 6);
    }

    [Fact]
    public void Tick_InterpolatesGeometrically_AndCompletesExactly()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        anchor.Start(0.2, 0.8, 100, 50, 0, 0, Min, Max, durationMs: 100);
        Assert.True(anchor.IsAnimating);

        clock.Advance(50);
        ZoomFrame? half = anchor.Tick();
        Assert.NotNull(half);
        // EaseOutCubic(0.5) = 0.875, so zoom = 0.2 * (0.8/0.2)^0.875.
        double expected = 0.2 * Math.Pow(0.8 / 0.2, 0.875);
        Assert.Equal(expected, half.Value.Zoom, 6);
        // Cursor at (0,0): anchor point stays exactly at its world position.
        Assert.Equal(100, half.Value.X, 6);
        Assert.Equal(50, half.Value.Y, 6);

        clock.Advance(50);
        ZoomFrame? done = anchor.Tick();
        Assert.NotNull(done);
        Assert.Equal(0.8, done.Value.Zoom, 6);
        Assert.False(anchor.IsAnimating);
        Assert.Null(anchor.Tick());
    }

    [Fact]
    public void Tick_KeepsAnchorWorldPointUnderCursorEveryFrame()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        anchor.Start(1.0, 0.25, 200, 100, 50, 25, Min, Max, durationMs: 100);

        foreach (long step in new long[] { 0, 30, 60, 100 })
        {
            clock.Advance(step);
            ZoomFrame? frame = anchor.Tick();
            Assert.NotNull(frame);
            // Inverse of the anchor pinning: virtual point maps back to the
            // anchor world point at this frame's zoom.
            double wx = frame.Value.X + 50 / frame.Value.Zoom;
            double wy = frame.Value.Y + 25 / frame.Value.Zoom;
            Assert.Equal(200, wx, 6);
            Assert.Equal(100, wy, 6);
        }
    }

    [Fact]
    public void Tick_ClampsIntermediateFramesToRange()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        anchor.Start(0.04, 1.0, 0, 0, 0, 0, Min, Max, durationMs: 100);

        clock.Advance(10);
        ZoomFrame? frame = anchor.Tick();
        Assert.NotNull(frame);
        // Start clamps to min (0.05); geometric path may dip below, frames
        // must never leave the valid range.
        Assert.InRange(frame.Value.Zoom, Min, Max);
    }

    [Fact]
    public void Start_MidFlight_RestartsFromReachedZoom()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        anchor.Start(0.2, 0.8, 0, 0, 0, 0, Min, Max, durationMs: 100);
        clock.Advance(50);
        ZoomFrame? reached = anchor.Tick();
        Assert.NotNull(reached);

        // Wheel event mid-flight: retarget toward 1.0 from the reached zoom.
        anchor.Start(reached.Value.Zoom, 1.0, 300, 200, 40, 20, Min, Max, durationMs: 100);
        Assert.True(anchor.IsAnimating);

        clock.Advance(100);
        ZoomFrame? final = anchor.Tick();
        Assert.NotNull(final);
        Assert.Equal(1.0, final.Value.Zoom, 6);
        Assert.Equal(300 - 40, final.Value.X, 6);
        Assert.Equal(200 - 20, final.Value.Y, 6);
    }

    [Fact]
    public void Cancel_StopsAnimation()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        anchor.Start(0.2, 0.8, 0, 0, 0, 0, Min, Max, durationMs: 100);
        clock.Advance(30);

        anchor.Cancel();
        Assert.False(anchor.IsAnimating);
        Assert.Null(anchor.Tick());
    }

    [Fact]
    public void Start_ZeroDuration_ClampsToPositiveAndStillCompletes()
    {
        FakeClock clock = new();
        ZoomAnimationAnchor anchor = New(clock);
        anchor.Start(0.2, 0.4, 0, 0, 0, 0, Min, Max, durationMs: 0);

        clock.Advance(1);
        ZoomFrame? frame = anchor.Tick();
        Assert.NotNull(frame);
        Assert.Equal(0.4, frame.Value.Zoom, 6);
        Assert.False(anchor.IsAnimating);
    }

    [Fact]
    public void Start_NoClock_UsesSystemClock()
    {
        ZoomAnimationAnchor anchor = new();
        anchor.Start(0.2, 0.8, 0, 0, 0, 0, Min, Max, durationMs: 1);
        Assert.True(anchor.IsAnimating);
        anchor.Cancel();
        Assert.Null(anchor.Tick());
    }
}