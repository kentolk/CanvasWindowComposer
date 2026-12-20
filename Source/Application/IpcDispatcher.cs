using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace CanvasDesktop;

/// <summary>
/// Executes IPC requests against the canvas workspace. Anything that touches
/// shared state is marshalled to the UI thread — the <see cref="SynchronizationContext"/>
/// captured at construction (Program installs the WinForms one before TrayApp),
/// same pattern as RawMouseInput — and the pipe thread waits up to
/// <see cref="UiTimeoutMs"/> for the result. A hung or already-torn-down UI
/// degrades to <see cref="IpcProtocol.UiUnavailable"/> instead of stalling the
/// connection or crashing the process. Without a captured context (tests,
/// headless runs) actions execute inline on the caller's thread.
///
/// Wired commands (step 25): the full protocol surface — ping, state, pan,
/// focus, move, resize, fit/fill/fullscreen, nudge, zoom, camera.set,
/// bookmark.get/set/jump/move, rules.reload, suspend, restore, portal.add/
/// portal.remove, screenshot — plus step 20's eco.status/eco.toggle. Every
/// command that needs a service answers <see cref="IpcProtocol.NotImplemented"/>
/// when that service was not supplied, so the headless test harnesses keep
/// deciding what is wired.
/// </summary>
internal sealed class IpcDispatcher
{
    public const int UiTimeoutMs = 2000;

    private readonly Canvas _canvas;
    private readonly WorkspaceManager _workspaces;
    private readonly WindowPositionStore _positions;
    private readonly SuspendService _suspend;
    private readonly PortalManager? _portals;
    private readonly WindowManager? _windows;
    private readonly CanvasNavigator? _navigator;
    private readonly IWindowApi? _api;
    private readonly ISnapshotCapture? _capture;
    private readonly IInputRouter? _input;
    private readonly Action<IntPtr>? _setForeground;
    private readonly string? _snapshotsDir;
    private readonly EcoQosService? _eco;
    private readonly SceneService? _scenes;
    private readonly AutomationService? _automation;
    private readonly SynchronizationContext? _uiContext;

    public IpcDispatcher(Canvas canvas, WorkspaceManager workspaces, WindowPositionStore positions,
        SuspendService suspend, PortalManager? portals = null,
        WindowManager? windows = null, CanvasNavigator? navigator = null, IWindowApi? api = null,
        ISnapshotCapture? capture = null, IInputRouter? input = null,
        Action<IntPtr>? setForeground = null, string? snapshotsDir = null,
        EcoQosService? eco = null, SceneService? scenes = null,
        AutomationService? automation = null)
    {
        _canvas = canvas;
        _workspaces = workspaces;
        _positions = positions;
        _suspend = suspend;
        _portals = portals;
        _windows = windows;
        _navigator = navigator;
        _api = api;
        _capture = capture;
        _input = input;
        _setForeground = setForeground;
        _snapshotsDir = snapshotsDir;
        _eco = eco;
        _scenes = scenes;
        _automation = automation;
        _uiContext = SynchronizationContext.Current;
    }

