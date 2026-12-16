using System;

namespace CanvasDesktop;

/// <summary>
/// The five predefined Working Spaces: 1920x1080 regions of canvas world
/// coordinates that the camera teleports to (Shift+Alt+1-5), that the focused
/// window can be moved into (Ctrl+Alt+1-5), and that are outlined on the
/// minimap.
///
/// Default layout is a cross/plus: slot 1 in the center, the other four
/// around it. A slot's position can be reassigned at runtime with
/// Shift+Ctrl+Alt+1-5, which persists it to config.ini as
/// <c>Workspace{slot}=x,y</c>; unset slots fall back to <see cref="DefaultPosition"/>.
/// </summary>
internal static class WorkingSpaces
{
    public const int SlotCount = 5;

    /// <summary>Each zone is one 1920x1080 screen-sized region.</summary>
    public const double ZoneW = 1920;
    public const double ZoneH = 1080;

    /// <summary>Spacing between adjacent zones of the default cross layout.</summary>
    public const double Gap = 200;

    /// <summary>
    /// Default world position (top-left corner) of a slot.
    /// 1 = center, 2 = left, 3 = right, 4 = above, 5 = below.
    /// </summary>
    public static (double X, double Y) DefaultPosition(int slot) => slot switch
    {
        1 => (0, 0),
        2 => (-(ZoneW + Gap), 0),
        3 => (ZoneW + Gap, 0),
        4 => (0, -(ZoneH + Gap)),
        5 => (0, ZoneH + Gap),
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Working space slots are 1-5."),
    };
}