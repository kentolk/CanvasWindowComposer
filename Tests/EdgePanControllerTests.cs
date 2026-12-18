using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class EdgePanControllerTests
{
    private static readonly ScreenRect SingleMonitor = new(0, 0, 100, 100);
    private static readonly EdgePanConfig Enabled = new(Enabled: true);

    [Theory]
    [InlineData(0, 50, 45, 0)]
    [InlineData(99, 50, -45, 0)]
    [InlineData(50, 0, 0, 45)]
    [InlineData(50, 99, 0, -45)]
    public void Tick_OuterEdgesPanAwayFromTheCursor(int x, int y, int expectedDx, int expectedDy)
    {
        var controller = new EdgePanController(Enabled);

        Assert.Equal((0, 0), controller.Tick(x, y, new[] { SingleMonitor }, 0, false));
        Assert.Equal((expectedDx, expectedDy), controller.Tick(x, y, new[] { SingleMonitor }, 50, false));
    }

    [Fact]
    public void Tick_CornerPansOnBothAxes()
    {
        var controller = new EdgePanController(Enabled);
        controller.Tick(0, 0, new[] { SingleMonitor }, 0, false);

        Assert.Equal((45, 45), controller.Tick(0, 0, new[] { SingleMonitor }, 50, false));
    }

    [Fact]
    public void Tick_InterMonitorSeamWaitsForDwell()
    {
        var controller = new EdgePanController(new EdgePanConfig(
            Enabled: true,
            SpeedPxPerSec: 100,
            InterMonitorDelayMs: 200));
        ScreenRect[] monitors = { SingleMonitor, new(100, 0, 100, 100) };

        Assert.Equal((0, 0), controller.Tick(99, 50, monitors, 0, false));
        Assert.Equal((0, 0), controller.Tick(99, 50, monitors, 199, false));
        Assert.Equal((0, 0), controller.Tick(99, 50, monitors, 200, false));
        Assert.Equal((-5, 0), controller.Tick(99, 50, monitors, 250, false));
    }

    [Fact]
    public void Tick_LeavingSeamResetsDwell()
    {
        var controller = new EdgePanController(new EdgePanConfig(
            Enabled: true,
            SpeedPxPerSec: 100,
            InterMonitorDelayMs: 200));
        ScreenRect[] monitors = { SingleMonitor, new(100, 0, 100, 100) };

        controller.Tick(99, 50, monitors, 0, false);
        Assert.Equal((0, 0), controller.Tick(95, 50, monitors, 100, false));
        Assert.Equal((0, 0), controller.Tick(99, 50, monitors, 200, false));
        Assert.Equal((-5, 0), controller.Tick(99, 50, monitors, 400, false));
    }

    [Fact]
    public void Tick_OnlyDelaysAlongTheMonitorSharedSegment()
    {
        var controller = new EdgePanController(new EdgePanConfig(Enabled: true, SpeedPxPerSec: 100));
        ScreenRect[] monitors = { SingleMonitor, new(100, 20, 100, 60) };

        controller.Tick(99, 10, monitors, 0, false);
        Assert.Equal((-5, 0), controller.Tick(99, 10, monitors, 50, false));
    }

    [Fact]
    public void Tick_AccumulatesFractionalPixels()
    {
        var controller = new EdgePanController(Enabled);
        controller.Tick(0, 50, new[] { SingleMonitor }, 0, false);

        Assert.Equal((0, 0), controller.Tick(0, 50, new[] { SingleMonitor }, 1, false));
        Assert.Equal((1, 0), controller.Tick(0, 50, new[] { SingleMonitor }, 2, false));
    }

    [Fact]
    public void Tick_ClampsLongElapsedIntervalsToFiftyMilliseconds()
    {
        var controller = new EdgePanController(Enabled);
        controller.Tick(99, 50, new[] { SingleMonitor }, 0, false);

        Assert.Equal((-45, 0), controller.Tick(99, 50, new[] { SingleMonitor }, 10_000, false));
    }

    [Fact]
    public void Tick_DisabledControllerOnlyPansWhileDragging()
    {
        var controller = new EdgePanController(new EdgePanConfig(Enabled: false));

        Assert.Equal((0, 0), controller.Tick(99, 50, new[] { SingleMonitor }, 0, false));
        Assert.Equal((-45, 0), controller.Tick(99, 50, new[] { SingleMonitor }, 50, true));
    }

    [Fact]
    public void Tick_OutsideMonitorsDoesNotPanAndResetsSeamDwell()
    {
        var controller = new EdgePanController(new EdgePanConfig(
            Enabled: true,
            SpeedPxPerSec: 100,
            InterMonitorDelayMs: 200));
        ScreenRect[] monitors = { SingleMonitor, new(100, 0, 100, 100) };

        controller.Tick(99, 50, monitors, 0, false);
        Assert.Equal((0, 0), controller.Tick(250, 50, monitors, 100, false));
        Assert.Equal((0, 0), controller.Tick(99, 50, monitors, 200, false));
        Assert.Equal((-5, 0), controller.Tick(99, 50, monitors, 400, false));
    }

    [Fact]
    public void Tick_EmptyMonitorListReturnsNoMovement()
    {
        var controller = new EdgePanController(Enabled);

        Assert.Equal((0, 0), controller.Tick(50, 50, Array.Empty<ScreenRect>(), 0, false));
    }
}
