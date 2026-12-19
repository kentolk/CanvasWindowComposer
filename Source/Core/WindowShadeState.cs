using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Who owns the window region right now (step 21). Both GreedyDraw (empty
/// region for off-screen windows) and the Window Shade (top-strip region)
/// write SetWindowRgn, so one decision table resolves the conflict instead
/// of two services racing each other.
/// </summary>
internal enum ShadeRegionOwner
{
    /// <summary>The window keeps its original region.</summary>
    None,
    /// <summary>Greedy draw's empty clip wins — an off-screen window shows nothing.</summary>
    GreedyClip,
    /// <summary>The shade strip is shown.</summary>
    ShadeStrip
}

/// <summary>
/// Pure shade rules (step 21): region ownership resolution and the
/// eligibility gate. No Win32, no geometry beyond facts the caller reads.
/// </summary>
internal static class WindowShadePolicy
{
    /// <summary>
    /// Greedy clipping wins whenever it applies (off-screen + enabled): a
    /// shaded window dragged off-screen must disappear like any other, and
    /// the strip region is re-applied when it comes back.
    /// </summary>
    public static ShadeRegionOwner ResolveRegionOwner(bool shaded, bool greedyEnabled, bool offScreen)
    {
        if (offScreen && greedyEnabled) return ShadeRegionOwner.GreedyClip;
        if (shaded) return ShadeRegionOwner.ShadeStrip;
        return ShadeRegionOwner.None;
    }

    /// <summary>
    /// Shadeable window: Normal state, not pinned, not a Fixed widget,
    /// positive size. Maximized/minimized windows are refused — and a
    /// shaded window that gets maximized or pinned auto-expands (the
    /// service's protection), the shade never survives a state it cannot
    /// render.
    /// </summary>
    public static bool IsEligible(WindowState state, bool pinnedToScreen, bool fixedWidget, double w, double h) =>
        state == WindowState.Normal && !pinnedToScreen && !fixedWidget && w > 0 && h > 0;
}

/// <summary>
/// Pure registry of currently shaded windows (step 21): hWnd → strip height.
/// Invariants: a window is shaded or not, strip heights are positive,
/// ExpandAll hands back exactly what it cleared. Applying the regions is the
/// service's job, through WindowManager as the single region owner.
/// </summary>
internal sealed class WindowShadeState
{
    private readonly Dictionary<IntPtr, int> _shaded = new();

    public int Count => _shaded.Count;

    public IReadOnlyCollection<IntPtr> ShadedWindows => _shaded.Keys;

    public bool IsShaded(IntPtr hWnd) => _shaded.ContainsKey(hWnd);

    /// <summary>The strip height a window was shaded at; 0 when not shaded.</summary>
    public int StripHeightOf(IntPtr hWnd) => _shaded.TryGetValue(hWnd, out int h) ? h : 0;

    /// <summary>
    /// Flips the shade of a window. Returns the new state: true = shaded,
    /// false = expanded or refused (ineligible window, non-positive height,
    /// unknown handle). Toggling an already-shaded window always expands it,
    /// so repeated calls are safe in both directions.
    /// </summary>
    public bool ToggleShade(IntPtr hWnd, bool eligible, int stripHeight)
    {
        if (hWnd == IntPtr.Zero) return false;
        if (_shaded.ContainsKey(hWnd))
        {
            _shaded.Remove(hWnd);
            return false;
        }
        if (!eligible || stripHeight <= 0) return false;
        _shaded[hWnd] = stripHeight;
        return true;
    }

    /// <summary>Shades a window. False when refused or already shaded (idempotent).</summary>
    public bool Shade(IntPtr hWnd, int stripHeight)
    {
        if (hWnd == IntPtr.Zero || stripHeight <= 0) return false;
        if (_shaded.ContainsKey(hWnd)) return false;
        _shaded[hWnd] = stripHeight;
        return true;
    }

    /// <summary>Expands one window. True when it was shaded.</summary>
    public bool Unshade(IntPtr hWnd) => _shaded.Remove(hWnd);

    /// <summary>Expands everything; returns the cleared handles so the caller can restore regions.</summary>
    public List<IntPtr> ExpandAll()
    {
        var result = new List<IntPtr>(_shaded.Keys);
        _shaded.Clear();
        return result;
    }

    /// <summary>Drops windows the predicate calls dead; returns them (no region syscalls — they are gone).</summary>
    public List<IntPtr> PruneDead(Func<IntPtr, bool> alive)
    {
        var dead = new List<IntPtr>();
        foreach (IntPtr hWnd in _shaded.Keys)
            if (!alive(hWnd))
                dead.Add(hWnd);
        foreach (IntPtr hWnd in dead)
            _shaded.Remove(hWnd);
        return dead;
    }
}