using Xunit;

namespace CanvasDesktop.Tests;

public class MinimapMapTransformTests
{
    private static WorldRect Rect(double x, double y, double w, double h) =>
        new() { X = x, Y = y, W = w, H = h };

    [Fact]
    public void TryCreate_ViewportAlone_PadsAndCenters()
    {
        // Frame 100x100 padded 10% -> 120x120 world; vertical axis is tighter
        // in the 240x160 map: scale = 158/120, centered offsets 41 / 1.
        bool ok = MinimapMapTransform.TryCreate(
            (0, 0, 100, 100), null, null, 240, 160, out var t);

        Assert.True(ok);
        Assert.Equal(-10.0, t.MinX, 9);
        Assert.Equal(-10.0, t.MinY, 9);
        Assert.Equal(158.0 / 120.0, t.Scale, 9);
        Assert.Equal(41.0, t.OffX, 9);
        Assert.Equal(1.0, t.OffY, 9);
    }

    [Fact]
    public void TryCreate_ExtentsExpandFrame()
    {
        bool ok = MinimapMapTransform.TryCreate(
            (0, 0, 100, 100), (0, 0, 200, 200), null, 240, 160, out var t);

        Assert.True(ok);
        Assert.Equal(-20.0, t.MinX, 9);
        Assert.Equal(158.0, 240.0 * t.Scale, 9); // world height fills map height minus margin
        Assert.Equal(1.0, t.OffY, 9);
    }

    [Fact]
    public void TryCreate_ExtraRectsExpandFrame()
    {
        var extras = new[] { (-200.0, 0.0, 200.0, 100.0) };
        bool ok = MinimapMapTransform.TryCreate(
            (0, 0, 100, 100), null, extras, 240, 160, out var t);

        Assert.True(ok);
        // Frame min X: -200 before padding, minus 10% of the widened world.
        Assert.Equal(-230.0, t.MinX, 9);
    }

    [Fact]
    public void TryCreate_DegenerateFrame_Fails()
    {
        bool ok = MinimapMapTransform.TryCreate(
            (0, 0, 0.5, 0.5), null, null, 240, 160, out var t);

        Assert.False(ok);
        Assert.Equal(0.0, t.Scale);
    }

    [Fact]
    public void ToMap_FrameOriginLandsOnOffset()
    {
        MinimapMapTransform.TryCreate((0, 0, 100, 100), null, null, 240, 160, out var t);

        var (mapX, mapY) = t.ToMap(t.MinX, t.MinY);

        Assert.Equal(t.OffX, mapX, 9);
        Assert.Equal(t.OffY, mapY, 9);
    }

    [Fact]
    public void ToWorld_RoundTrips()
    {
        MinimapMapTransform.TryCreate((0, 0, 100, 100), (50, -30, 300, 200), null, 240, 160, out var t);

        var (mapX, mapY) = t.ToMap(37.5, -12.25);
        var (worldX, worldY) = t.ToWorld(mapX, mapY);

        Assert.Equal(37.5, worldX, 9);
        Assert.Equal(-12.25, worldY, 9);
    }

    [Fact]
    public void ToMapRect_SizesScaleUniformly()
    {
        MinimapMapTransform.TryCreate((0, 0, 100, 100), null, null, 240, 160, out var t);

        var (mnX, mnY, mxX, mxY) = t.ToMapRect(10, 20, 30, 40);

        Assert.Equal(30 * t.Scale, mxX - mnX, 9);
        Assert.Equal(40 * t.Scale, mxY - mnY, 9);
    }

    [Fact]
    public void Scale_PrefersTighterAxis()
    {
        // Wide world: horizontal axis decides the scale.
        bool ok = MinimapMapTransform.TryCreate(
            (0, 0, 1000, 100), null, null, 240, 160, out var t);

        Assert.True(ok);
        Assert.Equal(238.0 / 1200.0, t.Scale, 9);
        Assert.Equal(1.0, t.OffX, 9);
        Assert.Equal((160.0 - 120.0 * t.Scale) / 2.0, t.OffY, 9);
    }

    [Fact]
    public void IsInCluster_MatchesExactRect()
    {
        var window = Rect(5, 5, 10, 10);
        var cluster = new[] { Rect(0, 0, 1, 1), window };

        Assert.True(MinimapMapTransform.IsInCluster(window, cluster));
        Assert.False(MinimapMapTransform.IsInCluster(Rect(5, 6, 10, 10), cluster));
        Assert.False(MinimapMapTransform.IsInCluster(window, null));
    }

    [Fact]
    public void IsInCluster_EmptyCluster_NeverMatches()
    {
        Assert.False(MinimapMapTransform.IsInCluster(Rect(5, 5, 10, 10), System.Array.Empty<WorldRect>()));
    }
}