    public IpcResponse Handle(IpcRequest request)
    {
        switch (request.Command)
        {
            // A liveness probe: answer straight from the pipe thread, even when
            // the UI is busy — that is exactly when a client asks.
            case "ping":
                return IpcProtocol.Ok();

            case "state":
                return RunOnUi(GetState);

            case "pan":
                return Pan(request);

            case "bookmark.get":
                return BookmarkGet(request);

            case "bookmark.set":
                return BookmarkSet(request);

            case "bookmark.jump":
                return BookmarkJump(request);

            case "suspend":
                return SuspendFront();

            case "restore":
                return Restore(request);

            case "portal.add":
                return PortalAdd(request);

            case "portal.remove":
                return PortalRemove(request);

            case "focus":
                return Focus(request);

            case "move":
                return Move(request);

            case "resize":
                return Resize(request);

            case "fit":
                return LayoutToggle(request, fit: true);

            case "fill":
                return LayoutToggle(request, fit: false);

            // 'fullscreen' is retired (the pseudo-fullscreen feature was
            // removed); it stays on the wire as an alias of 'fit'.
            case "fullscreen":
                return LayoutToggle(request, fit: true);

            case "nudge":
                return Nudge(request);

            case "zoom":
                return Zoom(request);

            case "camera.set":
                return CameraSet(request);

            case "bookmark.move":
                return BookmarkMove(request);

            case "rules.reload":
                return RulesReload();

            case "screenshot":
                return Screenshot(request);

            // Step 20: EcoQoS status and toggle.
            case "eco.status":
                return EcoStatus();

            case "eco.toggle":
                return EcoToggle();

            // Step 22: workspace scenes.
            case "scene.save":
                return SceneSave(request);

            case "scene.load":
                return SceneLoad(request);

            case "scene.list":
                return SceneList();

            case "scene.delete":
                return SceneDelete(request);

            default:
                return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        }
    }

    private IpcResponse GetState()
    {
        JsonElement data = CloneElement(JsonSerializer.Serialize(new
        {
            camX = _canvas.CamX,
            camY = _canvas.CamY,
            zoom = _canvas.Zoom,
            windows = _canvas.Windows.Count,
        }));
        return IpcProtocol.Ok(data);
    }

