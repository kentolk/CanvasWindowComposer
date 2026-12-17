using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Per-window widget behaviour derived from rule <c>Widget</c> fields:
/// None = ordinary window, Fixed = excluded from overview navigation and
/// drag-resize, Movable = ordinary (explicitly user-movable).
/// </summary>
internal enum WidgetMode { None, Fixed, Movable }

internal static class WidgetModeParser
{
    /// <summary>Parses 'none' | 'fixed' | 'movable' (case-insensitive); unknown -> None.</summary>
    public static WidgetMode Parse(string? spec) =>
        spec?.Trim().ToLowerInvariant() switch
        {
            "fixed" => WidgetMode.Fixed,
            "movable" => WidgetMode.Movable,
            _ => WidgetMode.None,
        };
}

/// <summary>
/// Metadata for tracked windows: widget mode and navigation exclusion, keyed
/// by HWND. Pure container — no Win32. Mutated on the UI thread only.
/// </summary>
internal sealed class TrackedWindowMetadata
{
    private readonly Dictionary<IntPtr, WidgetMode> _widgets = new();
    private readonly HashSet<IntPtr> _excludeFromNavigation = new();

    /// <summary>Records the widget mode for a window; None clears any prior entry.</summary>
    public void Set(IntPtr hWnd, WidgetMode mode, bool excludeFromNavigation = false)
    {
        if (mode == WidgetMode.None)
        {
            Remove(hWnd);
            return;
        }

        _widgets[hWnd] = mode;
        if (excludeFromNavigation)
            _excludeFromNavigation.Add(hWnd);
        else
            _excludeFromNavigation.Remove(hWnd);
    }

    public WidgetMode GetWidgetMode(IntPtr hWnd) =>
        _widgets.TryGetValue(hWnd, out var mode) ? mode : WidgetMode.None;

    public bool IsExcludedFromNavigation(IntPtr hWnd) =>
        _excludeFromNavigation.Contains(hWnd);

    public void Remove(IntPtr hWnd)
    {
        _widgets.Remove(hWnd);
        _excludeFromNavigation.Remove(hWnd);
    }

    public void Clear()
    {
        _widgets.Clear();
        _excludeFromNavigation.Clear();
    }
}