using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CanvasDesktop;

/// <summary>
/// Persists window positions across app restarts to window_positions.json
/// next to config.ini. Two key tiers: "process|title" is primary, bare
/// "process" is the fallback — a window whose title changed still finds its
/// position through the fallback tier. Missing file = empty store; malformed
/// JSON keeps the last valid entries without crashing.
/// </summary>
internal sealed class WindowPositionStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private Dictionary<string, SavedPosition> _positions = new();
    private readonly Dictionary<string, CameraPoint> _bookmarks = new(StringComparer.Ordinal);
    private readonly List<CanvasAnchor> _anchors = new();
    private readonly List<PinnedWindowIdentity> _pinnedWindows = new();
    private CameraPoint _home = new("Home", 0, 0, 1);
    private CameraPoint? _previousBeforeHome;

    public WindowPositionStore(string? directory = null)
    {
        _filePath = Path.Combine(directory ?? AppConfig.ConfigDir, "window_positions.json");
    }

    public string FilePath => _filePath;
    public CameraPoint Home
    {
        get => _home;
        set
        {
            _home = value ?? throw new ArgumentNullException(nameof(value));
            Save();
        }
    }

    public IReadOnlyDictionary<string, CameraPoint> Bookmarks => _bookmarks;
    public IReadOnlyList<CanvasAnchor> Anchors => _anchors;
    public IReadOnlyList<PinnedWindowIdentity> PinnedWindows => _pinnedWindows;

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            _positions = new Dictionary<string, SavedPosition>();
            _bookmarks.Clear();
            _anchors.Clear();
            _pinnedWindows.Clear();
            _home = new CameraPoint("Home", 0, 0, 1);
            _previousBeforeHome = null;
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty(nameof(PersistedData.Positions), out _) &&
                (document.RootElement.TryGetProperty(nameof(PersistedData.Bookmarks), out _) ||
                 document.RootElement.TryGetProperty(nameof(PersistedData.Home), out _)))
            {
                var data = JsonSerializer.Deserialize<PersistedData>(json, SerializerOptions);
                _positions = data?.Positions ?? new Dictionary<string, SavedPosition>();
                _bookmarks.Clear();
                if (data?.Bookmarks is not null)
                {
                    foreach (var (key, point) in data.Bookmarks)
                        if (IsBookmarkKey(key) && point is not null)
                            _bookmarks[key] = point;
                }
                _anchors.Clear();
                if (data?.Anchors is not null)
                    _anchors.AddRange(data.Anchors.Where(anchor => anchor is not null &&
                        !string.IsNullOrWhiteSpace(anchor.Id)));
                _pinnedWindows.Clear();
                if (data?.PinnedWindows is not null)
                    _pinnedWindows.AddRange(data.PinnedWindows.Where(entry => entry is not null &&
                        !string.IsNullOrEmpty(entry.Process)));
                _home = data?.Home ?? new CameraPoint("Home", 0, 0, 1);
                _previousBeforeHome = data?.PreviousBeforeHome;
            }
            else
            {
                _positions = JsonSerializer.Deserialize<Dictionary<string, SavedPosition>>(json, SerializerOptions)
                             ?? new Dictionary<string, SavedPosition>();
                _bookmarks.Clear();
                _anchors.Clear();
                _pinnedWindows.Clear();
                _home = new CameraPoint("Home", 0, 0, 1);
                _previousBeforeHome = null;
            }
        }
        catch (JsonException)
        {
            // Malformed JSON: keep the last valid positions, do not crash.
        }
        catch (IOException)
        {
            // A transient file error must not take down window discovery.
        }
    }

    public void Save()
    {
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var data = new PersistedData
        {
            Positions = _positions,
            Bookmarks = new Dictionary<string, CameraPoint>(_bookmarks),
            Home = _home,
            PreviousBeforeHome = _previousBeforeHome,
            Anchors = new List<CanvasAnchor>(_anchors),
            PinnedWindows = new List<PinnedWindowIdentity>(_pinnedWindows)
        };

        // Atomic replace (JsonFileIo): a crash mid-write used to leave
        // a truncated window_positions.json — bookmarks, anchors and Home are
        // unrecoverable across restarts, unlike the in-memory "last valid"
        // fallback of a process that no longer exists.
        JsonFileIo.Save(_filePath, data);
    }

    public void SaveBookmark(string key, string name, double x, double y, double zoom)
    {
        ValidateBookmarkKey(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _bookmarks[key] = new CameraPoint(name, x, y, zoom);
        Save();
    }

    public CameraPoint? GetBookmark(string key)
    {
        ValidateBookmarkKey(key);
        return _bookmarks.TryGetValue(key, out var point) ? point : null;
    }

    public bool RemoveBookmark(string key)
    {
        ValidateBookmarkKey(key);
        bool removed = _bookmarks.Remove(key);
        if (removed) Save();
        return removed;
    }

    public CameraPoint ToggleHome(double currentX, double currentY, double currentZoom)
    {
        var current = new CameraPoint("Previous", currentX, currentY, currentZoom);
        CameraPoint target = _previousBeforeHome ?? _home;
        _previousBeforeHome = current;
        Save();
        return target;
    }

    public void SetAnchors(IEnumerable<CanvasAnchor> anchors)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        var values = anchors.ToList();
        if (values.Any(anchor => anchor is null || string.IsNullOrWhiteSpace(anchor.Id)))
            throw new ArgumentException("Anchors must have a non-empty ID.", nameof(anchors));
        _anchors.Clear();
        _anchors.AddRange(values);
        Save();
    }

    /// <summary>
    /// Ad-hoc pins survive restarts: identity is process + title. A title-free
    /// entry pins every window of the process; with a title it pins just that
    /// window (a title change after the pin loses the match — the user re-pins).
    /// </summary>
    private static bool MatchesPin(PinnedWindowIdentity entry, string process, string title) =>
        string.Equals(entry.Process, process, StringComparison.OrdinalIgnoreCase) &&
        (string.IsNullOrEmpty(entry.Title) ||
         string.Equals(entry.Title, title, StringComparison.OrdinalIgnoreCase));

    public bool IsPinnedWindow(string process, string title)
    {
        if (string.IsNullOrEmpty(process))
            return false;
        return _pinnedWindows.Any(entry => MatchesPin(entry, process, title));
    }

    public void SetPinnedWindow(string process, string title, bool pinned)
    {
        if (string.IsNullOrEmpty(process))
            return;

        if (pinned)
        {
            if (!IsPinnedWindow(process, title))
                _pinnedWindows.Add(new PinnedWindowIdentity(process, title));
        }
        else
        {
            _pinnedWindows.RemoveAll(entry => MatchesPin(entry, process, title));
        }
        Save();
    }

    public static WorldRect ComputeMoveWindowToBookmark(
        WorldRect window, CameraPoint currentCamera, CameraPoint destination)
    {
        window.X += destination.X - currentCamera.X;
        window.Y += destination.Y - currentCamera.Y;
        return window;
    }

    /// <summary>
    /// Records a window's world rect under both key tiers so a title change
    /// (primary miss) still resolves through the process-level fallback.
    /// Windows with no process identity are skipped — they can't be keyed.
    /// </summary>
    public void Set(string process, string title, WindowRect rect)
    {
        if (string.IsNullOrEmpty(process))
            return;

        var saved = new SavedPosition { X = rect.X, Y = rect.Y, W = rect.W, H = rect.H };
        _positions[process + "|" + title] = saved;
        _positions[process] = saved;
    }

    /// <summary>Primary key first, then the process-level fallback.</summary>
    public bool TryGet(string process, string title, out WindowRect rect)
    {
        rect = default;
        if (string.IsNullOrEmpty(process))
            return false;

        if (_positions.TryGetValue(process + "|" + title, out SavedPosition? primary))
        {
            rect = primary.ToRect();
            return true;
        }
        if (_positions.TryGetValue(process, out SavedPosition? fallback))
        {
            rect = fallback.ToRect();
            return true;
        }
        return false;
    }

    /// <summary>JSON DTO — settable properties so System.Text.Json round-trips it.</summary>
    private sealed class SavedPosition
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int W { get; set; }
        public int H { get; set; }

        public WindowRect ToRect() => new WindowRect(X, Y, W, H);
    }

    private sealed class PersistedData
    {
        public Dictionary<string, SavedPosition> Positions { get; set; } = new();
        public Dictionary<string, CameraPoint> Bookmarks { get; set; } = new();
        public CameraPoint Home { get; set; } = new("Home", 0, 0, 1);
        public CameraPoint? PreviousBeforeHome { get; set; }
        public List<CanvasAnchor> Anchors { get; set; } = new();
        public List<PinnedWindowIdentity> PinnedWindows { get; set; } = new();
    }

    private static void ValidateBookmarkKey(string key)
    {
        if (!IsBookmarkKey(key))
            throw new ArgumentOutOfRangeException(nameof(key), "Bookmark keys must be strings from 1 through 5.");
    }

    // Five bookmark slots, matching WorkingSpaces.SlotCount - the user asked
    // for parity: nine bookmarks against five spaces read as a bug.
    private static bool IsBookmarkKey(string? key) =>
        key is { Length: 1 } && key[0] is >= '1' and <= '5';
}

internal sealed record CameraPoint(string Name, double X, double Y, double Zoom);
internal sealed record CanvasAnchor(string Id, string Name, double X, double Y);
internal sealed record PinnedWindowIdentity(string Process, string Title);
