using System.Reflection;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class MessageWindowHotkeyTests
{
    [Fact]
    public void RegisteredHotkeyIdsAndRangesAreDisjoint()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var fields = typeof(MessageWindow).GetFields(flags)
            .Where(field => field.IsLiteral && field.Name.StartsWith("HOTKEY_", StringComparison.Ordinal))
            .ToDictionary(field => field.Name, field => Convert.ToInt32(field.GetRawConstantValue()));
        var rangeBases = new HashSet<string>(StringComparer.Ordinal)
        {
            "HOTKEY_WS_TELEPORT",
            "HOTKEY_WS_MOVE",
            "HOTKEY_WS_SAVE",
            "HOTKEY_BOOKMARK_JUMP",
            "HOTKEY_BOOKMARK_SAVE"
        };
        var occupied = new HashSet<int>();

        foreach (var (name, id) in fields)
        {
            if (rangeBases.Contains(name)) continue;
            Assert.True(occupied.Add(id), $"Hotkey ID {id} is assigned more than once.");
        }

        foreach (string name in new[] { "HOTKEY_WS_TELEPORT", "HOTKEY_WS_MOVE", "HOTKEY_WS_SAVE" })
            AddRange(fields[name], WorkingSpaces.SlotCount);
        AddRange(fields["HOTKEY_BOOKMARK_JUMP"], 9);
        AddRange(fields["HOTKEY_BOOKMARK_SAVE"], 9);

        void AddRange(int start, int count)
        {
            for (int offset = 0; offset < count; offset++)
                Assert.True(occupied.Add(start + offset), $"Hotkey ID {start + offset} overlaps another registration.");
        }
    }

    [Fact]
    public void CtrlAltWasdHotkeysMapToTheFourNavigationDirections()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var ids = typeof(MessageWindow).GetFields(flags)
            .Where(field => field.IsLiteral && field.Name.StartsWith("HOTKEY_", StringComparison.Ordinal))
            .ToDictionary(field => field.Name, field => Convert.ToInt32(field.GetRawConstantValue()));

        Assert.True(MessageWindow.TryGetWasdNavigationDirection(ids["HOTKEY_NAV_W"], out var up));
        Assert.Equal(NavDirection.Up, up);
        Assert.True(MessageWindow.TryGetWasdNavigationDirection(ids["HOTKEY_NAV_A"], out var left));
        Assert.Equal(NavDirection.Left, left);
        Assert.True(MessageWindow.TryGetWasdNavigationDirection(ids["HOTKEY_NAV_S"], out var down));
        Assert.Equal(NavDirection.Down, down);
        Assert.True(MessageWindow.TryGetWasdNavigationDirection(ids["HOTKEY_NAV_D"], out var right));
        Assert.Equal(NavDirection.Right, right);
        Assert.False(MessageWindow.TryGetWasdNavigationDirection(ids["HOTKEY_NAV_LEFT"], out _));
    }
}
