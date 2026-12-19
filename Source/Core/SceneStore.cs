using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CanvasDesktop;

/// <summary>
/// One window captured into a scene: its process identity (the raw name the
/// api reports, '.exe' suffix and all), the title it carried, the world rect
/// it held, and the Working Space slot (1..5) its centre sat in at capture
/// time (0 = outside every zone). The rect already carries the position
/// inside the zone, so the slot is descriptive metadata for future automation,
/// not a second source of truth.
/// </summary>
internal sealed record SceneWindow(
    string Process,
    string Title,
    WindowRect Rect,
    int Workspace = 0);

/// <summary>
/// One saved workspace scene (step 22): the camera it was captured at, the
/// window layout across Working Spaces 1..5, and the optional lists the
/// switcher acts on — exes to launch and process names to softly suspend
/// through the SuspendService. Deliberately a separate file from
/// window_positions.json (ad-hoc persistence) and session.json (suspend
/// memory): the three never overwrite each other.
/// </summary>
internal sealed record WorkspaceScene(
    string Name,
    double CameraX,
    double CameraY,
    double Zoom,
    IReadOnlyList<SceneWindow>? Windows = null,
    IReadOnlyList<string>? LaunchExes = null,
    IReadOnlyList<string>? SuspendProcesses = null);

/// <summary>
/// Persists workspace scenes to scenes.json next to config.ini (step 22).
/// Pure store in the SessionStore mould: atomic '.tmp' + File.Move replace,
/// malformed JSON keeps the last valid entries, a missing file starts empty.
/// Capturing and applying the live canvas is the SceneService's job — this
/// only remembers WHAT a scene held and matches names back.
/// </summary>
internal sealed class SceneStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private readonly List<WorkspaceScene> _scenes = new();

    public SceneStore(string? directory = null)
    {
        _filePath = Path.Combine(directory ?? AppConfig.ConfigDir, "scenes.json");
    }

    public string FilePath => _filePath;

    public IReadOnlyList<WorkspaceScene> Scenes => _scenes;

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            _scenes.Clear();
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            List<WorkspaceScene>? loaded =
                JsonSerializer.Deserialize<List<WorkspaceScene>>(json, SerializerOptions);
            _scenes.Clear();
            if (loaded is not null)
                _scenes.AddRange(loaded.Where(s => s is not null &&
                    !string.IsNullOrWhiteSpace(s.Name)));
        }
        catch (JsonException)
        {
            // Malformed JSON: keep the last valid scenes, do not crash.
        }
        catch (IOException)
        {
            // A transient file error must not take down the scene flow.
        }
    }

    public void Save()
    {
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // Atomic replace: write a sibling temp file, then MoveFileEx over the
        // real path — a crash mid-write leaves the previous scenes intact.
        string tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(_scenes, SerializerOptions));
        File.Move(tempPath, _filePath, overwrite: true);
    }

    /// <summary>
    /// Records a scene and saves. An entry with the same name (case-folded)
    /// is replaced — saving "Work" twice keeps a single, newest entry.
    /// </summary>
    public void SaveScene(WorkspaceScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(scene.Name);
        if (!double.IsFinite(scene.CameraX) || !double.IsFinite(scene.CameraY) ||
            !double.IsFinite(scene.Zoom))
        {
            throw new ArgumentOutOfRangeException(nameof(scene),
                "Scene camera values must be finite numbers.");
        }

        var normalized = scene with
        {
            Name = scene.Name.Trim(),
            Windows = scene.Windows?.Where(w => w is not null &&
                !string.IsNullOrWhiteSpace(w.Process)).ToList(),
            LaunchExes = scene.LaunchExes?.Where(e => !string.IsNullOrWhiteSpace(e)).ToList(),
            SuspendProcesses = scene.SuspendProcesses?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList(),
        };

        int index = FindIndex(normalized.Name);
        if (index >= 0)
            _scenes[index] = normalized;
        else
            _scenes.Add(normalized);
        Save();
    }

    /// <summary>Removes the scene with the given name (case-folded) and saves.</summary>
    public bool Remove(string name)
    {
        int index = FindIndex(name);
        if (index < 0) return false;
        _scenes.RemoveAt(index);
        Save();
        return true;
    }

    /// <summary>Finds a scene by name (case-folded, trimmed).</summary>
    public bool TryGet(string name, out WorkspaceScene? scene)
    {
        int index = FindIndex(name);
        scene = index >= 0 ? _scenes[index] : null;
        return index >= 0;
    }

    private int FindIndex(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return -1;
        string trimmed = name.Trim();
        return _scenes.FindIndex(s =>
            string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Canonical form for comparing process identities: trimmed, '.exe'
    /// suffix stripped, case-insensitive. Scene matching (service side) and
    /// suspend-list matching both go through this so "APP.EXE" and "app"
    /// name the same process.
    /// </summary>
    public static string NormalizeProcessName(string? name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed.Substring(0, trimmed.Length - 4);
        return trimmed;
    }
}