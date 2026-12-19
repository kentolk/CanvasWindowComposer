using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop;

/// <summary>
/// Unifies every launcher source (step 14): open windows, suspended ghosts,
/// bookmarks, working spaces, anchors, workspace scenes (step 22), Start Menu
/// apps and quick commands. Sources hand raw <see cref="LauncherCandidate"/>
/// lists over; the pure <see cref="LauncherIndex"/> decides scope, scoring
/// and order.
/// </summary>
internal sealed class LauncherService
{
    private readonly WindowSearchService _windowSearch;
    private readonly SuspendService _suspend;
    private readonly WindowPositionStore _positions;
    private readonly SceneStore? _scenes;
    private readonly SynchronizationContext? _syncContext;
    private readonly Task _indexTask;

    // Null until the background Start Menu scan finishes; volatile so the UI
    // thread sees the fully built list the moment it is published.
    private volatile List<LauncherCandidate>? _appCandidates;

    public event Action? AppsIndexed;

    public LauncherService(
        WindowSearchService windowSearch,
        SuspendService suspend,
        WindowPositionStore positions,
        IEnumerable<string>? lnkPaths = null,
        SceneStore? scenes = null)
    {
        _windowSearch = windowSearch;
        _suspend = suspend;
        _positions = positions;
        _scenes = scenes;
        _syncContext = SynchronizationContext.Current;

        // Explicit paths (tests) index synchronously; production scans the
        // Start Menu in the background so the first Alt+S never blocks the UI.
        if (lnkPaths != null)
        {
            _appCandidates = StartMenuAppIndex.BuildItems(lnkPaths);
            _indexTask = Task.CompletedTask;
        }
        else
        {
            _indexTask = Task.Run(() =>
            {
                try { _appCandidates = StartMenuAppIndex.BuildItems(EnumerateLnkFiles()); }
                catch { _appCandidates = new List<LauncherCandidate>(); }
                RaiseAppsIndexed();
            });
        }
    }

    /// <summary>Empty query: recent windows, same Z-order the legacy overlay showed.</summary>
    public List<LauncherItem> DefaultItems()
    {
        var items = new List<LauncherItem>();
        foreach (var recent in _windowSearch.GetRecentWindows())
        {
            items.Add(new LauncherItem(new LauncherCandidate(
                LauncherItemKind.Window, recent.Display, HWnd: recent.HWnd), 0));
        }
        return items;
    }

    /// <summary>
    /// Full launcher query. The raw text keeps its filter prefix ('@', ':',
    /// '&gt;') so <see cref="LauncherIndex"/> can scope candidates and append
    /// the Run entry; the stripped text drives source enumeration.
    /// </summary>
    public List<LauncherItem> Query(string? raw)
    {
        var (scope, text) = LauncherIndex.ParseQuery(raw);
        if (text.Length == 0) return DefaultItems();

        var candidates = new List<LauncherCandidate>();

        if (scope is LauncherScope.All or LauncherScope.Windows)
            candidates.AddRange(_windowSearch.GetWindowCandidates(text));

        if (scope is LauncherScope.All or LauncherScope.Places)
        {
            candidates.AddRange(SuspendedCandidates());
            candidates.AddRange(BookmarkCandidates());
            candidates.AddRange(WorkspaceCandidates());
            candidates.AddRange(AnchorCandidates());
            candidates.AddRange(SceneCandidates());
        }

        if (scope is LauncherScope.All or LauncherScope.Commands)
        {
            if (_appCandidates is { } apps)
                candidates.AddRange(apps);

            foreach (var (id, display) in LauncherCommands.All)
            {
                candidates.Add(new LauncherCandidate(
                    LauncherItemKind.Command, display,
                    Subtitle: "canvas command",
                    CommandId: id,
                    FuzzyText: display));
            }
        }

        return LauncherIndex.Query(candidates, raw);
    }

    /// <summary>
    /// Bound the window process cache the same way the overlay's own search
    /// service does on every open — pid reuse must not leak stale metadata.
    /// </summary>
    public void ClearCache() => _windowSearch.ClearCache();

