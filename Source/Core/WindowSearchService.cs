using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

internal readonly record struct SearchResult(
    IntPtr HWnd, string Display, WorldRect World, int Score);

/// <summary>
/// Window search and scoring logic, decoupled from UI.
/// </summary>
internal sealed class WindowSearchService
{
    private readonly Canvas _canvas;
    private readonly IWindowApi _win32;
    // Process metadata is expensive (Process.GetProcessById + MainModule) and many
    // windows share a pid, so it is cached across one search session.
    // SearchOverlay.Toggle calls ClearCache on every open, which bounds the
    // lifetime to a single session — short enough that pid reuse is not a
    // concern. Anything that starts holding this longer needs to revisit that.
    private readonly Dictionary<uint, (string name, string exe)> _processCache = new();

    public WindowSearchService(Canvas canvas, IWindowApi win32)
    {
        _canvas = canvas;
        _win32 = win32;
    }

    public void ClearCache()
    {
        _processCache.Clear();
    }

    public List<SearchResult> Search(string query)
    {
        var scored = new List<SearchResult>();
        uint ownPid = (uint)Environment.ProcessId;
        string qLower = query.ToLowerInvariant();

        _win32.EnumWindows(hWnd =>
        {
            if (!_win32.IsManageable(hWnd, ownPid, allowMinimized: true))
                return true;

            string title = _win32.GetWindowTitle(hWnd);
            if (string.IsNullOrEmpty(title)) return true;

            var (procName, exeName) = LookupProcess(hWnd);
            int score = ScoreMatch(title, procName, exeName, qLower);
            if (score > 0)
            {
                _canvas.Windows.TryGetValue(hWnd, out var world); // default WorldRect if not tracked
                scored.Add(new SearchResult(hWnd, $"{title} — {procName}", world, score));
            }
            return true;
        });

        return scored.OrderByDescending(s => s.Score).Take(5).ToList();
    }

    public List<SearchResult> GetRecentWindows()
    {
        var results = new List<SearchResult>();

        // EnumWindows returns in Z-order (foreground first)
        _win32.EnumWindows(hWnd =>
        {
            if (results.Count >= 5) return false;
            if (!_canvas.HasWindow(hWnd)) return true;

            string title = _win32.GetWindowTitle(hWnd);
            if (string.IsNullOrEmpty(title)) return true;

            var (procName, _) = LookupProcess(hWnd);
            string display = $"{title} — {procName}";
            var world = _canvas.Windows[hWnd];
            results.Add(new SearchResult(hWnd, display, world, 0));
            return true;
        });

        return results;
    }

    /// <summary>
    /// Same enumeration as <see cref="Search"/>, but as unscored launcher
    /// candidates: the fuzzy index applies its own scoring and ordering, and
    /// the BaseScore here (ScoreMatch × 10) keeps title/proc/exe hits ahead
    /// of weaker matches.
    /// </summary>
    public List<LauncherCandidate> GetWindowCandidates(string query)
    {
        uint ownPid = (uint)Environment.ProcessId;
        string qLower = query.ToLowerInvariant();
        var candidates = new List<LauncherCandidate>();

        _win32.EnumWindows(hWnd =>
        {
            if (!_win32.IsManageable(hWnd, ownPid, allowMinimized: true))
                return true;

            string title = _win32.GetWindowTitle(hWnd);
            if (string.IsNullOrEmpty(title)) return true;

            var (procName, exeName) = LookupProcess(hWnd);
            int score = ScoreMatch(title, procName, exeName, qLower);
            if (score <= 0) return true;

            candidates.Add(new LauncherCandidate(
                LauncherItemKind.Window,
                $"{title} — {procName}",
                Subtitle: exeName,
                BaseScore: score * 10,
                HWnd: hWnd,
                FuzzyText: $"{title} {procName} {exeName}"));
            return true;
        });

        return candidates;
    }

    internal static int ScoreMatch(string title, string procName, string exeName, string query)
    {
        if (title.ToLowerInvariant().Contains(query)) return 3;
        if (procName.ToLowerInvariant().Contains(query)) return 2;
        if (exeName.ToLowerInvariant().Contains(query)) return 1;
        return 0;
    }

    private (string name, string exe) LookupProcess(IntPtr hWnd)
    {
        uint pid = _win32.GetWindowProcessId(hWnd);
        if (_processCache.TryGetValue(pid, out var cached))
            return cached;
        var info = _win32.GetProcessInfo(pid);
        _processCache[pid] = info;
        return info;
    }
}
