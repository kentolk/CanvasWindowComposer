using System;
using System.Collections.Generic;
using System.IO;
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

    public WindowPositionStore(string? directory = null)
    {
        _filePath = Path.Combine(directory ?? AppConfig.ConfigDir, "window_positions.json");
    }

    public string FilePath => _filePath;

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            _positions = new Dictionary<string, SavedPosition>();
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            _positions = JsonSerializer.Deserialize<Dictionary<string, SavedPosition>>(json, SerializerOptions)
                         ?? new Dictionary<string, SavedPosition>();
        }
        catch (JsonException)
        {
            // Malformed JSON: keep the last valid positions, do not crash.
        }
    }

    public void Save()
    {
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_positions, SerializerOptions));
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
}
