using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// One window of a topology snapshot: the identity the restore matching uses
/// (process + title, the WindowPositionStore two-tier convention) plus the
/// saved world rect.
/// </summary>
internal readonly record struct TopologyWindow(string Process, string Title, int X, int Y, int W, int H);

/// <summary>A camera + window-layout snapshot belonging to one monitor topology.</summary>
internal sealed record TopologySnapshot(double CameraX, double CameraY, double Zoom,
    IReadOnlyList<TopologyWindow> Windows);

/// <summary>
/// Deterministic monitor-topology keys (step 24). The key comes from the
/// SORTED list of screen bounds plus the DPI, so the same physical
/// arrangement always produces the same key no matter what order
/// IScreens enumerates the monitors in. Pure: no Win32, no UI.
/// </summary>
internal static class DisplayTopologyProfile
{
    /// <summary>
    /// Each monitor becomes "x,y,w,h" (invariant culture — negative
    /// coordinates are fine), monitors sort by geometry so enumeration order
    /// cannot change the key, the rows join with ';' and the DPI is appended.
    /// </summary>
    public static string BuildKey(IEnumerable<ScreenRect> bounds, int dpi)
    {
        ArgumentNullException.ThrowIfNull(bounds);

        var sorted = bounds.ToList();
        sorted.Sort(static (a, b) =>
        {
            int cmp = a.X.CompareTo(b.X);
            if (cmp != 0) return cmp;
            cmp = a.Y.CompareTo(b.Y);
            if (cmp != 0) return cmp;
            cmp = a.Width.CompareTo(b.Width);
            return cmp != 0 ? cmp : a.Height.CompareTo(b.Height);
        });

        var rows = sorted.Select(static m => string.Join(',',
            m.X.ToString(CultureInfo.InvariantCulture),
            m.Y.ToString(CultureInfo.InvariantCulture),
            m.Width.ToString(CultureInfo.InvariantCulture),
            m.Height.ToString(CultureInfo.InvariantCulture)));

        return string.Join(';', rows) +
            "|dpi:" + dpi.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Per-topology snapshot store: Save/TryGet by key. In-memory only — the
/// service re-saves the old topology on every change, so whatever the user
/// needs after a switch is always present; cross-restart persistence stays
/// window_positions.json's job.
/// </summary>
internal sealed class TopologyProfileStore
{
    private readonly Dictionary<string, TopologySnapshot> _profiles = new(StringComparer.Ordinal);

    public int Count => _profiles.Count;

    public void Save(string key, TopologySnapshot snapshot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(snapshot);
        _profiles[key] = snapshot;
    }

    public bool TryGet(string key, out TopologySnapshot? snapshot) =>
        _profiles.TryGetValue(key, out snapshot);

    public bool Remove(string key) => _profiles.Remove(key);
}