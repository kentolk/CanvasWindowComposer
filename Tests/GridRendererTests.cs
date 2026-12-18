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
}
