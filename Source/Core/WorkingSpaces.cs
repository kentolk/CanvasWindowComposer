using System;

namespace CanvasDesktop;

/// <summary>
/// The five predefined Working Spaces: 5760x1080 regions of canvas world
/// coordinates that the camera teleports to (Shift+Alt+1-5), that the focused
/// window can be moved into (Ctrl+Alt+1-5), and that are outlined on the
/// minimap and the overview zoomed map.
///
/// Default layout is an X: slot 1 in the center, the other four at the
/// diagonal corners around it. A slot's position can be reassigned at runtime
/// with Shift+Ctrl+Alt+1-5, which persists it to config.ini as
/// <c>Workspace{slot}=x,y</c>; unset slots fall back to <see cref="DefaultPosition"/>.
/// </summary>
internal static class WorkingSpaces
{
    public const int SlotCount = 5;

    /// <summary>Each zone spans three 1920x1080 monitors side by side.</summary>
    public const double ZoneW = 5760;
    public const double ZoneH = 1080;

    /// <summary>Spacing between the center zone and the corner zones of the default X layout.</summary>
    public const double Gap = 200;

    /// <summary>
    /// Default world position (top-left corner) of a slot.
    /// 1 = center, 2 = top-left, 3 = top-right, 4 = bottom-left, 5 = bottom-right.
    /// </summary>
    public static (double X, double Y) DefaultPosition(int slot) => slot switch
    {
        1 => (0, 0),
        2 => (-(ZoneW + Gap), -(ZoneH + Gap)),
        3 => (ZoneW + Gap, -(ZoneH + Gap)),
        4 => (-(ZoneW + Gap), ZoneH + Gap),
        5 => (ZoneW + Gap, ZoneH + Gap),
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Working space slots are 1-5."),
    };

    /// <summary>
    /// All five zones as (x, y, w, h) world rects, honoring any runtime
    /// reassignment persisted in the config. Slot order: index 0 = slot 1.
    /// </summary>
    public static (double X, double Y, double W, double H)[] CurrentZones(IAppConfig config)
    {
        var zones = new (double X, double Y, double W, double H)[SlotCount];
        for (int slot = 1; slot <= SlotCount; slot++)
        {
            var (dx, dy) = DefaultPosition(slot);
            if (config.TryGetWorkspacePosition(slot, out double x, out double y))
            {
                dx = x;
                dy = y;
            }
            zones[slot - 1] = (dx, dy, ZoneW, ZoneH);
        }
        return zones;
    }
}