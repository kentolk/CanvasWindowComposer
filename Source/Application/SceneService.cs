using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Step 22's switching core: captures the live canvas into a scene and
/// replays it. Capture reads the camera plus every tracked window (process
/// identity from the api, Working Space slot from the zone layout) and hands
/// the result to the pure <see cref="SceneStore"/>. Load replays in a fixed
/// order: launch the listed exes (a missing one is logged and skipped, never
/// fatal), softly suspend the listed processes through the SuspendService's
/// polite WM_CLOSE, move every still-tracked window back to its saved rect
/// (title tier first, process tier as fallback — each window consumed at
/// most once), then snap the camera. Windows are only ever closed when they
/// sit on the scene's explicit suspend list: nothing unsaved is touched
/// otherwise. No Win32 of its own — the api, the WindowManager's landing
/// pass and the injected launcher do the real work, so tests run on fakes.
/// </summary>
internal sealed class SceneService
{
    private readonly SceneStore _store;
    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly WorkspaceManager _workspaces;
    private readonly SuspendService _suspend;
    private readonly IProcessLauncher _launcher;
    private readonly WindowManager _wm;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly Action<string>? _log;

    public SceneService(SceneStore store, Canvas canvas, IWindowApi api,
        WorkspaceManager workspaces, SuspendService suspend, IProcessLauncher launcher,
        WindowManager wm, TrackedWindowMetadata? metadata = null, Action<string>? log = null)
    {
        _store = store;
        _canvas = canvas;
        _api = api;
        _workspaces = workspaces;
        _suspend = suspend;
        _launcher = launcher;
        _wm = wm;
        _metadata = metadata;
        _log = log;
    }

    public IReadOnlyList<WorkspaceScene> Scenes => _store.Scenes;

    public bool Delete(string name) => _store.Remove(name);

    /// <summary>
    /// Captures the current camera and window layout under <paramref name="name"/>
    /// and persists it. Throws through from the store on a blank name or a
    /// non-finite camera — the canvas camera is always finite, so in practice
    /// only a blank name reaches the caller.
    /// </summary>
    public WorkspaceScene Capture(string name)
    {
        var windows = new List<SceneWindow>();
        foreach (var (hWnd, world) in _canvas.Windows.ToArray())
        {
            var (procName, _) = _api.GetProcessInfo(_api.GetWindowProcessId(hWnd));
            if (string.IsNullOrWhiteSpace(procName)) continue;

            string title = _api.GetWindowTitle(hWnd);
            var rect = new WindowRect((int)world.X, (int)world.Y, (int)world.W, (int)world.H);
            windows.Add(new SceneWindow(procName, title, rect, ResolveZoneSlot(world)));
        }

        var scene = new WorkspaceScene(name, _canvas.CamX, _canvas.CamY, _canvas.Zoom,
            windows, null, null);
        _store.SaveScene(scene);
        return scene;
    }

    /// <summary>
    /// Replays a saved scene. False when no scene carries the name — the
    /// caller (tray, launcher, IPC) surfaces that as a miss.
    /// </summary>
    public bool Load(string name)
    {
        if (!_store.TryGet(name, out WorkspaceScene? scene) || scene is null)
            return false;

        // 1. Launch list: the launcher already swallows a missing or refused
        //    exe; the log line is what makes the skip discoverable.
        foreach (string exe in scene.LaunchExes ?? Array.Empty<string>())
        {
            if (_launcher.Launch(exe) is null)
                _log?.Invoke($"scene '{scene.Name}': launch skipped '{exe}'");
        }

        // 2. Soft-suspend list, then 3. window rects, then 4. the camera.
        SuspendListed(scene);
        MoveWindows(scene);
        _workspaces.JumpToView(scene.CameraX, scene.CameraY, scene.Zoom);
        return true;
    }

