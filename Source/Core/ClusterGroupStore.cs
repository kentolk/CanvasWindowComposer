using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CanvasDesktop;

/// <summary>
/// A manually created window group (step 11). Unlike the BFS clusters of
/// <see cref="SnapCluster"/> — which only bind windows sitting within a few
/// pixels and dissolve as soon as they drift apart — group members stay
/// together regardless of distance until the user disbands them.
/// </summary>
internal sealed class ClusterGroup
{
    public int Id { get; init; }
    public List<IntPtr> Members { get; } = new();
}

/// <summary>
/// Wire shape of one group. Members cross the JSON boundary as plain longs —
/// serializing <see cref="IntPtr"/> directly would depend on runtime details.
/// </summary>
internal sealed class ClusterGroupDto
{
    public int Id { get; set; }
    public long[] Members { get; set; } = Array.Empty<long>();
}

/// <summary>
/// Persistence and bookkeeping for manual cluster groups: union on create,
/// single-group-per-handle invariant, atomic save next to
/// window_positions.json. Mutations are in-memory only — callers decide when
/// to <see cref="Save"/>.
/// </summary>
internal sealed class ClusterGroupStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _filePath;
    private readonly List<ClusterGroup> _groups = new();

    public ClusterGroupStore(string? directory = null)
    {
        _filePath = Path.Combine(directory ?? AppConfig.ConfigDir, "cluster_groups.json");
    }

    public string FilePath => _filePath;

    public IReadOnlyList<ClusterGroup> Groups => _groups;

    /// <summary>The group containing <paramref name="hWnd"/>, or null.</summary>
    public ClusterGroup? GroupOf(IntPtr hWnd)
    {
        foreach (var group in _groups)
            if (group.Members.Contains(hWnd))
                return group;
        return null;
    }

    /// <summary>
    /// Creates a group from <paramref name="handles"/> (zero handles and
    /// duplicates dropped; fewer than two distinct windows is refused). Any
    /// existing group sharing a member dissolves into the union, because a
    /// handle may belong to at most one group. Returns null on refusal.
    /// </summary>
    public ClusterGroup? CreateGroup(IEnumerable<IntPtr> handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        var requested = handles.Where(h => h != IntPtr.Zero).Distinct().ToList();
        if (requested.Count < 2) return null;

        var merged = new List<IntPtr>(requested);
        foreach (var group in _groups
                     .Where(g => requested.Any(m => g.Members.Contains(m)))
                     .ToList())
        {
            _groups.Remove(group);
            foreach (IntPtr member in group.Members)
                if (!merged.Contains(member))
                    merged.Add(member);
        }

        int id = _groups.Count == 0 ? 0 : _groups.Max(g => g.Id) + 1;
        var created = new ClusterGroup { Id = id };
        created.Members.AddRange(merged);
        _groups.Add(created);
        return created;
    }

    /// <summary>
    /// Removes one member; a group left with fewer than two windows disbands.
    /// True when the store changed.
    /// </summary>
    public bool RemoveMember(IntPtr hWnd)
    {
        var group = GroupOf(hWnd);
        if (group is null) return false;
        group.Members.Remove(hWnd);
        if (group.Members.Count < 2)
            _groups.Remove(group);
        return true;
    }

    /// <summary>Disbands the group containing <paramref name="hWnd"/>. True when one existed.</summary>
    public bool DisbandGroupOf(IntPtr hWnd)
    {
        var group = GroupOf(hWnd);
        if (group is null) return false;
        _groups.Remove(group);
        return true;
    }

    /// <summary>
    /// Drops dead handles from every group and disbands groups left below two
    /// members. True when anything changed. A null <paramref name="isAlive"/>
    /// only disbands already-degenerate groups.
    /// </summary>
    public bool PruneDead(Func<IntPtr, bool>? isAlive)
    {
        bool changed = false;
        foreach (var group in _groups.ToList())
        {
            if (isAlive is not null)
                changed |= group.Members.RemoveAll(h => !isAlive(h)) > 0;
            if (group.Members.Count < 2)
            {
                _groups.Remove(group);
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>Test hook: replaces the whole in-memory state.</summary>
    public void SetGroups(IEnumerable<ClusterGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        _groups.Clear();
        _groups.AddRange(groups);
    }

    /// <summary>
    /// Shifts every rect by (dx, dy) — the pure core of group transport,
    /// preserving the mutual offsets of the members. Negative source
    /// coordinates are plain arithmetic.
    /// </summary>
    public static IReadOnlyDictionary<IntPtr, WindowRect> TranslateGroup(
        IReadOnlyDictionary<IntPtr, WindowRect> rects, int dx, int dy)
    {
        var result = new Dictionary<IntPtr, WindowRect>(rects.Count);
        foreach (var (hWnd, rect) in rects)
            result[hWnd] = new WindowRect(rect.X + dx, rect.Y + dy, rect.W, rect.H);
        return result;
    }

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            _groups.Clear();
            return;
        }

        try
        {
            string json = File.ReadAllText(_filePath);
            List<ClusterGroupDto>? loaded =
                JsonSerializer.Deserialize<List<ClusterGroupDto>>(json, SerializerOptions);
            _groups.Clear();
            if (loaded is null) return;

            var seen = new HashSet<IntPtr>();
            var usedIds = new HashSet<int>();
            foreach (var dto in loaded.Where(d => d is not null))
            {
                // Explicit "Members": null in the JSON overwrites the array
                // default with null — coalesce or the whole file kills startup.
                var members = (dto!.Members ?? Array.Empty<long>())
                    .Select(raw => (IntPtr)raw)
                    .Where(h => h != IntPtr.Zero && seen.Add(h))
                    .ToList();
                if (members.Count < 2) continue;

                int id = Math.Max(0, dto.Id);
                while (!usedIds.Add(id)) id++;
                var group = new ClusterGroup { Id = id };
                group.Members.AddRange(members);
                _groups.Add(group);
            }
        }
        catch (JsonException)
        {
            // Malformed JSON: keep the last valid groups, do not crash.
        }
        catch (IOException)
        {
            // A transient file error must not take down the cluster flow.
        }
    }

    public void Save()
    {
        string? directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        // Atomic replace (SceneStore pattern): a crash mid-write leaves the
        // previous groups intact.
        var dtos = _groups.Select(g => new ClusterGroupDto
        {
            Id = g.Id,
            Members = g.Members.Select(h => (long)h).ToArray(),
        }).ToArray();
        string tempPath = _filePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(dtos, SerializerOptions));
        File.Move(tempPath, _filePath, overwrite: true);
    }
}