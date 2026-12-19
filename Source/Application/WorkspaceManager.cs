using System;

namespace CanvasDesktop;

/// <summary>
/// Working Spaces: five predefined 5760x1080 zones (see <see cref="WorkingSpaces"/>).
///
/// - Shift+Alt+1-5 snaps the camera so the zone fills/centers the viewport.
/// - Ctrl+Alt+1-5 moves the focused window into the zone (move only — the
///   camera stays put).
/// - Shift+Ctrl+Alt+1-5 reassigns the zone to the current camera position,
///   persisted to config.ini.
/// </summary>
internal sealed class WorkspaceManager : IDisposable
{
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IInputRouter _input;
    private readonly IScreens _screens;
    private readonly IAppConfig _config;
    private readonly Func<IntPtr> _getForeground;
    private readonly WindowPositionStore _positions;
    private readonly Action<CameraPoint, CameraPoint>? _moveDraggedWindow;

    /// <summary>Raised when a zone position changes, so the minimap redraws its borders.</summary>
    public event Action? ZonesChanged;

    public WorkspaceManager(
        Canvas canvas,
        WindowManager wm,
        IInputRouter input,
        IScreens screens,
        IAppConfig config,
        Func<IntPtr>? getForeground = null,
        WindowPositionStore? positions = null,
        Action<CameraPoint, CameraPoint>? moveDraggedWindow = null)
    {
        _canvas = canvas;
        _wm = wm;
        _input = input;
        _screens = screens;
        _config = config;
        _getForeground = getForeground ?? (() => PInvoke.GetForegroundWindow());
        _positions = positions ?? new WindowPositionStore();
        _positions.Load();
        _moveDraggedWindow = moveDraggedWindow;

        _input.WorkspaceTeleport += OnTeleport;
        _input.WorkspaceMoveWindow += OnMoveWindow;
        _input.WorkspaceReassign += OnReassign;
        _input.BookmarkJump += OnBookmarkJump;
        _input.BookmarkSave += OnBookmarkSave;
        _input.HomeToggle += OnHomeToggle;
    }

    /// <summary>
    /// World rect of a zone: the persisted position when the user reassigned
    /// the slot, otherwise the default X-layout position.
    /// </summary>
    public (double X, double Y, double W, double H) Zone(int slot)
    {
        double dx, dy;
        var def = WorkingSpaces.DefaultPosition(slot);
        dx = def.X;
        dy = def.Y;
        if (_config.TryGetWorkspacePosition(slot, out double px, out double py))
        {
            dx = px;
            dy = py;
        }
        return (dx, dy, WorkingSpaces.ZoneW, WorkingSpaces.ZoneH);
    }

    private void OnTeleport(int slot) => Teleport(slot);
    private void OnMoveWindow(int slot) => MoveFocusedWindow(slot);
    private void OnReassign(int slot) => Reassign(slot);
    private void OnBookmarkJump(int slot) => JumpToBookmark(slot);
    private void OnBookmarkSave(int slot) => SaveBookmark(slot);
    private void OnHomeToggle() => ToggleHome();

    /// <summary>
    /// Pan the camera so zone <paramref name="slot"/> is centered in the
    /// primary working area. The current zoom is kept — teleporting used to
    /// zoom-fit the zone, which shrank every window on screen. Snap, not
    /// glide: the whole view changes at once, so an eased camera would only
    /// muddy it.
    /// </summary>
    public void Teleport(int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return;

        var zone = Zone(slot);
        var view = _screens.PrimaryWorkingArea;

        double zoom = _canvas.Zoom;
        // -1920: user's main monitor is the leftmost of three; landing the view
        // one monitor-width left of zone center puts it in the view's left corner.
        double camX = zone.X + zone.W / 2 - view.Width / (2 * zoom) - 1920;
        double camY = zone.Y + zone.H / 2 - view.Height / (2 * zoom);

        // ApplyLayout pushes position AND size, so the snap is immediate even
        // though the camera-changed reproject is throttled.
        ApplyCameraJump(new CameraPoint("Workspace", camX, camY, zoom), moveDraggedWindow: true);
    }