    private IpcResponse Pan(IpcRequest request)
    {
        if (!TryGetIntArg(request, "dx", out int dx) || !TryGetIntArg(request, "dy", out int dy))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            // Pan + Commit, like the end of an edge-pan burst: the camera moves
            // and the real windows land exactly once, then reconcile is safe.
            _canvas.Pan(dx, dy);
            _canvas.Commit();
            return IpcProtocol.Ok();
        });
    }

    private IpcResponse BookmarkGet(IpcRequest request)
    {
        if (!TryGetSlotArg(request, out string key))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            CameraPoint? point = _positions.GetBookmark(key);
            return point is null
                ? IpcProtocol.Fail(IpcProtocol.NotFound)
                : IpcProtocol.Ok(ToJsonElement(point));
        });
    }

    private IpcResponse BookmarkSet(IpcRequest request)
    {
        if (!TryGetSlotArg(request, out string key))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);
        if (TryGetArg(request, "name", out JsonElement nameElement) &&
            (nameElement.ValueKind != JsonValueKind.String ||
             string.IsNullOrWhiteSpace(nameElement.GetString())))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);
        if (!IsAbsentOrNumber(request, "x") || !IsAbsentOrNumber(request, "y") ||
            !IsAbsentOrNumber(request, "zoom"))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            // Omitted coordinates mirror the in-app bookmark save: the current
            // camera position is what the user meant to bookmark.
            double x = GetDoubleArg(request, "x", _canvas.CamX);
            double y = GetDoubleArg(request, "y", _canvas.CamY);
            double zoom = GetDoubleArg(request, "zoom", _canvas.Zoom);
            string name = GetStringArg(request, "name") ?? "Bookmark " + int.Parse(key, CultureInfo.InvariantCulture);
            _positions.SaveBookmark(key, name, x, y, zoom);
            return IpcProtocol.Ok();
        });
    }

    private IpcResponse BookmarkJump(IpcRequest request)
    {
        if (!TryGetSlotArg(request, out string key))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            if (_positions.GetBookmark(key) is null)
                return IpcProtocol.Fail(IpcProtocol.NotFound);
            int slot = int.Parse(key, CultureInfo.InvariantCulture);
            _workspaces.JumpToBookmark(slot);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>'suspend': the front-most window when the canvas tracks it.</summary>
    private IpcResponse SuspendFront()
    {
        return RunOnUi(() =>
            _suspend.SuspendFrontWindow()
                ? IpcProtocol.Ok()
                : IpcProtocol.Fail(IpcProtocol.NotFound));
    }

    /// <summary>
    /// 'restore': with an int 'pid' argument, that one entry (not-found when
    /// no entry carries it); without, every entry. Data carries the number of
    /// processes actually relaunched.
    /// </summary>
    private IpcResponse Restore(IpcRequest request)
    {
        if (TryGetArg(request, "pid", out JsonElement pidElement))
        {
            if (pidElement.ValueKind != JsonValueKind.Number ||
                !pidElement.TryGetInt32(out int pid))
                return IpcProtocol.Fail(IpcProtocol.BadRequest);

            return RunOnUi(() =>
            {
                if (!_suspend.Exists(pid))
                    return IpcProtocol.Fail(IpcProtocol.NotFound);
                int restored = _suspend.Restore(pid);
                return IpcProtocol.Ok(CloneElement(JsonSerializer.Serialize(new { restored })));
            });
        }

        return RunOnUi(() =>
        {
            int restored = _suspend.RestoreAll();
            return IpcProtocol.Ok(CloneElement(JsonSerializer.Serialize(new { restored })));
        });
    }

    /// <summary>
    /// 'portal.add': opens a live DWM PiP portal for the given 'pid' (int,
    /// required) — the canvas-tracked window of that process with the highest
    /// Z-order, else its first manageable window. Idempotent: when a portal
    /// already mirrors the chosen window the answer is 'ok'; 'not_found'
    /// covers a pid with no usable window.
    /// </summary>
    private IpcResponse PortalAdd(IpcRequest request)
    {
        if (_portals is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryGetIntArg(request, "pid", out int pid) || pid <= 0)
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
            _portals.AddPortalForPid(pid)
                ? IpcProtocol.Ok()
                : IpcProtocol.Fail(IpcProtocol.NotFound));
    }

    /// <summary>
    /// 'portal.remove': with an int 'pid', removes every portal mirroring that
    /// process ('not_found' when none); without arguments, removes all portals.
    /// Data carries the number actually removed.
    /// </summary>
    private IpcResponse PortalRemove(IpcRequest request)
    {
        if (_portals is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);

        bool all = !TryGetArg(request, "pid", out JsonElement pidElement);
        int pid = 0;
        if (!all && (pidElement.ValueKind != JsonValueKind.Number ||
                     !pidElement.TryGetInt32(out pid) || pid <= 0))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            int removed = all ? _portals.RemoveAllPortals() : _portals.RemovePortalsForPid(pid);
            if (!all && removed == 0)
                return IpcProtocol.Fail(IpcProtocol.NotFound);
            return IpcProtocol.Ok(CloneElement(JsonSerializer.Serialize(new { removed })));
        });
    }

    // ==================== step 25: window, camera and config commands ====================

    /// <summary>
    /// 'focus': bring a window to the foreground. 'hwnd' targets that handle
    /// directly; 'pid' picks its best window (tracked with the highest
    /// Z-order, else its first manageable one). Resolution needs the window
    /// api for pids; the foreground call itself is injected so tests stay
    /// headless.
    /// </summary>
    private IpcResponse Focus(IpcRequest request)
    {
        if (_setForeground is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryResolveTargetShape(request, out string? shapeError))
            return IpcProtocol.Fail(shapeError!);

        return RunOnUi(() =>
        {
            if (!TryResolveTarget(request, trackedOnly: false, out IntPtr hWnd, out string? error))
                return IpcProtocol.Fail(error!);
            _setForeground!(hWnd);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'move': relocate a tracked window in world coordinates. Omitted
    /// coordinates keep the current value; the window lands through
    /// ApplyLayout(only:) like the in-app move gestures.
    /// </summary>
    private IpcResponse Move(IpcRequest request)
    {
        if (_windows is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryResolveTargetShape(request, out string? shapeError))
            return IpcProtocol.Fail(shapeError!);
        if (!IsAbsentOrNumber(request, "x") || !IsAbsentOrNumber(request, "y"))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            if (!TryResolveTarget(request, trackedOnly: true, out IntPtr hWnd, out string? error))
                return IpcProtocol.Fail(error!);
            var r = _canvas.Windows[hWnd];
            _canvas.SetWindow(hWnd, GetDoubleArg(request, "x", r.X), GetDoubleArg(request, "y", r.Y), r.W, r.H);
            LandWindowChange(hWnd);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'resize': resize a tracked window. Sizes are clamped to the canvas
    /// minimum (200x100); omitted dimensions keep the current value.
    /// </summary>
    private IpcResponse Resize(IpcRequest request)
    {
        if (_windows is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryResolveTargetShape(request, out string? shapeError))
            return IpcProtocol.Fail(shapeError!);
        if (!IsAbsentOrNumber(request, "w") || !IsAbsentOrNumber(request, "h"))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            if (!TryResolveTarget(request, trackedOnly: true, out IntPtr hWnd, out string? error))
                return IpcProtocol.Fail(error!);
            var r = _canvas.Windows[hWnd];
            _canvas.SetWindow(hWnd, r.X, r.Y,
                Math.Max(Canvas.MinWindowWidth, GetDoubleArg(request, "w", r.W)),
                Math.Max(Canvas.MinWindowHeight, GetDoubleArg(request, "h", r.H)));
            LandWindowChange(hWnd);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'fit' / 'fill' / 'fullscreen' (retired alias of 'fit'): the Alt+M and
    /// Shift+Alt+MMB toggle actions aimed at a window — repeating the command
    /// restores the prior rectangle, exactly like the gestures. Without a
    /// target the front-most eligible tracked window is used.
    /// </summary>
    private IpcResponse LayoutToggle(IpcRequest request, bool fit)
    {
        if (_navigator is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryResolveTargetShape(request, out string? shapeError))
            return IpcProtocol.Fail(shapeError!);

        return RunOnUi(() =>
        {
            if (!TryResolveTarget(request, trackedOnly: true,
                    out IntPtr hWnd, out string? error, requireTarget: false))
                return IpcProtocol.Fail(error!);
            if (fit) _navigator!.FitWindow(hWnd);
            else _navigator!.FillWindow(hWnd);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'nudge': shift a tracked window by the fixed 40px step in
    /// 'direction' ("left"/"right"/"up"/"down", case-insensitive). Without a
    /// target the front-most tracked window is nudged, like the hotkey.
    /// </summary>
    private IpcResponse Nudge(IpcRequest request)
    {
        if (_navigator is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryParseDirection(request, out NavDirection direction))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);
        if (!TryResolveTargetShape(request, out string? shapeError))
            return IpcProtocol.Fail(shapeError!);

        return RunOnUi(() =>
        {
            if (!TryResolveTarget(request, trackedOnly: true,
                    out IntPtr hWnd, out string? error, requireTarget: false))
                return IpcProtocol.Fail(error!);
            _navigator!.NudgeWindow(hWnd, direction);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'zoom': absolute zoom level ('level'), clamped to the canvas range and
    /// anchored so the viewport centre stays fixed.
    /// </summary>
    private IpcResponse Zoom(IpcRequest request)
    {
        if (!TryGetDoubleArg(request, "level", out double level))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            _workspaces.ZoomToCenter(level);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'camera.set': snap the camera to ('x', 'y', optional 'zoom' — defaults
    /// to the current level). Omitted coordinates are a bad request: unlike
    /// bookmark.set there is no sensible "keep" default for a camera move.
    /// </summary>
    private IpcResponse CameraSet(IpcRequest request)
    {
        if (!TryGetDoubleArg(request, "x", out double x) || !TryGetDoubleArg(request, "y", out double y))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);
        if (TryGetArg(request, "zoom", out JsonElement zoomElement) && zoomElement.ValueKind != JsonValueKind.Number)
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        double zoom = GetDoubleArg(request, "zoom", _canvas.Zoom);
        return RunOnUi(() =>
        {
            _workspaces.JumpToView(x, y, zoom);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'bookmark.move': relocate an EXISTING bookmark to new coordinates
    /// (omitted ones default to the current camera, like bookmark.set) while
    /// keeping its name. 'not_found' when the bookmark does not exist.
    /// </summary>
    private IpcResponse BookmarkMove(IpcRequest request)
    {
        if (!TryGetSlotArg(request, out string key))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);
        if (!IsAbsentOrNumber(request, "x") || !IsAbsentOrNumber(request, "y") ||
            !IsAbsentOrNumber(request, "zoom"))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            CameraPoint? existing = _positions.GetBookmark(key);
            if (existing is null)
                return IpcProtocol.Fail(IpcProtocol.NotFound);
            _positions.SaveBookmark(key, existing.Name,
                GetDoubleArg(request, "x", _canvas.CamX),
                GetDoubleArg(request, "y", _canvas.CamY),
                GetDoubleArg(request, "zoom", _canvas.Zoom));
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'rules.reload': re-read window_rules.json through the input router's
    /// store reload (the documented live hook) and, when the automation
    /// service is wired, automation_rules.json too (step 23).
    /// </summary>
    private IpcResponse RulesReload()
    {
        if (_input is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        return RunOnUi(() =>
        {
            _input!.ReloadWindowRules();
            _automation?.Reload();
            // BorderMode lands at window registration; re-apply it to the
            // windows already tracked (the same hook the file watcher uses).
            _windows?.RefreshBorderModes();
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'screenshot': capture a window's pixels with the session snapshot
    /// machinery and write them as a PNG next to the session snapshots.
    /// 'not_found' covers both an unresolvable target and a window PrintWindow
    /// refuses (minimized, protected, cloaked). Data carries the file path.
    /// </summary>
    private IpcResponse Screenshot(IpcRequest request)
    {
        if (_capture is null || _snapshotsDir is null)
            return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryResolveTargetShape(request, out string? shapeError))
            return IpcProtocol.Fail(shapeError!);

        return RunOnUi(() =>
        {
            if (!TryResolveTarget(request, trackedOnly: false, out IntPtr hWnd, out string? error))
                return IpcProtocol.Fail(error!);
            byte[]? bytes = _capture!.Capture(hWnd);
            if (bytes is null)
                return IpcProtocol.Fail(IpcProtocol.NotFound);

            Directory.CreateDirectory(_snapshotsDir);
            string path = Path.Combine(_snapshotsDir,
                "ipc-" + hWnd.ToInt64().ToString(CultureInfo.InvariantCulture) + "-" +
                DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".png");
            File.WriteAllBytes(path, bytes);
            return IpcProtocol.Ok(CloneElement(JsonSerializer.Serialize(new { path })));
        });
    }

    // ==================== EcoQoS (step 20) ====================

    /// <summary>
    /// 'eco.status': feature state plus the currently throttled processes.
    /// Read-only but still marshalled — the throttle bookkeeping lives on
    /// the UI thread's timer.
    /// </summary>
    private IpcResponse EcoStatus()
    {
        if (_eco is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        return RunOnUi(() =>
        {
            var throttled = new List<uint>(_eco.ThrottledPids);
            return IpcProtocol.Ok(CloneElement(JsonSerializer.Serialize(new
            {
                enabled = _eco.Enabled,
                delaySec = _eco.DelaySec,
                lowerPriority = _eco.LowerPriority,
                throttled,
            })));
        });
    }

    /// <summary>
    /// 'eco.toggle': flip EnableEcoQos (persisted through the config, the
    /// same path the tray and the launcher command use) and re-apply the
    /// service. 'data': the new 'enabled' value.
    /// </summary>
    private IpcResponse EcoToggle()
    {
        if (_eco is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        return RunOnUi(() =>
        {
            bool enabled = _eco.ToggleEnabled();
            return IpcProtocol.Ok(CloneElement(JsonSerializer.Serialize(new { enabled })));
        });
    }

    // ==================== workspace scenes (step 22) ====================

    /// <summary>
    /// 'scene.save': capture the current camera and window layout under
    /// 'name' and persist it. A scene with the same (case-folded) name is
    /// overwritten — saving twice keeps one, newest entry.
    /// </summary>
    private IpcResponse SceneSave(IpcRequest request)
    {
        if (_scenes is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryGetSceneNameArg(request, out string name))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
        {
            _scenes.Capture(name);
            return IpcProtocol.Ok();
        });
    }

    /// <summary>
    /// 'scene.load': replay a saved scene — launch list, soft-suspend list,
    /// window rects, camera. 'not_found' when no scene carries the name.
    /// </summary>
    private IpcResponse SceneLoad(IpcRequest request)
    {
        if (_scenes is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryGetSceneNameArg(request, out string name))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
            _scenes.Load(name)
                ? IpcProtocol.Ok()
                : IpcProtocol.Fail(IpcProtocol.NotFound));
    }

    /// <summary>
    /// 'scene.list': every saved scene as a summary row — name, camera and
    /// the sizes of the three lists. The rects themselves stay server-side.
    /// </summary>
    private IpcResponse SceneList()
    {
        if (_scenes is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        return RunOnUi(() =>
        {
            var rows = _scenes.Scenes.Select(scene => new
            {
                name = scene.Name,
                cameraX = scene.CameraX,
                cameraY = scene.CameraY,
                zoom = scene.Zoom,
                windows = scene.Windows?.Count ?? 0,
                launch = scene.LaunchExes?.Count ?? 0,
                suspend = scene.SuspendProcesses?.Count ?? 0,
            });
            return IpcProtocol.Ok(CloneElement(JsonSerializer.Serialize(rows)));
        });
    }

    /// <summary>'scene.delete': drop a saved scene. 'not_found' on a miss.</summary>
    private IpcResponse SceneDelete(IpcRequest request)
    {
        if (_scenes is null) return IpcProtocol.Fail(IpcProtocol.NotImplemented);
        if (!TryGetSceneNameArg(request, out string name))
            return IpcProtocol.Fail(IpcProtocol.BadRequest);

        return RunOnUi(() =>
            _scenes.Delete(name)
                ? IpcProtocol.Ok()
                : IpcProtocol.Fail(IpcProtocol.NotFound));
    }

    /// <summary>Scene names are non-blank strings; the store trims them.</summary>
    private static bool TryGetSceneNameArg(IpcRequest request, out string name)
    {
        string? value = GetStringArg(request, "name");
        name = value?.Trim() ?? string.Empty;
        return name.Length > 0;
    }

    // ==================== target resolution (step 25) ====================

    /// <summary>
    /// Shape validation shared by the target-taking commands: the request
    /// must carry a usable 'hwnd' (non-zero JSON number) or 'pid' (positive
    /// int). Runs on the pipe thread; the actual resolution touches canvas
    /// state and happens inside <see cref="RunOnUi"/>.
    /// </summary>
    private static bool TryResolveTargetShape(IpcRequest request, out string? error)
    {
        error = null;
        bool hasHwnd = TryGetArg(request, "hwnd", out JsonElement hwndElement);
        bool hasPid = TryGetArg(request, "pid", out JsonElement pidElement);

        if (!hasHwnd && !hasPid) return true; // target optional — the caller decides

        if (hasHwnd)
        {
            if (hwndElement.ValueKind != JsonValueKind.Number ||
                !hwndElement.TryGetInt64(out long handle) || handle == 0)
            {
                error = IpcProtocol.BadRequest;
                return false;
            }
            return true;
        }

        if (pidElement.ValueKind != JsonValueKind.Number ||
            !pidElement.TryGetInt32(out int pid) || pid <= 0)
        {
            error = IpcProtocol.BadRequest;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Resolve the request's window target. 'hwnd' is used as-is; 'pid'
    /// scans the manageable windows. With <paramref name="trackedOnly"/> the
    /// result must be a canvas-tracked, ordinary (not minimized), non-pinned
    /// window — the targets the layout actions may act on. Without a target
    /// argument and with <paramref name="requireTarget"/> false, the
    /// front-most eligible tracked window is the target.
    /// </summary>
    private bool TryResolveTarget(IpcRequest request, bool trackedOnly,
        out IntPtr hWnd, out string? error, bool requireTarget = true)
    {
        hWnd = IntPtr.Zero;
        error = null;

        if (TryGetArg(request, "hwnd", out JsonElement hwndElement))
        {
            hWnd = (IntPtr)hwndElement.GetInt64();
            if (trackedOnly && !IsEligibleTracked(hWnd))
            {
                error = IpcProtocol.NotFound;
                return false;
            }
            return true;
        }

        if (TryGetArg(request, "pid", out JsonElement pidElement))
        {
            int pid = pidElement.GetInt32();
            hWnd = trackedOnly ? ResolveTrackedForPid(pid) : ResolveWindowForPid(pid);
            if (hWnd == IntPtr.Zero)
            {
                error = IpcProtocol.NotFound;
                return false;
            }
            return true;
        }

        if (requireTarget)
        {
            error = IpcProtocol.BadRequest;
            return false;
        }

        hWnd = WindowLayoutActions.FrontMostTracked(_canvas);
        if (hWnd == IntPtr.Zero || !IsEligibleTracked(hWnd))
        {
            error = IpcProtocol.NotFound;
            return false;
        }
        return true;
    }

    /// <summary>A canvas-tracked window the layout actions may act on: ordinary, not pinned.</summary>
    private bool IsEligibleTracked(IntPtr hWnd) =>
        _canvas.Windows.TryGetValue(hWnd, out var r) &&
        r.State == WindowState.Normal && !r.PinnedToScreen;

    /// <summary>The tracked window of one process with the highest Z-order, or zero.</summary>
    private IntPtr ResolveTrackedForPid(int pid)
    {
        if (_api is null) return IntPtr.Zero;
        IntPtr best = IntPtr.Zero;
        long bestZ = long.MinValue;
        foreach (var (hWnd, r) in _canvas.Windows)
        {
            if (_api.GetWindowProcessId(hWnd) != (uint)pid) continue;
            if (!IsEligibleTracked(hWnd)) continue;
            if (r.ZOrder > bestZ) { bestZ = r.ZOrder; best = hWnd; }
        }
        return best;
    }

    /// <summary>
    /// The best window of one process for the non-tracked commands: its
    /// tracked window with the highest Z-order, else its first manageable
    /// window (the portal.add resolution shape).
    /// </summary>
    private IntPtr ResolveWindowForPid(int pid)
    {
        if (_api is null) return IntPtr.Zero;
        IntPtr bestTracked = IntPtr.Zero;
        long bestZ = long.MinValue;
        IntPtr firstManageable = IntPtr.Zero;
        uint ownPid = (uint)Environment.ProcessId;

        _api.EnumWindows(hWnd =>
        {
            if (!_api.IsManageable(hWnd, ownPid, allowMinimized: true)) return true;
            if (_api.GetWindowProcessId(hWnd) != (uint)pid) return true;
            if (_canvas.Windows.TryGetValue(hWnd, out var tracked))
            {
                if (tracked.ZOrder > bestZ) { bestZ = tracked.ZOrder; bestTracked = hWnd; }
            }
            else if (firstManageable == IntPtr.Zero)
            {
                firstManageable = hWnd;
            }
            return true;
        });

        return bestTracked != IntPtr.Zero ? bestTracked : firstManageable;
    }

    /// <summary>Push a single-window model change to the real window, reconcile suspended (the
    /// MoveFocusedWindow landing).</summary>
    private void LandWindowChange(IntPtr hWnd)
    {
        _windows!.SuspendReconcile = true;
        try { _windows.ApplyLayout(only: hWnd); }
        finally { _windows.SuspendReconcile = false; }
    }

    private static bool TryParseDirection(IpcRequest request, out NavDirection direction)
    {
        direction = NavDirection.Left;
        string? value = GetStringArg(request, "direction");
        if (string.IsNullOrWhiteSpace(value)) return false;
        switch (value.Trim().ToLowerInvariant())
        {
            case "left":  direction = NavDirection.Left;  return true;
            case "right": direction = NavDirection.Right; return true;
            case "up":    direction = NavDirection.Up;    return true;
            case "down":  direction = NavDirection.Down;  return true;
            default:      return false;
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> on the UI thread and waits for its
    /// response. Never throws: a post failure, a timeout, or a handler
    /// exception all surface as error responses.
    /// </summary>
    private IpcResponse RunOnUi(Func<IpcResponse> action)
    {
        if (_uiContext is null) return Execute(action);

        using var done = new ManualResetEventSlim(false);
        IpcResponse? response = null;
        try
        {
            _uiContext.Post(_ =>
            {
                try { response = Execute(action); }
                finally
                {
                    // The client may have timed out and disposed already.
                    try { done.Set(); } catch (ObjectDisposedException) { }
                }
            }, null);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            // The UI context's window was destroyed while the app shut down.
            return IpcProtocol.Fail(IpcProtocol.UiUnavailable);
        }

        if (!done.Wait(UiTimeoutMs) || response is null)
            return IpcProtocol.Fail(IpcProtocol.UiUnavailable);
        return response;
    }

    private static IpcResponse Execute(Func<IpcResponse> action)
    {
        try { return action(); }
        catch (Exception)
        {
            return IpcProtocol.Fail(IpcProtocol.InternalError);
        }
    }

    private static JsonElement ToJsonElement(CameraPoint point) =>
        CloneElement(JsonSerializer.Serialize(new { name = point.Name, x = point.X, y = point.Y, zoom = point.Zoom }));

    private static JsonElement CloneElement(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>Slot arguments are the 1–5 bookmark keys, normalized to strings.</summary>
    private static bool TryGetSlotArg(IpcRequest request, out string key)
    {
        key = string.Empty;
        if (!TryGetIntArg(request, "slot", out int slot) || slot < 1 || slot > WorkingSpaces.SlotCount) return false;
        key = slot.ToString(CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryGetIntArg(IpcRequest request, string name, out int value)
    {
        value = 0;
        // TryGetInt32/Double throw on a non-number kind instead of returning
        // false, so the kind is checked first.
        if (!TryGetArg(request, name, out JsonElement element)) return false;
        if (element.ValueKind != JsonValueKind.Number) return false;
        return element.TryGetInt32(out value);
    }

    private static bool TryGetDoubleArg(IpcRequest request, string name, out double value)
    {
        value = 0;
        if (!TryGetArg(request, name, out JsonElement element)) return false;
        if (element.ValueKind != JsonValueKind.Number) return false;
        return element.TryGetDouble(out value);
    }

    private static double GetDoubleArg(IpcRequest request, string name, double fallback) =>
        TryGetDoubleArg(request, name, out double value) ? value : fallback;

    private static string? GetStringArg(IpcRequest request, string name) =>
        TryGetArg(request, name, out JsonElement element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static bool TryGetArg(IpcRequest request, string name, out JsonElement element)
    {
        element = default;
        return request.Args is JsonElement args && args.ValueKind == JsonValueKind.Object &&
               args.TryGetProperty(name, out element);
    }

    /// <summary>True when the argument is absent (the caller uses its default) or a JSON number.</summary>
    private static bool IsAbsentOrNumber(IpcRequest request, string name) =>
        !TryGetArg(request, name, out JsonElement element) || element.ValueKind == JsonValueKind.Number;
}