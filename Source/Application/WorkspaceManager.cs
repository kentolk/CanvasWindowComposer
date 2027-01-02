using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Working Spaces: five predefined 5760x1080 zones (see <see cref="WorkingSpaces"/>).
///
/// - Shift+Alt+1-5 flies the camera (a very fast glide) so the zone fills/
///   centers the viewport; with EnableHoldToPeek on, holding the same combo
///   previews the zone and releasing flies back, a short tap still teleports.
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
    private readonly ClusterGroupStore? _groups;

    // Hold-to-peek (step 16). The gesture owns two timers: a slow poll that
    // watches the physical key state (WM_HOTKEY reports presses only) and a
    // fast frame tick that drives the preview / auto-return flights while the
    // reconcile is suspended.
    private const int PeekPollIntervalMs = 30;
    private const int PeekFrameIntervalMs = 16;
    private const uint PeekVkEscape = 0x1B;
    private const uint PeekVkKeyO = 0x4F;
    private const uint PeekVkDigit1 = 0x31;

    private readonly PeekController _peek = new();
    private readonly CameraAnimator _peekAnimator;
    private readonly System.Windows.Forms.Timer _peekPollTimer;
    private readonly System.Windows.Forms.Timer _peekFrameTimer;
    private double _peekTargetX, _peekTargetY, _peekTargetZoom;
    private uint _peekPollVk;
    private Action? _peekOnShortPress;
    // Reconcile state as it was BEFORE the gesture paused it — the peek's
    // exit paths restore this instead of blindly clearing, so a pause owned
    // by someone else (a drag, another flight) survives the peek.
    private bool _peekResumeReconcile;

    // Workspace teleport flight: Shift+Alt+1-5 used to snap the camera; the
    // user asked for a very fast glide instead. Same passive-animator plus
    // frame-timer pattern as the navigator's fly-to-window. 140ms with
    // EaseOutQuad: at 100ms the cubic front-load moved ~40% of a zone-span in
    // the first frame, which read as a jump rather than a glide.
    public const long TeleportFlightMs = 140;
    private const int TeleportFrameIntervalMs = 16;

    /// <summary>Peek flight length, zero under ReduceMotion — the animator snaps.</summary>
    private long MotionDurationMs => _config.ReduceMotion ? 0 : CameraAnimator.DefaultDurationMs;

    private readonly CameraAnimator _teleportAnimator;
    private readonly System.Windows.Forms.Timer _teleportFrameTimer;
    // Placeholder until the first flight starts; never read while idle.
    private CameraPoint _teleportDestination = new("Idle", 0, 0, 1);
    private bool _teleportResumeReconcile;

    /// <summary>Raised when a zone position changes, so the minimap redraws its borders.</summary>
    public event Action? ZonesChanged;

    /// <summary>
    /// Raised after a window (or its group) lands in zone <paramref name="slot"/>
    /// via <see cref="MoveWindowToWorkspace"/>, with the target slot. The
    /// minimap rebuilds its snapshot and widens its frame on this — a zone is
    /// far outside the neighborhood frame, so without the widening the new
    /// spot is clipped away and the jump is invisible on the map.
    /// </summary>
    public event Action<int>? WindowMovedToZone;

    public WorkspaceManager(
        Canvas canvas,
        WindowManager wm,
        IInputRouter input,
        IScreens screens,
        IAppConfig config,
        Func<IntPtr>? getForeground = null,
        WindowPositionStore? positions = null,
        Action<CameraPoint, CameraPoint>? moveDraggedWindow = null,
        ClusterGroupStore? groups = null,
        IClock? clock = null)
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
        _groups = groups;

        _input.WorkspaceTeleport += OnTeleport;
        _input.WorkspaceMoveWindow += OnMoveWindow;
        _input.WorkspaceReassign += OnReassign;
        _input.BookmarkJump += OnBookmarkJump;
        _input.BookmarkSave += OnBookmarkSave;
        _input.HomeToggle += OnHomeToggle;

        _peekAnimator = new CameraAnimator(_canvas);
        _peekPollTimer = new System.Windows.Forms.Timer { Interval = PeekPollIntervalMs };
        _peekPollTimer.Tick += OnPeekPollTick;
        _peekFrameTimer = new System.Windows.Forms.Timer { Interval = PeekFrameIntervalMs };
        _peekFrameTimer.Tick += OnPeekFrameTick;
        _peek.HoldThresholdReached += OnPeekThresholdReached;

        _teleportAnimator = new CameraAnimator(_canvas, clock);
        _teleportFrameTimer = new System.Windows.Forms.Timer { Interval = TeleportFrameIntervalMs };
        _teleportFrameTimer.Tick += OnTeleportFrameTick;
        // Intervention (wheel / pan / click) turns a live peek into a permanent
        // move; Esc restores the pre-hold camera. Both are guarded by the
        // controller's phase, so the subscriptions cost nothing when idle.
        _input.InputAvailable += OnPeekIntervention;
        _input.ButtonDown += OnPeekIntervention;
        _input.DragStarted += OnPeekIntervention;
        _input.EscPressed += OnPeekEscPressed;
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

    private void OnTeleport(int slot)
    {
        // Hold-to-peek rides on the space-move binding (step 16 rework): with
        // the flag on, a press arms the gesture - a tap teleports on release,
        // a hold previews the zone and the release flies back. The flag off
        // keeps the legacy instant teleport.
        // A press while a teleport flight is still gliding re-targets the
        // flight instead of arming a peek: two animators writing the camera
        // at once fight, and the landing of one clobbers the preview of the
        // other.
        if (_config.EnableHoldToPeek && !_peek.IsGestureActive &&
            !_teleportAnimator.IsAnimating && TryBeginSpacePeek(slot))
            return;
        Teleport(slot);
    }
    private void OnMoveWindow(int slot) => MoveFocusedWindow(slot);
    private void OnReassign(int slot) => Reassign(slot);
    private void OnBookmarkJump(int slot) => JumpToBookmark(slot);
    private void OnBookmarkSave(int slot) => SaveBookmark(slot);
    private void OnHomeToggle() => ToggleHome();

    /// <summary>
    /// Glide the camera so zone <paramref name="slot"/> is centered in the
    /// primary working area — a very fast flight (<see cref="TeleportFlightMs"/>),
    /// at the user's request; it used to snap. The current zoom is kept —
    /// teleporting used to zoom-fit the zone, which shrank every window on screen.
    /// </summary>
    public void Teleport(int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return;

        var (camX, camY) = ZoneCamera(slot);
        StartTeleportFlight(new CameraPoint("Workspace", camX, camY, _canvas.Zoom));
    }

    private void StartTeleportFlight(CameraPoint destination)
    {
        // Capture the pre-flight reconcile state only when starting from
        // idle: a retarget mid-flight must not record our own suspension as
        // the state to restore.
        if (!_teleportAnimator.IsAnimating)
            _teleportResumeReconcile = _wm.SuspendReconcile;

        _teleportDestination = destination;
        _wm.SuspendReconcile = true;
        var current = new CameraPoint("Current", _canvas.CamX, _canvas.CamY, _canvas.Zoom);
        _moveDraggedWindow?.Invoke(current, destination);

        if (_config.ReduceMotion)
        {
            // No flight to tick, so OnTeleportFrameTick's landing block never
            // runs — land here instead. Skipping this would leave reconcile
            // suspended after the teleport.
            LandTeleport();
            return;
        }

        _teleportAnimator.AnimateTo(destination.X, destination.Y, TeleportFlightMs, Easing.EaseOutQuad);
        _teleportFrameTimer.Start();
    }

    private void OnTeleportFrameTick(object? sender, EventArgs e)
    {
        if (!_teleportAnimator.IsAnimating)
        {
            // Stray tick (the timer stops one message late): nothing in flight.
            _teleportFrameTimer.Stop();
            return;
        }

        if (_teleportAnimator.Tick())
        {
            // Async + transient: hand the batch to the projection worker
            // rather than blocking the UI thread mid-flight (navigator pattern).
            _wm.Reproject(isAsync: true, isTransient: true);
            return;
        }

        _teleportFrameTimer.Stop();
        LandTeleport();
    }

    /// <summary>
    /// Land exactly on the destination. The zoom stays whatever the user
    /// has (a wheel during the flight wins); flipping the suspension back
    /// runs the catch-up reconcile.
    /// </summary>
    private void LandTeleport()
    {
        _canvas.SetView(_teleportDestination.X, _teleportDestination.Y, _canvas.Zoom);
        _wm.ApplyLayout();
        _canvas.Commit();
        _wm.SuspendReconcile = _teleportResumeReconcile;
    }

    /// <summary>Drive one teleport-flight frame by hand (headless tests).</summary>
    internal void AdvanceTeleportFlight() => OnTeleportFrameTick(null, EventArgs.Empty);

    /// <summary>
    /// Camera position that lands zone <paramref name="slot"/> in the primary
    /// view at the current zoom. Shared by the teleport and its hold-to-peek
    /// preview so both target exactly the same point.
    /// </summary>
    private (double X, double Y) ZoneCamera(int slot)
    {
        var zone = Zone(slot);
        var view = _screens.PrimaryWorkingArea;

        double zoom = _canvas.Zoom;
        // -1920: user's main monitor is the leftmost of three; landing the view
        // one monitor-width left of zone center puts it in the view's left corner.
        double camX = zone.X + zone.W / 2 - view.Width / (2 * zoom) - 1920;
        double camY = zone.Y + zone.H / 2 - view.Height / (2 * zoom);
        return (camX, camY);
    }

    public void SaveBookmark(int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return;
        _positions.SaveBookmark(slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
            $"Bookmark {slot}", _canvas.CamX, _canvas.CamY, _canvas.Zoom);
    }

    public void JumpToBookmark(int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return;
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

    /// <summary>
    /// Snap the camera to an explicit view (step 25 IPC 'camera.set') — the
    /// same dragged-window-aware landing as <see cref="JumpToPoint"/>.
    /// </summary>
    public void JumpToView(double x, double y, double zoom)
    {
        ApplyCameraJump(new CameraPoint("View", x, y, zoom), moveDraggedWindow: true);
    }

    /// <summary>
    /// Zoom the camera to an absolute level keeping the viewport centre fixed
    /// (step 25 IPC 'zoom'). Clamped to the overview's zoom range; a level
    /// within the camera's zoom epsilon is a no-op.
    /// </summary>
    public void ZoomToCenter(double zoom)
    {
        double clamped = Math.Clamp(zoom, OverviewCamera.ZoomMin, OverviewCamera.ZoomMax);
        if (Math.Abs(clamped - _canvas.Zoom) < OverviewCamera.ZoomEpsilon) return;

        var view = _screens.PrimaryWorkingArea;
        double centerX = _canvas.CamX + view.Width / (2 * _canvas.Zoom);
        double centerY = _canvas.CamY + view.Height / (2 * _canvas.Zoom);
        ApplyCameraJump(new CameraPoint("Zoom",
            centerX - view.Width / (2 * clamped),
            centerY - view.Height / (2 * clamped),
            clamped), moveDraggedWindow: true);
    }

    public void ToggleHome()
    {
        CameraPoint target = _positions.ToggleHome(_canvas.CamX, _canvas.CamY, _canvas.Zoom);
        ApplyCameraJump(target, moveDraggedWindow: true);
    }

    #region HOLD-TO-PEEK (step 16)

    /// <summary>
    /// Arm the hold-to-peek gesture on the space-move binding (Shift+Alt+1-5):
    /// hold past the threshold to preview where the zone teleport would land,
    /// release to fly back, a short tap falls through to the teleport itself.
    /// The preview never depends on saved state, so the gesture always works -
    /// the old Alt+1..9 bookmark peek died silently whenever no bookmark had
    /// been saved at the pressed slot.
    /// </summary>
    private bool TryBeginSpacePeek(int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return false;
        var (x, y) = ZoneCamera(slot);
        return BeginPeekGesture(x, y, _canvas.Zoom, PeekVkDigit1 + (uint)(slot - 1),
            () => Teleport(slot));
    }

    /// <summary>
    /// Start a hold-to-peek gesture aimed at a tracked window (step 16's
    /// search-overlay scenario): hold Ctrl+Alt+O to preview the window, release
    /// to fly back, a short tap does nothing. Called by the TrayApp when the
    /// global peek hotkey fires.
    /// </summary>
    public bool TryBeginWindowPeek(IntPtr hWnd)
    {
        if (!_config.EnableHoldToPeek) return false;
        if (hWnd == IntPtr.Zero) return false;
        if (_peek.IsGestureActive) return false;
        if (!_canvas.Windows.TryGetValue(hWnd, out var world)) return false;
        if (world.PinnedToScreen) return false;

        (double x, double y) = CanvasNavigation.CameraToCenterOn(_canvas, _screens, world);
        return BeginPeekGesture(x, y, _canvas.Zoom, PeekVkKeyO, onShortPress: null);
    }

    private bool BeginPeekGesture(double targetX, double targetY, double targetZoom,
        uint pollVk, Action? onShortPress)
    {
        _peek.HoldDelayMs = _config.PeekHoldDelayMs;
        if (!_peek.BeginHold(_canvas.CamX, _canvas.CamY, _canvas.Zoom, _getForeground()))
            return false;
        _peekResumeReconcile = _wm.SuspendReconcile;

        _peekTargetX = targetX;
        _peekTargetY = targetY;
        _peekTargetZoom = targetZoom;
        _peekPollVk = pollVk;
        _peekOnShortPress = onShortPress;
        _peekPollTimer.Start();
        return true;
    }

    private void OnPeekThresholdReached()
    {
        _wm.SuspendReconcile = true;
        // The animator only eases x/y, so the target zoom snaps up front — a
        // preview of a bookmark saved at a different zoom lands at its scale.
        _canvas.SetView(_canvas.CamX, _canvas.CamY, _peekTargetZoom);
        _peekAnimator.AnimateTo(_peekTargetX, _peekTargetY, MotionDurationMs);
        _peekFrameTimer.Start();
    }

    private void OnPeekPollTick(object? sender, EventArgs e)
    {
        if (!IsPeekKeyDown(_peekPollVk))
        {
            _peekPollTimer.Stop();
            if (_peek.Release())
                _peekOnShortPress?.Invoke();  // Short tap — the normal action.
            else
                StartPeekReturn();            // A peek was live — fly back.
            return;
        }

        // WM_HOTKEY gives no key-up, so Esc is watched physically too (the
        // EscPressed event only fires while the overview Esc hotkey lives).
        if (IsPeekKeyDown(PeekVkEscape))
        {
            RestorePeekCamera();
            return;
        }

        _peek.Tick();
    }

    private void OnPeekFrameTick(object? sender, EventArgs e)
    {
        if (_peekAnimator.Tick())
        {
            // Async + transient: hand the batch to the projection worker rather
            // than blocking the UI thread mid-animation (navigator pattern).
            _wm.Reproject(isAsync: true, isTransient: true);
            return;
        }

        _peekFrameTimer.Stop();
        // Arrival with the key released completes the auto-return; arrival
        // while the key is still held simply parks the camera on the preview.
        if (_peek.Phase == PeekPhase.Returning)
            FinishPeekReturn();
    }

    private void StartPeekReturn()
    {
        _peekAnimator.AnimateTo(_peek.SavedCameraX, _peek.SavedCameraY, MotionDurationMs);
        _peekFrameTimer.Start();
    }

    private void FinishPeekReturn()
    {
        LandPeekPreview();
        _wm.SuspendReconcile = _peekResumeReconcile;
        _peek.EndPeek();
        _peekOnShortPress = null;
    }

    private void OnPeekIntervention()
    {
        if (!_peek.IsGestureActive) return;

        // Intervention before the threshold: the gesture is still just an
        // armed press - nothing has been previewed, so the input is ignored
        // and the hold keeps running. Killing the gesture here used to drop
        // the short-press action too: a stray mouse move while tapping
        // Shift+Alt+N silently swallowed the teleport.
        if (_peek.Phase == PeekPhase.Holding)
            return;

        StopPeekMotion();

        // Wheel / pan / click during a peek: the preview becomes the
        // permanent camera position — nothing is restored.
        _canvas.Commit();
        _wm.SuspendReconcile = _peekResumeReconcile;
        _peek.CommitPeek();
        _peekOnShortPress = null;
    }

    private void OnPeekEscPressed()
    {
        if (_peek.IsGestureActive)
            RestorePeekCamera();
    }

    /// <summary>Guaranteed return to the pre-hold camera (Esc / Dispose).</summary>
    private void RestorePeekCamera()
    {
        // Idle guard: without it, disposing outside a gesture would snap the
        // camera to the previous gesture's stale snapshot.
        if (!_peek.IsGestureActive) return;
        StopPeekMotion();
        if (_peek.Phase != PeekPhase.Holding)
            LandPeekPreview();
        _wm.SuspendReconcile = _peekResumeReconcile;
        _peek.CancelPeek();
        _peekOnShortPress = null;
    }

    private static bool IsPeekKeyDown(uint vk) => KeyState.IsDown((int)vk);

    private void StopPeekMotion()
    {
        _peekPollTimer.Stop();
        _peekFrameTimer.Stop();
        _peekAnimator.Cancel();
    }

    /// <summary>
    /// Land on the saved view including its zoom — the preview may have
    /// snapped to the target's zoom on the way out.
    /// </summary>
    private void LandPeekPreview()
    {
        _canvas.SetView(_peek.SavedCameraX, _peek.SavedCameraY, _peek.SavedCameraZoom);
        _wm.ApplyLayout();
        _canvas.Commit();
    }

    #endregion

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
        IntPtr fg = _getForeground();
        if (fg == IntPtr.Zero) return;
        MoveWindowToWorkspace(fg, slot);
    }

    /// <summary>
    /// Moves one specific tracked window to the next free spot in zone
    /// <paramref name="slot"/>; a window that would spill past the zone's
    /// right edge lands on a new row below instead. The step-23 automation
    /// "move-workspace" action funnels through here; the workspace hotkeys use
    /// <see cref="MoveFocusedWindow"/>. Pinned windows and unknown handles
    /// are refused. A manually grouped window (step 11) drags its whole
    /// group along, preserving the mutual offsets.
    /// </summary>
    public bool MoveWindowToWorkspace(IntPtr hWnd, int slot)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount) return false;
        if (!_canvas.Windows.TryGetValue(hWnd, out var world)) return false;
        if (world.PinnedToScreen) return false;

        var zone = Zone(slot);

        // The next free slot in the row: past the right edge of every window
        // already in the zone, kept DefaultGapPx away. `bottom` tracks how far
        // down the zone's windows reach — the row wrap below builds on it.
        double x = zone.X;
        double bottom = zone.Y;
        foreach (var (other, r) in _canvas.Windows)
        {
            if (other == hWnd) continue;
            if (!IntersectsZone(r, zone)) continue;
            x = Math.Max(x, r.X + r.W + WindowPlacementSolver.DefaultGapPx);
            bottom = Math.Max(bottom, r.Y + r.H);
        }

        // The zone is finite: a rect that would spill past the zone's right
        // edge starts a new row below the zone's windows instead. One taller
        // than the zone cannot fit in any row, so it keeps the top-aligned
        // spot. `x > zone.X` skips the wrap when the zone is empty — there is
        // no occupied row to wrap around.
        (double X, double Y) SpotFor(double w, double h) =>
            h <= zone.H && x > zone.X && x + w > zone.X + zone.W
                ? (zone.X, bottom + WindowPlacementSolver.DefaultGapPx)
                : (x, zone.Y);

        // A manually grouped window drags its whole group into the zone
        // (step 11): the group's top-left lands on the computed spot, every
        // member keeps its mutual offset. Eligible members are canvas-tracked,
        // Normal-state and non-pinned — WorkspaceManager has no metadata, so
        // Fixed widgets are not filtered here.
        var group = _groups?.GroupOf(hWnd);
        if (group is not null && group.Members.Count >= 2)
        {
            var members = new List<IntPtr>();
            double left = double.MaxValue, top = double.MaxValue;
            double right = double.MinValue, groupBottom = double.MinValue;
            foreach (IntPtr member in group.Members)
            {
                if (member == hWnd)
                {
                    members.Add(member);
                    left = Math.Min(left, world.X);
                    top = Math.Min(top, world.Y);
                    right = Math.Max(right, world.X + world.W);
                    groupBottom = Math.Max(groupBottom, world.Y + world.H);
                    continue;
                }
                if (!_canvas.Windows.TryGetValue(member, out var rect)) continue;
                if (rect.State != WindowState.Normal || rect.PinnedToScreen) continue;
                members.Add(member);
                left = Math.Min(left, rect.X);
                top = Math.Min(top, rect.Y);
                right = Math.Max(right, rect.X + rect.W);
                groupBottom = Math.Max(groupBottom, rect.Y + rect.H);
            }

            if (members.Count >= 2)
            {
                var (gx, gy) = SpotFor(right - left, groupBottom - top);
                double dx = gx - left;
                double dy = gy - top;
                _wm.SuspendReconcile = true;
                try
                {
                    foreach (IntPtr member in members)
                    {
                        var r = _canvas.Windows[member];
                        _canvas.SetWindow(member, r.X + dx, r.Y + dy, r.W, r.H);
                    }
                }
                finally
                {
                    foreach (IntPtr member in members)
                        _wm.ApplyLayout(only: member);
                    _wm.SuspendReconcile = false;
                }
                WindowMovedToZone?.Invoke(slot);
                return true;
            }
        }

        var (px, py) = SpotFor(world.W, world.H);

        _wm.SuspendReconcile = true;
        try
        {
            _canvas.SetWindow(hWnd, px, py, world.W, world.H);
        }
        finally
        {
            _wm.ApplyLayout(only: hWnd);
            _wm.SuspendReconcile = false;
        }
        WindowMovedToZone?.Invoke(slot);
        return true;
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
        _input.InputAvailable -= OnPeekIntervention;
        _input.ButtonDown -= OnPeekIntervention;
        _input.DragStarted -= OnPeekIntervention;
        _input.EscPressed -= OnPeekEscPressed;

        // Guaranteed return: dispose must never leave the camera parked on a
        // peek preview.
        RestorePeekCamera();
        _peek.HoldThresholdReached -= OnPeekThresholdReached;
        _peekPollTimer.Stop();
        _peekPollTimer.Dispose();
        _peekFrameTimer.Stop();
        _peekFrameTimer.Dispose();

        // A flight interrupted by dispose still lands on its destination, so
        // the camera is never left half-way with the suspension in place.
        if (_teleportAnimator.IsAnimating)
        {
            _teleportAnimator.Cancel();
            _canvas.SetView(_teleportDestination.X, _teleportDestination.Y, _canvas.Zoom);
            _wm.ApplyLayout();
            _wm.SuspendReconcile = _teleportResumeReconcile;
        }
        _teleportFrameTimer.Stop();
        _teleportFrameTimer.Dispose();
    }
}