    /// <summary>
    /// Closes every tracked window whose process sits on the scene's suspend
    /// list. Pinned windows and fixed widgets stay — same screen furniture
    /// rule SuspendTrackedWindows applies. The list is explicit: a window
    /// that is not named here is never closed.
    /// </summary>
    private void SuspendListed(WorkspaceScene scene)
    {
        if (scene.SuspendProcesses is null || scene.SuspendProcesses.Count == 0) return;

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in scene.SuspendProcesses)
            wanted.Add(SceneStore.NormalizeProcessName(entry));
        wanted.Remove(string.Empty);
        if (wanted.Count == 0) return;

        foreach (var (hWnd, world) in _canvas.Windows.ToArray())
        {
            if (world.PinnedToScreen) continue;
            if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) continue;

            var (procName, _) = _api.GetProcessInfo(_api.GetWindowProcessId(hWnd));
            if (!wanted.Contains(SceneStore.NormalizeProcessName(procName))) continue;

            _suspend.SuspendWindow(hWnd);
        }
    }

    /// <summary>
    /// Moves every still-tracked window back to its saved rect. Each saved
    /// entry consumes at most one window: the exact process+title match goes
    /// first, then the process-only fallback for a title that drifted. A
    /// saved rect whose window no longer exists is skipped calmly.
    /// </summary>
    private void MoveWindows(WorkspaceScene scene)
    {
        if (scene.Windows is null || scene.Windows.Count == 0) return;

        var tracked = new List<(IntPtr HWnd, string Process, string Title)>();
        foreach (IntPtr hWnd in _canvas.Windows.Keys.ToArray())
        {
            var (procName, _) = _api.GetProcessInfo(_api.GetWindowProcessId(hWnd));
            if (string.IsNullOrWhiteSpace(procName)) continue;
            tracked.Add((hWnd, procName, _api.GetWindowTitle(hWnd)));
        }

        var consumed = new HashSet<IntPtr>();
        foreach (SceneWindow target in scene.Windows)
        {
            IntPtr? hWnd = FindTracked(tracked, target, consumed, exactTitle: true)
                         ?? FindTracked(tracked, target, consumed, exactTitle: false);
            if (hWnd is null) continue;

            consumed.Add(hWnd.Value);
            var rect = target.Rect;
            _canvas.SetWindow(hWnd.Value, rect.X, rect.Y, rect.W, rect.H);
            Land(hWnd.Value);
        }
    }

    private IntPtr? FindTracked(List<(IntPtr HWnd, string Process, string Title)> tracked,
        SceneWindow target, HashSet<IntPtr> consumed, bool exactTitle)
    {
        string process = SceneStore.NormalizeProcessName(target.Process);
        foreach (var (hWnd, procName, title) in tracked)
        {
            if (consumed.Contains(hWnd)) continue;
            if (!string.Equals(SceneStore.NormalizeProcessName(procName), process,
                    StringComparison.OrdinalIgnoreCase))
                continue;
            if (exactTitle && !string.Equals(title, target.Title, StringComparison.Ordinal))
                continue;
            return hWnd;
        }
        return null;
    }

    /// <summary>
    /// The same landing pass the IPC 'move' handler uses: project the new
    /// canvas rect onto the real window exactly once, reconcile suspended.
    /// </summary>
    private void Land(IntPtr hWnd)
    {
        _wm.SuspendReconcile = true;
        try { _wm.ApplyLayout(only: hWnd); }
        finally { _wm.SuspendReconcile = false; }
    }

    /// <summary>
    /// Which Working Space (1..5) the window's centre sits in, or 0 when the
    /// rect lies outside every zone. Zones honour runtime reassignment the
    /// same way <see cref="WorkspaceManager.Zone"/> does.
    /// </summary>
    private int ResolveZoneSlot(WorldRect world)
    {
        double cx = world.X + world.W / 2;
        double cy = world.Y + world.H / 2;
        for (int slot = 1; slot <= WorkingSpaces.SlotCount; slot++)
        {
            var (zx, zy, zw, zh) = _workspaces.Zone(slot);
            if (cx >= zx && cx < zx + zw && cy >= zy && cy < zy + zh)
                return slot;
        }
        return 0;
    }
}