using Xunit;

namespace CanvasDesktop.Tests;

// Shares the ShaderCompilation collection with GridRendererTests: Vortice's
// compiler must not be invoked concurrently from parallel test collections.
[Collection("ShaderCompilation")]
public class MinimapRendererShaderTests
{
    [Fact]
    public void CompileShaders_CoversMonitorMarkerGhostPasses()
    {
        // Catches HLSL syntax/semantic errors in the 9.3 additions at test
        // time instead of silently failing MinimapRenderer.Initialize.
        Assert.True(MinimapRenderer.CompileShaders());
    }
}