    public void SaveBookmark(int slot)
    {
        if (slot < 1 || slot > 9) return;
        _positions.SaveBookmark(slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"Bookmark {slot}", _canvas.CamX, _canvas.CamY, _canvas.Zoom);
    }

    public void JumpToBookmark(int slot)
    {
        if (slot < 1 || slot > 9) return;
        var target = _positions.GetBookmark(slot.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (target is not null)
            ApplyCameraJump(target, moveDraggedWindow: true);
    }

    /// <summary>
    /// Pan the camera to a saved canvas anchor (step 14 launcher item).
    /// Same snap path bookmarks use, including the dragged-window offset.
    /// </summary>
    public void JumpToPoint(string name, double x, double y)
    {
        ApplyCameraJump(new CameraPoint(name, x, y, _canvas.Zoom), moveDraggedWindow: true);
    }

    public void ToggleHome()
    {
        CameraPoint target = _positions.ToggleHome(_canvas.CamX, _canvas.CamY, _canvas.Zoom);
        ApplyCameraJump(target, moveDraggedWindow: true);
    }

    private void ApplyCameraJump(CameraPoint destination, bool moveDraggedWindow)
    {
        var current = new CameraPoint("Current", _canvas.CamX, _canvas.CamY, _canvas.Zoom);
        bool wasSuspendingReconcile = _wm.SuspendReconcile;
        _wm.SuspendReconcile = true;
        try
        {
            if (moveDraggedWindow)
                _moveDraggedWindow?.Invoke(current, destination);
            _canvas.SetView(destination.X, destination.Y, destination.Zoom);
            _wm.ApplyLayout();
        }
        finally
        {
            _wm.SuspendReconcile = wasSuspendingReconcile;
        }
    }

    /// <summary>
    /// Move the focused window into zone <paramref name="slot"/> — spread to
    /// the right of the windows already sitting in the zone (5px gap, zone top
    /// edge), or to the zone's origin when it is empty. The row keeps extending
    /// right past the zone edge when the zone fills up, so windows never stack
    /// on each other. Size unchanged; the camera does not move.
    /// </summary>
    public void MoveFocusedWindow(int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return;

        IntPtr fg = _getForeground();
        if (fg == IntPtr.Zero) return;
        if (!_canvas.Windows.TryGetValue(fg, out var world)) return;
        if (world.PinnedToScreen) return;

        var zone = Zone(slot);

        // The next free slot in the row: past the right edge of every window
        // already in the zone, kept DefaultGapPx away.
        double x = zone.X;
        foreach (var (hWnd, r) in _canvas.Windows)
        {
            if (hWnd == fg) continue;
            if (!IntersectsZone(r, zone)) continue;
            x = Math.Max(x, r.X + r.W + WindowPlacementSolver.DefaultGapPx);
        }

        _wm.SuspendReconcile = true;
        _canvas.SetWindow(fg, x, zone.Y, world.W, world.H);
        _wm.ApplyLayout(only: fg);
        _wm.SuspendReconcile = false;
    }

    private static bool IntersectsZone(WorldRect r, (double X, double Y, double W, double H) zone) =>
        r.X < zone.X + zone.W && zone.X < r.X + r.W &&
        r.Y < zone.Y + zone.H && zone.Y < r.Y + r.H;

    /// <summary>
    /// Reassign zone <paramref name="slot"/> to the current camera position
    /// and persist it. The zone keeps its 5760x1080 size.
    /// </summary>
    public void Reassign(int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return;

        _config.SetWorkspacePosition(slot, _canvas.CamX, _canvas.CamY);
        ZonesChanged?.Invoke();
    }

    public void Dispose()
    {
        _input.WorkspaceTeleport -= OnTeleport;
        _input.WorkspaceMoveWindow -= OnMoveWindow;
        _input.WorkspaceReassign -= OnReassign;
        _input.BookmarkJump -= OnBookmarkJump;
        _input.BookmarkSave -= OnBookmarkSave;
        _input.HomeToggle -= OnHomeToggle;
    }
}