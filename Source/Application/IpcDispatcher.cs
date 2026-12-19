using System;
using System.Globalization;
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
/// Wired commands: ping, state, pan, bookmark.get/set/jump, suspend, restore,
/// portal.add/portal.remove (the latter two only when a <see cref="PortalManager"/>
/// was supplied — without one they answer <see cref="IpcProtocol.NotImplemented"/>,
/// same as every other unwired command).
/// </summary>
internal sealed class IpcDispatcher
{
    public const int UiTimeoutMs = 2000;

    private readonly Canvas _canvas;
    private readonly WorkspaceManager _workspaces;
    private readonly WindowPositionStore _positions;
    private readonly SuspendService _suspend;
    private readonly PortalManager? _portals;
    private readonly SynchronizationContext? _uiContext;

    public IpcDispatcher(Canvas canvas, WorkspaceManager workspaces, WindowPositionStore positions,
        SuspendService suspend, PortalManager? portals = null)
    {
        _canvas = canvas;
        _workspaces = workspaces;
        _positions = positions;
        _suspend = suspend;
        _portals = portals;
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

    /// <summary>Slot arguments are the 1–9 bookmark keys, normalized to strings.</summary>
    private static bool TryGetSlotArg(IpcRequest request, out string key)
    {
        key = string.Empty;
        if (!TryGetIntArg(request, "slot", out int slot) || slot < 1 || slot > 9) return false;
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