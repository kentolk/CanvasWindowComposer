using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CanvasDesktop;

/// <summary>
/// Persists suspended window entries to session.json next to config.ini
/// (step 7.1). Pure store: snapshot capture, the polite WM_CLOSE and the
/// relaunch are the 7.2 SuspendService's job — this only remembers WHAT was
/// suspended, WHERE it sat, and which snapshot file belongs to it, and
/// matches rediscovered windows back to their entries. Deliberately separate
/// from the ad-hoc position persistence (window_positions.json): the two
/// files never overwrite each other.
/// </summary>
internal sealed class SessionStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private readonly List<SuspendedWindowEntry> _entries = new();

    public SessionStore(string? directory = null)
    {
        _filePath = Path.Combine(directory ?? AppConfig.ConfigDir, "session.json");
    }

    public string FilePath => _filePath;

    public IReadOnlyList<SuspendedWindowEntry> Entries => _entries;

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            _entries.Clear();
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            List<SuspendedWindowEntry>? loaded =
                JsonSerializer.Deserialize<List<SuspendedWindowEntry>>(json, SerializerOptions);
            _entries.Clear();
            if (loaded is not null)
                _entries.AddRange(loaded.Where(e => e is not null &&
                    !string.IsNullOrWhiteSpace(e.ExePath)));
        }
        catch (JsonException)
        {
            // Malformed JSON: keep the last valid entries, do not crash.
        }
        catch (IOException)
        {
            // A transient file error must not take down the session flow.
        }
    }

    public void Save()
    {
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // Atomic replace: write a sibling temp file, then MoveFileEx over the
        // real path — a crash mid-write leaves the previous session intact.
        string tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(_entries, SerializerOptions));
        File.Move(tempPath, _filePath, overwrite: true);
    }

    /// <summary>
    /// Records a suspended window and saves. An entry with the same PID is
    /// replaced — suspending one process twice keeps a single, newest entry.
    /// </summary>
    public void Add(SuspendedWindowEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        int index = _entries.FindIndex(e => e.Pid == entry.Pid);
        if (index >= 0)
            _entries[index] = entry;
        else
            _entries.Add(entry);
        Save();
    }

    /// <summary>Removes the entry for a PID (the 7.2 service deletes its PNG) and saves.</summary>
    public bool Remove(int pid)
    {
        int index = _entries.FindIndex(e => e.Pid == pid);
        if (index < 0) return false;
        _entries.RemoveAt(index);
        Save();
        return true;
    }

    /// <summary>
    /// Re-keys an entry to a new process id — relaunch records the spawned
    /// process so its window matches through the PID tier. False when no
    /// entry carries <paramref name="oldPid"/>.
    /// </summary>
    public bool ReplacePid(int oldPid, int newPid)
    {
        int index = _entries.FindIndex(e => e.Pid == oldPid);
        if (index < 0) return false;
        _entries[index] = _entries[index] with { Pid = newPid };
        Save();
        return true;
    }

    /// <summary>
    /// Matches a window the app just discovered — one it relaunched, or one
    /// the user reopened by hand — back to a suspended entry. Specificity
    /// order: the exact recorded PID (relaunch mode knows the new process),
    /// then exe + title, then exe alone so a title that drifted still finds
    /// its entry. Exe paths compare case-insensitively (Windows), titles
    /// compare exactly.
    /// </summary>
    public bool TryMatchDiscovered(int pid, string? exePath, string? title,
        out SuspendedWindowEntry? entry)
    {
        entry = null;

        if (pid > 0)
        {
            foreach (SuspendedWindowEntry candidate in _entries)
                if (candidate.Pid == pid)
                {
                    entry = candidate;
                    return true;
                }
        }

        if (string.IsNullOrWhiteSpace(exePath)) return false;

        foreach (SuspendedWindowEntry candidate in _entries)
            if (IsSameExe(candidate.ExePath, exePath) &&
                string.Equals(candidate.Title, title, StringComparison.Ordinal))
            {
                entry = candidate;
                return true;
            }

        foreach (SuspendedWindowEntry candidate in _entries)
            if (IsSameExe(candidate.ExePath, exePath))
            {
                entry = candidate;
                return true;
            }

        return false;
    }

    private static bool IsSameExe(string? saved, string discovered) =>
        string.Equals(saved, discovered, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// One window suspended into the session: what was running (PID, exe, title),
/// the screen rect it held when suspended, and the snapshot image the 7.2
/// capture writes for it (null when no snapshot exists).
/// </summary>
internal sealed record SuspendedWindowEntry(
    int Pid,
    string ExePath,
    string Title,
    WindowRect Rect,
    string? SnapshotPath = null);