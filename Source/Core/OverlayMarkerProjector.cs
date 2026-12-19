using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Camera state for marker projection: the overview camera plus the
/// pass-local origin offset the grid shader subtracts.
/// </summary>
internal readonly record struct MarkerCamera(
    double CamX, double CamY, double Zoom, double PassOffX, double PassOffY);

/// <summary>A projected monitor outline, in pass-local screen pixels.</summary>
internal readonly record struct MarkerRect(double Left, double Top, double Right, double Bottom);

/// <summary>A projected marker point (bookmark pin or Home), in pass-local screen pixels.</summary>
internal readonly record struct MarkerPoint(double X, double Y);

/// <summary>
/// Pure overlay marker projection (step 8.1): monitor outlines (every
/// screen, negative coordinates included), bookmark pins, and the Home
/// crosshair, from world/screen geometry into the pass-local screen space
/// the grid shader paints in. Mirrors the shader's mapping exactly:
/// <c>screenPos = (world - cam) * zoom - passOff</c>. The world space the
/// canvas and the virtual desktop share means monitor rects feed in
/// unchanged. No Win32, no D3D.
/// </summary>
internal static class OverlayMarkerProjector
{
    /// <summary>The grid shader's world-to-screen mapping, as pure math.</summary>
    public static (double X, double Y) Project(
        MarkerCamera camera, double worldX, double worldY) =>
        ((worldX - camera.CamX) * camera.Zoom - camera.PassOffX,
         (worldY - camera.CamY) * camera.Zoom - camera.PassOffY);

    /// <summary>
    /// One outline rect per screen, in <see cref="IScreens.AllBounds"/> order.
    /// Screens left of the primary monitor carry negative world coordinates;
    /// projection handles them without special-casing.
    /// </summary>
    public static MarkerRect[] MonitorOutlines(
        MarkerCamera camera, IReadOnlyList<ScreenRect> screens)
    {
        var result = new MarkerRect[screens.Count];
        for (int i = 0; i < screens.Count; i++)
        {
            var (x0, y0) = Project(camera, screens[i].X, screens[i].Y);
            var (x1, y1) = Project(camera, screens[i].Right, screens[i].Bottom);
            result[i] = new MarkerRect(x0, y0, x1, y1);
        }
        return result;
    }

    /// <summary>
    /// One pin per bookmark, ordered by slot key ("1" first) so pins render
    /// deterministically regardless of dictionary enumeration order. Only
    /// the point's X/Y matter — a bookmark's stored zoom is camera state,
    /// not geometry.
    /// </summary>
    public static MarkerPoint[] BookmarkPins(
        MarkerCamera camera, IReadOnlyDictionary<string, CameraPoint> bookmarks)
    {
        var ordered = bookmarks
            .OrderBy(kvp => int.TryParse(kvp.Key, out int slot) ? slot : int.MaxValue)
            .ThenBy(kvp => kvp.Key, StringComparer.Ordinal)
            .Select(kvp => kvp.Value)
            .ToList();

        var result = new MarkerPoint[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
            result[i] = new MarkerPoint(
                (ordered[i].X - camera.CamX) * camera.Zoom - camera.PassOffX,
                (ordered[i].Y - camera.CamY) * camera.Zoom - camera.PassOffY);
        return result;
    }

    /// <summary>The Home crosshair point (X/Y only; Home's zoom is camera state).</summary>
    public static MarkerPoint ProjectHome(MarkerCamera camera, CameraPoint home) =>
        new(
            (home.X - camera.CamX) * camera.Zoom - camera.PassOffX,
            (home.Y - camera.CamY) * camera.Zoom - camera.PassOffY);
}