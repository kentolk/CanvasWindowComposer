using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CanvasDesktop;

internal sealed record BookmarkPoint(string Name, double X, double Y, double Zoom);

internal sealed record CanvasAnchor(string Id, string Name, double X, double Y);

/// <summary>Persists camera bookmarks and anchor points independently of Win32.</summary>
internal sealed class BookmarkStore
{
    private sealed class BookmarkDocument
    {
        public BookmarkPoint Home { get; set; } = new("Home", 0, 0, 1);
        public BookmarkPoint? PreviousBeforeHome { get; set; }
        public Dictionary<string, BookmarkPoint> Bookmarks { get; set; } = new();
        public List<CanvasAnchor> Anchors { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Dictionary<string, BookmarkPoint> _bookmarks = new(StringComparer.Ordinal);
    private readonly List<CanvasAnchor> _anchors = new();

    private BookmarkPoint _home = new("Home", 0, 0, 1);
    private BookmarkPoint? _previousBeforeHome;

    public BookmarkPoint Home
    {
        get => _home;
        set
        {
            _home = value ?? throw new ArgumentNullException(nameof(value));
            Save();
        }
    }

    public IReadOnlyDictionary<string, BookmarkPoint> Bookmarks => _bookmarks;
    public IReadOnlyList<CanvasAnchor> Anchors => _anchors;

    public BookmarkStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppConfig.ConfigDir, "bookmarks.json");
        Load();
    }

    public void SaveBookmark(string key, string name, double x, double y, double zoom)
    {
        ValidateKey(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _bookmarks[key] = new BookmarkPoint(name, x, y, zoom);
        Save();
    }

    public BookmarkPoint? GetBookmark(string key)
    {
        ValidateKey(key);
        return _bookmarks.TryGetValue(key, out var point) ? point : null;
    }

    public bool RemoveBookmark(string key)
    {
        ValidateKey(key);
        bool removed = _bookmarks.Remove(key);
        if (removed) Save();
        return removed;
    }

    public BookmarkPoint ToggleHome(double currentX, double currentY, double currentZoom)
    {
        var current = new BookmarkPoint("Previous", currentX, currentY, currentZoom);
        BookmarkPoint target = _previousBeforeHome ?? _home;
        _previousBeforeHome = current;
        Save();
        return target;
    }

    public void AddAnchor(CanvasAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        if (_anchors.Any(existing => existing.Id == anchor.Id))
            _anchors.RemoveAll(existing => existing.Id == anchor.Id);
        _anchors.Add(anchor);
        Save();
    }

    public bool RemoveAnchor(string id)
    {
        int removed = _anchors.RemoveAll(anchor => anchor.Id == id);
        if (removed != 0) Save();
        return removed != 0;
    }

    /// <summary>
    /// Translate a dragged window by the same world-space delta as a camera
    /// jump, keeping its screen-space position fixed during the jump.
    /// </summary>
    public static WorldRect ComputeMoveWindowToBookmark(
        WorldRect window, BookmarkPoint currentCamera, BookmarkPoint destination)
    {
        window.X += destination.X - currentCamera.X;
        window.Y += destination.Y - currentCamera.Y;
        return window;
    }

    private void Load()
    {
        if (!File.Exists(_path)) return;

        try
        {
            var document = JsonSerializer.Deserialize<BookmarkDocument>(File.ReadAllText(_path), JsonOptions);
            if (document is null) return;

            if (document.Home is not null)
                _home = document.Home;
            _previousBeforeHome = document.PreviousBeforeHome;

            foreach (var (key, point) in document.Bookmarks ?? new Dictionary<string, BookmarkPoint>())
            {
                if (IsValidKey(key) && point is not null)
                    _bookmarks[key] = point;
            }

            if (document.Anchors is not null)
            {
                foreach (var anchor in document.Anchors)
                {
                    if (anchor is not null && !string.IsNullOrWhiteSpace(anchor.Id))
                        _anchors.Add(anchor);
                }
            }
        }
        catch (JsonException)
        {
            Reset();
        }
        catch (IOException)
        {
            Reset();
        }
    }

    private void Save()
    {
        string? directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var document = new BookmarkDocument
        {
            Home = _home,
            PreviousBeforeHome = _previousBeforeHome,
            Bookmarks = new Dictionary<string, BookmarkPoint>(_bookmarks),
            Anchors = new List<CanvasAnchor>(_anchors)
        };
        File.WriteAllText(_path, JsonSerializer.Serialize(document, JsonOptions));
    }

    private void Reset()
    {
        _home = new BookmarkPoint("Home", 0, 0, 1);
        _previousBeforeHome = null;
        _bookmarks.Clear();
        _anchors.Clear();
    }

    private static void ValidateKey(string key)
    {
        if (!IsValidKey(key))
            throw new ArgumentOutOfRangeException(nameof(key), "Bookmark keys must be strings from 1 through 9.");
    }

    private static bool IsValidKey(string? key) =>
        key is { Length: 1 } && key[0] is >= '1' and <= '9';
}
