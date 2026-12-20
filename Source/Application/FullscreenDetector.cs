using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Decision half of the game-mode input pause: does this window look like a
/// fullscreen game? The user plays in borderless "fullscreen window" mode,
/// not exclusive fullscreen, so geometry alone decides — a window that covers
/// a whole monitor's bounds (taskbar area included, small tolerance for DWM
/// rounding) is a candidate. A maximized ordinary window stops at the working
/// area and does not trigger unless the taskbar auto-hides. Shell classes,
/// the app's own windows and canvas-tracked windows are excluded.
/// Every dependency is injected so tests run without real HWNDs.
/// </summary>
internal sealed class FullscreenDetector
{
    private const int CoverageTolerancePx = 8;

    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.Ordinal)
    {
        "Program Manager",
        "Shell_TrayWnd",
    };

    private readonly Func<IntPtr, (int X, int Y, int W, int H)> _getRect;
    private readonly Func<IntPtr, uint> _getProcessId;
    private readonly Func<IntPtr, string?> _getClassName;
    private readonly Func<IntPtr, bool> _isCanvasWindow;
    private readonly Func<IReadOnlyList<ScreenRect>> _getMonitorBounds;
    private readonly uint _ownProcessId;

    public FullscreenDetector(
        Func<IntPtr, (int X, int Y, int W, int H)> getRect,
        Func<IntPtr, uint> getProcessId,
        Func<IntPtr, string?> getClassName,
        Func<IntPtr, bool> isCanvasWindow,
        Func<IReadOnlyList<ScreenRect>> getMonitorBounds,
        uint ownProcessId)
    {
        _getRect = getRect;
        _getProcessId = getProcessId;
        _getClassName = getClassName;
        _isCanvasWindow = isCanvasWindow;
        _getMonitorBounds = getMonitorBounds;
        _ownProcessId = ownProcessId;
    }

    public bool IsFullscreenCandidate(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        if (_getProcessId(hWnd) == _ownProcessId) return false;
        if (_isCanvasWindow(hWnd)) return false;
        if (ExcludedClasses.Contains(_getClassName(hWnd) ?? string.Empty)) return false;

        var (x, y, w, h) = _getRect(hWnd);
        if (w <= 0 || h <= 0) return false;

        foreach (var monitor in _getMonitorBounds())
            if (Covers(x, y, w, h, monitor))
                return true;
        return false;
    }

    internal static bool Covers(int x, int y, int w, int h, ScreenRect monitor) =>
        x <= monitor.Left + CoverageTolerancePx &&
        y <= monitor.Top + CoverageTolerancePx &&
        x + w >= monitor.Right - CoverageTolerancePx &&
        y + h >= monitor.Bottom - CoverageTolerancePx;
}