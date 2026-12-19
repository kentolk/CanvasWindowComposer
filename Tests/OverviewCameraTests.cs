using System;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class OverviewCameraTests
{
    private static OverviewCamera MakeCamera()
    {
        var screens = new FakeScreens();
        screens.Virtual = new ScreenRect(0, 0, 1920, 1080);
        return new OverviewCamera(screens);
    }

    [Fact]
    public void PanByVirtual_AtZoom1_TranslatesByPixels()
    {
        var cam = MakeCamera();
        cam.PanByVirtual(40, -20);
        Assert.Equal(-40, cam.X);
        Assert.Equal(20, cam.Y);
    }

    [Fact]
    public void PanByVirtual_AtZoomHalf_DoublesEffectiveDelta()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, 0.5);
        cam.PanByVirtual(40, 0);
        // dx / zoom = 40 / 0.5 = 80
        Assert.Equal(-80, cam.X);
    }

    [Fact]
    public void ZoomToCursor_ChangesZoomAndKeepsCursorFixed()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, 0.5);

        // Pre-zoom: world point under cursor (100, 100)
        var (preWx, preWy) = cam.WorldFromVirtual(100, 100);

        bool changed = cam.ZoomToCursor(100, 100, 1);
        Assert.True(changed);

        // Post-zoom: world point under same cursor pixel should be unchanged
        var (postWx, postWy) = cam.WorldFromVirtual(100, 100);
        Assert.InRange(Math.Abs(preWx - postWx), 0, 1e-9);
        Assert.InRange(Math.Abs(preWy - postWy), 0, 1e-9);
    }

    [Fact]
    public void ZoomToCursor_ClampsToZoomMin()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, OverviewCamera.ZoomMin);
        bool changed = cam.ZoomToCursor(0, 0, -100);
        Assert.False(changed);
        Assert.Equal(OverviewCamera.ZoomMin, cam.Zoom);
    }

    [Fact]
    public void ZoomToCursor_ClampsToZoomMax()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, OverviewCamera.ZoomMax);
        bool changed = cam.ZoomToCursor(0, 0, 100);
        Assert.False(changed);
        Assert.Equal(OverviewCamera.ZoomMax, cam.Zoom);
    }

    [Fact]
    public void CenterOnWorld_PutsRectCenterAtScreenCenter()
    {
        var cam = MakeCamera();
        cam.CenterOnWorld(1000, 2000, 400, 300);

        // The center of the world rect (1200, 2150) maps to which virtual pixel?
        // virtual = (world - cam) * zoom
        int vx = (int)((1200 - cam.X) * cam.Zoom);
        int vy = (int)((2150 - cam.Y) * cam.Zoom);
        Assert.InRange(vx, 1920 / 2 - 1, 1920 / 2 + 1);
        Assert.InRange(vy, 1080 / 2 - 1, 1080 / 2 + 1);
    }

    [Fact]
    public void WorldFromVirtual_RoundtripsThroughCamera()
    {
        var cam = MakeCamera();
        cam.SetTo(123, -45, 0.75);
        var (wx, wy) = cam.WorldFromVirtual(200, 100);
        // Inverse: vx = (wx - X) * Zoom
        int vxBack = (int)((wx - cam.X) * cam.Zoom);
        int vyBack = (int)((wy - cam.Y) * cam.Zoom);
        Assert.InRange(vxBack, 199, 201);
        Assert.InRange(vyBack, 99, 101);
    }

    [Fact]
    public void ViewportCamera_AtZoom1_EqualsCameraPosition()
    {
        var cam = MakeCamera();
        cam.SetTo(123, 456, 1.0);
        var (vx, vy) = cam.ViewportCamera;
        Assert.Equal(123, vx);
        Assert.Equal(456, vy);
    }

    [Fact]
    public void ViewportCamera_AtZoomHalf_OffsetsByHalfVirtualScreen()
    {
        var cam = MakeCamera();
        cam.SetTo(0, 0, 0.5);
        var (vx, vy) = cam.ViewportCamera;
        // ox = 1920 * (2 - 1) / 2 = 960
        // oy = 1080 * (2 - 1) / 2 = 540
        Assert.Equal(960, vx);
        Assert.Equal(540, vy);
    }

    [Fact]
    public void ZoomToCursor_AtZoomMax_ZoomingInIsANoOp()
    {
        var cam = new OverviewCamera(new FakeScreens());
        cam.SetTo(100, 200, OverviewCamera.ZoomMax);

        Assert.False(cam.ZoomToCursor(960, 540, notches: 5));
        Assert.Equal(100, cam.X);
        Assert.Equal(200, cam.Y);
        Assert.Equal(OverviewCamera.ZoomMax, cam.Zoom);
    }

    [Fact]
    public void ZoomToCursor_AtZoomMin_ZoomingOutIsANoOp()
    {
        var cam = new OverviewCamera(new FakeScreens());
        cam.SetTo(100, 200, OverviewCamera.ZoomMin);

        Assert.False(cam.ZoomToCursor(960, 540, notches: -5));
        Assert.Equal(100, cam.X);
        Assert.Equal(200, cam.Y);
        Assert.Equal(OverviewCamera.ZoomMin, cam.Zoom);
    }

    [Fact]
    public void ZoomToCursor_ZeroNotches_ReturnsFalseAndDoesNotMove()
    {
        var cam = new OverviewCamera(new FakeScreens());
        cam.SetTo(100, 200, 0.5);

        Assert.False(cam.ZoomToCursor(960, 540, notches: 0));
        Assert.Equal(100, cam.X);
        Assert.Equal(200, cam.Y);
        Assert.Equal(0.5, cam.Zoom);
    }

    [Fact]
    public void ZoomToCursor_KeepsCursorAnchoredAcrossRepeatedSteps()
    {
        var cam = new OverviewCamera(new FakeScreens());
        cam.SetTo(0, 0, 1.0);

        const int cx = 640, cy = 360;
        var (wx, wy) = cam.WorldFromVirtual(cx, cy);

        for (int i = 0; i < 20; i++)
            cam.ZoomToCursor(cx, cy, notches: -1);

        // Drift accumulates over a long zoom-out gesture; the point under the
        // cursor must still be the point under the cursor.
        var (wx2, wy2) = cam.WorldFromVirtual(cx, cy);
        Assert.InRange(wx2, wx - 1.0, wx + 1.0);
        Assert.InRange(wy2, wy - 1.0, wy + 1.0);
    }

    [Fact]
    public void ZoomOut_FullRange_TakesFewNotches()
    {
        // The old 0.1 multiplicative step needed ~28 notches for a full
        // zoom-out; the user reported that as "spinning the wheel forever".
        var cam = MakeCamera();
        cam.SetTo(0, 0, OverviewCamera.ZoomMax);

        int notches = 0;
        while (cam.Zoom > OverviewCamera.ZoomMin && notches < 100)
        {
            cam.ZoomToCursor(960, 540, notches: -1);
            notches++;
        }

        Assert.Equal(OverviewCamera.ZoomMin, cam.Zoom);
        Assert.True(notches <= 12, $"full zoom-out took {notches} notches");
    }

    [Fact]
    public void ZoomAfterNotchesFrom_UsesGivenBasisAndClamps()
    {
        // Burst accumulation: consecutive notches stack on the pending target,
        // not on the mid-flight zoom.
        Assert.Equal(1.0 - OverviewCamera.ZoomStep, OverviewCamera.ZoomAfterNotchesFrom(1.0, -1));
        Assert.Equal(OverviewCamera.ZoomMin, OverviewCamera.ZoomAfterNotchesFrom(OverviewCamera.ZoomMin + 0.001, -1));
        Assert.Equal(OverviewCamera.ZoomMax, OverviewCamera.ZoomAfterNotchesFrom(OverviewCamera.ZoomMax - 0.001, 1));
    }

    [Fact]
    public void ZoomToCursor_NeverEscapesTheClampRange()
    {
        var cam = new OverviewCamera(new FakeScreens());
        cam.SetTo(0, 0, 1.0);

        for (int i = 0; i < 200; i++)
            cam.ZoomToCursor(500, 500, notches: -3);
        Assert.Equal(OverviewCamera.ZoomMin, cam.Zoom);

        for (int i = 0; i < 200; i++)
            cam.ZoomToCursor(500, 500, notches: 3);
        Assert.Equal(OverviewCamera.ZoomMax, cam.Zoom);
    }
}
