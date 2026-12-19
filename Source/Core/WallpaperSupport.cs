using System;
using System.Collections.Generic;
using System.IO;

namespace CanvasDesktop;

/// <summary>
/// One top-level shell window snapshot for WorkerW discovery: handle, class
/// name, and parent. Pure data — the locator works on these records so the
/// shell-layout decision is unit-testable without a real desktop.
/// </summary>
internal readonly record struct ShellWindowInfo(IntPtr HWnd, string ClassName, IntPtr Parent);

/// <summary>
/// Pure WorkerW discovery for the infinite-canvas wallpaper host (step 8.2).
/// The host sends <c>0x052C</c> to Progman, which makes the shell spawn a
/// WorkerW window — as a sibling of Progman in the classic layout, or as a
/// child of Progman on Windows 11 24H2+. Both layouts are handled by the
/// same rule: prefer a WorkerW that appeared because of the message, fall
/// back to any existing one (the shell may have spawned it earlier), first
/// wins. Null means nothing to host in — the caller logs and disables.
/// </summary>
internal static class WallpaperWorkerLocator
{
    public const string ProgmanClassName = "Progman";
    public const string WorkerWClassName = "WorkerW";
    public const uint SpawnMessage = 0x052C;

    public static ShellWindowInfo? Locate(
        IEnumerable<ShellWindowInfo> before, IEnumerable<ShellWindowInfo> after)
    {
        ShellWindowInfo? fallback = null;
        foreach (ShellWindowInfo window in after)
        {
            if (!window.ClassName.Equals(WorkerWClassName, StringComparison.Ordinal))
                continue;
            if (!ContainsHwnd(before, window.HWnd))
                return window;
            fallback ??= window;
        }
        return fallback;
    }

    private static bool ContainsHwnd(IEnumerable<ShellWindowInfo> windows, IntPtr hWnd)
    {
        foreach (ShellWindowInfo window in windows)
            if (window.HWnd == hWnd) return true;
        return false;
    }
}

/// <summary>
/// Wallpaper file paths: absolute paths are used as-is, relative ones resolve
/// against the config directory, and empty or missing paths come back null —
/// the caller logs and degrades to the dot grid, never throws.
/// </summary>
internal static class WallpaperPathResolver
{
    public static string? Resolve(string? configuredPath, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(configuredPath)) return null;

        string path = configuredPath.Trim();
        if (!Path.IsPathRooted(path))
            path = Path.Combine(baseDir, path);

        return File.Exists(path) ? path : null;
    }
}