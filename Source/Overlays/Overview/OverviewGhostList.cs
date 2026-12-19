using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Suspended-window ghost cards for the overview (step 7.3): one world-space
/// rect per <see cref="SuspendedWindowEntry"/>, hit-tested like real windows.
/// Pure container — the manager converts saved screen rects through the canvas
/// camera and pushes the visuals to the grid renderer.
/// </summary>
internal sealed class OverviewGhostList
{
    public readonly record struct Ghost(int Pid, WorldRect World, string Title, string? SnapshotPath);

    private readonly List<Ghost> _ghosts = new();

    public IReadOnlyList<Ghost> Ghosts => _ghosts;
    public int Count => _ghosts.Count;

    /// <summary>Rebuild from the session entries; <paramref name="screenToWorld"/> maps a saved rect.</summary>
    public void Refresh(IEnumerable<SuspendedWindowEntry> entries, Func<WindowRect, WorldRect> screenToWorld)
    {
        _ghosts.Clear();
        foreach (SuspendedWindowEntry entry in entries)
            _ghosts.Add(new Ghost(entry.Pid, screenToWorld(entry.Rect), entry.Title, entry.SnapshotPath));
    }

    /// <summary>World-space hit test in list order (first match wins); -1 when nothing contains the point.</summary>
    public int HitTest(double worldX, double worldY)
    {
        for (int i = 0; i < _ghosts.Count; i++)
        {
            var w = _ghosts[i].World;
            if (worldX >= w.X && worldX <= w.X + w.W &&
                worldY >= w.Y && worldY <= w.Y + w.H)
                return i;
        }
        return -1;
    }

    /// <summary>Index of the ghost carrying this pid, or -1.</summary>
    public int IndexOfPid(int pid)
    {
        for (int i = 0; i < _ghosts.Count; i++)
            if (_ghosts[i].Pid == pid) return i;
        return -1;
    }

    public void Clear() => _ghosts.Clear();
}