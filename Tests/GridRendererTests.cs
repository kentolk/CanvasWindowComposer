using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class GridRendererTests
{
    [Fact]
    public void CompileShaders_IncludesOverlaySnapVisuals()
    {
        Assert.True(GridRenderer.CompileShaders());
    }

    [Fact]
    public void SetSnapVisuals_AcceptsNullAndEmptyState()
    {
        using var renderer = new GridRenderer();

        renderer.SetSnapVisuals(null, null);
        renderer.SetSnapVisuals(System.Array.Empty<SnapGuide>(), System.Array.Empty<WorldRect>());
    }

    [Fact]
    public void SetGhostVisuals_AcceptsNullAndEmptyState()
    {
        using var renderer = new GridRenderer();

        renderer.SetGhostVisuals(null);
        renderer.SetGhostVisuals(System.Array.Empty<GhostVisual>());
    }

    [Fact]
    public void SetMarkerVisuals_AcceptsNullAndOverCapacityState()
    {
        using var renderer = new GridRenderer();

        renderer.SetMarkerVisuals(null, null, null);
        renderer.SetMarkerVisuals(
            new MarkerRect[GridRenderer.OutlineBufferCapacity + 4],
            new MarkerPoint[GridRenderer.MarkerBufferCapacity + 4],
            new MarkerPoint(10, 20));
    }

    [Fact]
    public void SetGhostCard_BeforeInitialize_InvalidInputsAreIgnored()
    {
        using var renderer = new GridRenderer();
        byte[] pixels = new byte[GhostCardComposer.CardWidth * GhostCardComposer.CardHeight * 4];

        // No device yet: queueing must be inert, out-of-range slots and short
        // buffers must not throw or enqueue anything observable.
        renderer.SetGhostCard(-1, pixels);
        renderer.SetGhostCard(GridRenderer.GhostBufferCapacity, pixels);
        renderer.SetGhostCard(0, new byte[10]);
        renderer.SetGhostCard(0, pixels);
    }
}
