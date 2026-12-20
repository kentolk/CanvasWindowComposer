using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Decision half of the game-mode input pause: does this window look like a
/// fullscreen game? The user plays in borderless "fullscreen window" mode,
/// not exclusive fullscreen, so geometry alone decides — a window that covers
/// the PRIMARY monitor's bounds (taskbar area included, small tolerance for
/// DWM rounding) is a candidate. Primary only: side monitors carry no taskbar,
/// so any maximized window there covers one whole and false-positives, while
/// releasing every input hook would kill the canvas pan mid-work. Games run on
/// the primary; Ctrl+Alt+I is the manual fallback. A maximized ordinary window
/// stops at the working area and does not trigger unless the taskbar
/// auto-hides. Shell classes (the desktop's Progman/WorkerW, the taskbar),
/// the app's own windows and canvas-tracked windows are excluded. Every
/// dependency is injected so tests run without real HWNDs.
/// </summary>
internal sealed class FullscreenDetector
{
    private const int CoverageTolerancePx = 8;

    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.Ordinal)
    {
        // The desktop: class Progman (its caption is "Program Manager", which
        // is NOT the class — excluding by caption never fired). Progman spans
        // the whole virtual screen, so clicking bare wallpaper makes it
        // foreground and it "covers" every monitor: the detector would release
        // every input hook mid-pan. WorkerW hosts the wallpaper/icon layer.
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
    };

    private readonly Func<IntPtr, (int X, int Y, int W, int H)> _getRect;
    private readonly Func<IntPtr, uint> _getProcessId;
    private readonly Func<IntPtr, string?> _getClassName;
    private readonly Func<IntPtr, bool> _isCanvasWindow;
    private readonly Func<ScreenRect> _getPrimaryBounds;
    private readonly uint _ownProcessId;

    public FullscreenDetector(
        Func<IntPtr, (int X, int Y, int W, int H)> getRect,
        Func<IntPtr, uint> getProcessId,
        Func<IntPtr, string?> getClassName,
        Func<IntPtr, bool> isCanvasWindow,
        Func<ScreenRect> getPrimaryBounds,
        uint ownProcessId)
    {
        _getRect = getRect;
        _getProcessId = getProcessId;
        _getClassName = getClassName;
        _isCanvasWindow = isCanvasWindow;
        _getPrimaryBounds = getPrimaryBounds;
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

        return Covers(x, y, w, h, _getPrimaryBounds());
    }

    /// <summary>Identity for the suspend log: class name + rect.</summary>
    public string Describe(IntPtr hWnd)
    {
        var (x, y, w, h) = _getRect(hWnd);
        return $"class={_getClassName(hWnd) ?? "?"} rect={x},{y} {w}x{h}";
    }

    internal static bool Covers(int x, int y, int w, int h, ScreenRect monitor) =>
        x <= monitor.Left + CoverageTolerancePx &&
        y <= monitor.Top + CoverageTolerancePx &&
        x + w >= monitor.Right - CoverageTolerancePx &&
        y + h >= monitor.Bottom - CoverageTolerancePx;
}