    private List<LauncherCandidate> SuspendedCandidates()
    {
        var candidates = new List<LauncherCandidate>();
        foreach (var entry in _suspend.Entries)
        {
            string exeName = Path.GetFileNameWithoutExtension(entry.ExePath);
            string title = string.IsNullOrWhiteSpace(entry.Title) ? exeName : entry.Title;
            candidates.Add(new LauncherCandidate(
                LauncherItemKind.SuspendedApp,
                title,
                Subtitle: $"suspended · {exeName}",
                Pid: entry.Pid,
                FuzzyText: $"{title} {exeName} {entry.ExePath}"));
        }
        return candidates;
    }

    private List<LauncherCandidate> BookmarkCandidates()
    {
        var candidates = new List<LauncherCandidate>();
        foreach (var (key, point) in _positions.Bookmarks)
        {
            if (!int.TryParse(key, out int slot) || slot < 1 || slot > WorkingSpaces.SlotCount) continue;

            string name = string.IsNullOrWhiteSpace(point.Name) ? $"Bookmark {slot}" : $"{point.Name}";
            candidates.Add(new LauncherCandidate(
                LauncherItemKind.Bookmark,
                name.StartsWith("Bookmark ", StringComparison.OrdinalIgnoreCase) ? name : $"Bookmark {slot}: {name}",
                Subtitle: "bookmark",
                Slot: slot,
                FuzzyText: name));
        }
        return candidates;
    }

    private List<LauncherCandidate> WorkspaceCandidates()
    {
        var candidates = new List<LauncherCandidate>();
        for (int slot = 1; slot <= WorkingSpaces.SlotCount; slot++)
        {
            candidates.Add(new LauncherCandidate(
                LauncherItemKind.Workspace,
                $"Workspace {slot}",
                Subtitle: "working space",
                Slot: slot,
                FuzzyText: $"Workspace {slot}"));
        }
        return candidates;
    }

    private List<LauncherCandidate> AnchorCandidates()
    {
        var candidates = new List<LauncherCandidate>();
        foreach (var anchor in _positions.Anchors)
        {
            string name = string.IsNullOrWhiteSpace(anchor.Name) ? anchor.Id : anchor.Name;
            candidates.Add(new LauncherCandidate(
                LauncherItemKind.Anchor,
                $"Anchor: {name}",
                Subtitle: "canvas anchor",
                WorldX: anchor.X,
                WorldY: anchor.Y,
                FuzzyText: $"Anchor {name} {anchor.Id}"));
        }
        return candidates;
    }

    /// <summary>
    /// Saved workspace scenes (step 22). The scene name rides along as
    /// <see cref="LauncherCandidate.SceneName"/> so activation replays the
    /// scene instead of guessing from the display text.
    /// </summary>
    private List<LauncherCandidate> SceneCandidates()
    {
        var candidates = new List<LauncherCandidate>();
        if (_scenes is null) return candidates;

        foreach (var scene in _scenes.Scenes)
        {
            candidates.Add(new LauncherCandidate(
                LauncherItemKind.Scene,
                $"Scene: {scene.Name}",
                Subtitle: "workspace scene",
                SceneName: scene.Name,
                FuzzyText: $"scene {scene.Name}"));
        }
        return candidates;
    }

    private static IEnumerable<string> EnumerateLnkFiles()
    {
        string[] roots =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
        };

        foreach (string root in roots)
        {
            if (string.IsNullOrEmpty(root)) continue;

            // Materialize inside the try (yield inside try-with-catch is not
            // allowed): a root the profile cannot read must not fail the scan.
            List<string> files;
            try
            {
                files = new List<string>(Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories));
            }
            catch
            {
                continue;
            }

            foreach (string file in files)
                yield return file;
        }
    }

    private void RaiseAppsIndexed()
    {
        var handler = AppsIndexed;
        if (handler is null) return;

        if (_syncContext != null)
            _syncContext.Post(_ => handler(), null);
        else
            handler();
    }
}