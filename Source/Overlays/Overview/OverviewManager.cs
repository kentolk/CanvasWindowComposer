using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Coordinator for the overview: owns mode state, camera, inertia, and one
/// OverviewOverlay per physical monitor (each with its own Form + swap chain).
/// </summary>
internal sealed class OverviewManager : IDisposable, IOverviewController
{
    private readonly Canvas _mainCanvas;
    private readonly WindowManager _wm;
    private readonly IWindowApi _win32;
    private readonly IAppConfig _appConfig;
    private readonly IScreens _screens;
    private readonly IInputRouter _input;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly OverviewState _state = new();
    private readonly OverviewCamera _camera;

    public OverviewMode CurrentMode { get { return _state.CurrentMode; } }
    private OverviewModeConfig _cfg { get { return _state.CurrentConfig; } }

    public event Action<OverviewMode, OverviewMode>? BeforeModeChanged;
    public event Action<OverviewMode, OverviewMode>? AfterModeChanged;

    private const double ExtentsPaddingRatio = 0.1;
    private const double MouseWheelDeltaPerNotch = 120.0;
    // Wheel zoom interpolates faster than the 140ms default run: consecutive
    // notches retarget mid-flight, and a long tail made the zoom feel like it
    // lagged a spin of the wheel behind. 40ms keeps the run visible but lands
    // well inside the interval between two deliberate notches.
    private const long WheelZoomDurationMs = 40;

    // How often the UI thread checks that a fling-closed overview actually got
    // closed. Long enough to stay out of the render thread's way, short enough
    // that a missed frame tick isn't perceptible.
    private const int PanningWatchdogMs = 250;

    private static readonly string[] MyDockFinderProcessHints =
    {
        "mydockfinder",
        "mydock",
        "myfinder"
    };
    private static readonly string[] MyDockFinderExactProcessNames =
    {
        "dock_64",
        "dock"
    };

    private readonly InertiaTracker _inertia = new();

    // Safety net for the one state the overview can get stuck in. Releasing a
    // pan with velocity leaves the overview in Panning and hands the ONLY exit
    // to OnGridFrameTick — which runs on the grid render thread. If that thread
    // stalls, loses a wake-up, or its form handle goes away, Panning never ends:
    // the overlay stays up and the WH_MOUSE_LL middle-click block stays
    // installed. The next click is then swallowed by OnMouseButtonDown closing
    // the overview instead of reaching the window under the cursor, so focusing
    // a window takes two clicks. Armed only while inertia is gliding.
    private readonly Timer _panningWatchdog;

    private readonly object _inertiaQueueLock = new();
    private int _pendingInertiaDx, _pendingInertiaDy;
    private bool _inertiaPanQueued;

    // Per-monitor passes
    private readonly List<OverviewOverlay> _passes = new();

    // The form the grid render thread marshals inertia callbacks through.
    // Published by the UI thread whenever _passes is (re)built. The render
    // thread must read this instead of indexing _passes: OnDisplaySettingsChanged
    // clears and rebuilds that list, and an IndexOutOfRange / ObjectDisposed
    // thrown on a render thread takes the process down.
    private volatile OverviewOverlay? _inertiaTarget;

    // MMCSS registration for the UI thread while the overview is open —
    // keeps WM_PAINT / mouse-message dispatch on near-realtime scheduling.
    // Released on Hide.
    private IntPtr _mmcssHandle;

    /// <summary>HWNDs of all monitor forms (for IInputRouter.SetExtraPanSurfaces).</summary>
    public IReadOnlyList<IntPtr> MonitorHandles
    {
        get
        {
            var list = new List<IntPtr>(_passes.Count);
            foreach (var p in _passes) list.Add(p.Handle);
            return list;
        }
    }

    // Shared ordered list of canvas windows shown in the overview
    // (arrow navigation, hit testing). Refreshed on Show.
    private readonly OverviewWindowList _windows;

    // All DWM thumbnail state (desktop + taskbars + per-window). Owned here
    // so it can reference _passes; OverviewManager only drives lifecycle.
    private readonly OverviewThumbnails _thumbnails;

    private readonly OverviewInputs _inputs;

    // Suspended-window ghost cards (step 7.3) and overlay markers (step 8.1).
    // The timer drives both while the overview is zoomed: session entries and
    // bookmarks change without any manager-side event (relaunch consumption
    // after a restore click, an external IPC suspend, a re-key, a hotkey or
    // IPC bookmark write), so a cheap poll is the honest way to notice.
    private readonly SuspendService? _suspend;
    private readonly OverviewGhostList _ghosts = new();
    private readonly GhostCardComposer _ghostCards = new();
    private readonly WindowPositionStore? _positions;
    private readonly AudioHighlightService? _audio;
    private readonly Timer _refreshTimer;
    private string? _ghostSignature;
    // Keyboard focus on a ghost card (-1 = none): arrows cycle the live
    // windows first, then the ghosts; Enter relaunches the focused one.
    private int _ghostSel = -1;
    private const int GhostRefreshIntervalMs = 500;

    // Pan/drag state (virtual-screen coords)
    private bool _panning;
    private int _panStartVx, _panStartVy;
    // A window press stays a pending click for DragArmDelayMs before it may
    // become a drag: a quick click selects the window and closes the
    // overview, a hold-then-move drags it. Kept short (user request: the
    // delay between press and drag must feel almost instant).
    private const int DragArmDelayMs = 50;
    private bool _dragPending;
    private long _dragPendingTick;
    private IntPtr _pendingHwnd;
    private bool _draggingWindow;
    private int _dragIndex = -1;
    private int _dragStartVx, _dragStartVy;
    // Where the press began: _dragStart* is clobbered by every incremental
    // move (the drag translates by deltas), so the stationary-click slop
    // test must compare the release against THIS, not the last move.
    private int _pressStartVx, _pressStartVy;
    private readonly HashSet<IntPtr> _dragClusterHwnds = new();
    private bool _draggingCluster;

    // Smooth cursor-anchored zoom (step 8.3): the wheel retargets the anchor
    // animation, the timer applies the frames.
    private readonly ZoomAnimationAnchor _zoomAnchor;
    // Accumulated target of a wheel-zoom burst. Consecutive notches stack on
    // this instead of restarting from the mid-flight zoom, so a fast spin
    // covers the full range in the notches actually scrolled. Null whenever
    // the running zoom was started by anything but the wheel.
    private double? _zoomWheelTarget;
    private readonly Timer _zoomAnimTimer;
    private const int ZoomAnimTickMs = 16;
    private const int ClickSlopPx = 4;

    // Hold-and-dive (step 15): a long Alt+Q dives the camera into the target
    // under the cursor. The FSM is pure; WM_HOTKEY gives no key-up, so this
    // timer polls the physical key state — the same pattern the MRU switcher
    // and the edge trigger use.
    private readonly HoldDiveController _holdDive;
    private readonly Timer _holdDiveTimer;
    private const int HoldDivePollMs = 30;
    private const int HoldDiveVkQ = 0x51;
    // VK_MENU is the Alt key; 0x10 is VK_SHIFT. With the wrong constant the
    // poll read Shift as "Alt still held", so every hold-and-dive gesture was
    // cancelled on the first 30ms tick and the camera churned.
    private const int HoldDiveVkMenu = 0x12;
    private const int HoldDiveKeyStateDownBit = 0x8000;
    private const double HoldDiveBookmarkRadiusPx = 24;

    // Entry zoom-out: a full zoom-out flight of ~0.5s, extended by 0.25s for
    // every working space beyond the first (halved from 1s/0.5s at the user's
    // request — the original flight read as sluggish).
    private const long EntryZoomOutBaseMs = 500;
    private const long EntryZoomOutPerSpaceMs = 250;
    private OverviewMode _holdDiveModeAtPress;
    private double _holdDiveCamX, _holdDiveCamY, _holdDiveZoom;
    // Set when a committed dive starts its flight: the overview closes itself
    // when the zoom run lands, handing the desktop back at the target camera.
    private bool _closeAfterDiveZoom;

    // RMB hold-to-resize state (virtual-screen coords). Top-left anchored: only
    // W/H change. _resizeTargetHwnd lets a destroyed target cancel the gesture,
    // and survives list rebuilds so the index can be re-resolved after a Refresh.
    private bool _resizing;
    private int _resizeIndex = -1;
    private IntPtr _resizeTargetHwnd = IntPtr.Zero;
    private int _resizeStartVx, _resizeStartVy;
    private double _resizeStartW, _resizeStartH;
    private Dictionary<IntPtr, WindowRect> _resizeClusterRects = new();

    public OverviewManager(Canvas mainCanvas, WindowManager wm, IWindowApi win32, IInputRouter input, IAppConfig appConfig, IScreens? screens = null, TrackedWindowMetadata? metadata = null, SuspendService? suspend = null, WindowPositionStore? positions = null, AudioHighlightService? audio = null, Func<IntPtr, bool>? hiddenStackMember = null)
    {
        _mainCanvas = mainCanvas;
        _wm = wm;
        _win32 = win32;
        _appConfig = appConfig;
        _metadata = metadata;
        _suspend = suspend;
        _positions = positions;
        _audio = audio;
        _input = input;
        _screens = screens ?? WinFormsScreens.Instance;
        _camera = new OverviewCamera(_screens);
        _windows = new OverviewWindowList(mainCanvas, win32, metadata, hiddenStackMember);
        _thumbnails = new OverviewThumbnails(_passes, _windows, _camera, _state, _win32, _screens);

        _panningWatchdog = new Timer { Interval = PanningWatchdogMs };
        _panningWatchdog.Tick += OnPanningWatchdogTick;

        _refreshTimer = new Timer { Interval = GhostRefreshIntervalMs };
        _refreshTimer.Tick += (_, _) => { MaybeRefreshGhosts(); SyncMarkerProjection(); };

        _zoomAnchor = new ZoomAnimationAnchor();
        _zoomAnimTimer = new Timer { Interval = ZoomAnimTickMs };
        _zoomAnimTimer.Tick += OnZoomAnimTick;

        _holdDive = new HoldDiveController();
        _holdDive.HoldThresholdReached += OnHoldDiveThreshold;
        _holdDive.TapReleased += OnHoldDiveTap;
        _holdDive.DiveCommitted += OnHoldDiveCommitted;
        _holdDive.DiveCancelled += OnHoldDiveCancelled;
        _holdDiveTimer = new Timer { Interval = HoldDivePollMs };
        _holdDiveTimer.Tick += OnHoldDivePoll;

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;


        // ShowScreenFixedWindowsDuringPan is read per-use, so a config edit
        // already affects the next overview open — but not one that is open
        // right now. Re-apply on change so editing config.ini matches the tray
        // toggle, which calls RefreshConfig directly.
        appConfig.Changed += OnConfigChanged;

        _inputs = new OverviewInputs(this, input, mainCanvas);

        // F15 closes the overview-targeted window; Canvas.WindowRemoved keeps the
        // overview list / thumbnails in sync when a tracked window dies mid-zoom
        // (and cancels an in-flight resize whose target was destroyed).
        _input.CloseWindowHotkey += OnCloseWindowHotkey;
        _input.AltTabStarted += OnHoldDiveAltTab;
        _mainCanvas.WindowRemoved += OnCanvasWindowRemoved;
        _mainCanvas.SnapVisualsChanged += UpdateSnapVisuals;
        if (audio != null) audio.HighlightChanged += OnAudioHighlightChanged;
    }

    private void OnConfigChanged()
    {
        RefreshConfig();
    }

    public void RefreshConfig()

    {
        if (CurrentMode != OverviewMode.Hidden)
            ApplyConfig();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Monitor topology changed — rebuild passes to match. If overview is
        // open, close it, rebuild, reopen in the previous mode.
        OverviewMode prev = CurrentMode;
        bool wasVisible = prev != OverviewMode.Hidden;

        if (wasVisible)
            TransitionTo(OverviewMode.Hidden, syncCameraOnClose: false);

        _inertiaTarget = null;
        foreach (var p in _passes)
        {
            p.Close();
            p.Dispose();
        }
        _passes.Clear();

        // Shell HWNDs may have moved (Progman / WorkerW are recreated on some
        // display changes; secondary taskbars come and go with monitors).
        _thumbnails.InvalidateShellCache();

        // Fresh passes mean fresh (empty) card atlases — force a full re-push.
        _ghostSignature = null;

        EnsurePasses();
        WarmupPasses();

        if (wasVisible)
            TransitionTo(prev);
    }

    /// <summary>Pre-initialize D3D11 and grid threads on every monitor.</summary>
    public void Warmup()
    {
        EnsurePasses();
        WarmupPasses();
    }

    /// <summary>Initialize D3D11 per pass and push screen layout to the grid shader.</summary>
    private void WarmupPasses()
    {
        var monitors = new System.Drawing.Rectangle[_passes.Count];
        for (int i = 0; i < _passes.Count; i++)
        {
            var b = _passes[i].Screen.Bounds;
            monitors[i] = new System.Drawing.Rectangle(b.X, b.Y, b.Width, b.Height);
        }

        var zones = WorkingSpaces.CurrentZones(_appConfig);
        foreach (var p in _passes)
        {
            p.Warmup();
            p.Grid?.SetScreenLayout(p.OriginX, p.OriginY, p.Screen.Primary, monitors);
            p.Grid?.SetZones(zones);
        }
        UpdateSnapVisuals();
    }

    private void EnsurePasses()
    {
        if (_passes.Count > 0) return;
        foreach (var screen in Screen.AllScreens)
        {
            var pass = new OverviewOverlay(screen);
            pass.OnKey = HandleKeyDown;
            pass.OnMouseButtonDown = HandleMouseDown;
            pass.OnMouseMoved = HandleMouseMove;
            pass.OnMouseButtonUp = HandleMouseUp;
            pass.OnWheel = HandleMouseWheel;
            pass.OnMouseDoubleClicked = HandleDoubleClick;
            _passes.Add(pass);
        }
        _inertiaTarget = _passes.Count > 0 ? _passes[0] : null;
    }


    public void RecordPanDelta(int dx, int dy)
    {
        // A live drag, not a glide — the user still owns the gesture.
        _panningWatchdog.Enabled = false;
        _inertia.RecordDelta(dx, dy);
    }


    public void ReleaseInertia()
    {
        if (!_inertia.Release())
        {
            if (CurrentMode != OverviewMode.Hidden)
                TransitionTo(OverviewMode.Hidden);
            return;
        }

        // Inertia took over. OnGridFrameTick normally closes the overview when
        // the glide stops; arm the watchdog so a render thread that never
        // reports back can't strand us in Panning.
        if (CurrentMode == OverviewMode.Panning)
            _panningWatchdog.Enabled = true;
    }

    private void OnPanningWatchdogTick(object? sender, EventArgs e)
    {
        if (CurrentMode != OverviewMode.Panning)
        {
            _panningWatchdog.Enabled = false;
            return;
        }
        if (_inertia.IsActive) return; // still gliding — let the frame tick finish

        // Inertia is done but nothing closed us. Close from the UI thread.
        _panningWatchdog.Enabled = false;
        TransitionTo(OverviewMode.Hidden);
    }


    public void CancelInertia()
    {
        _panningWatchdog.Enabled = false;
        _inertia.Cancel();

        lock (_inertiaQueueLock)
        {
            _pendingInertiaDx = 0;
            _pendingInertiaDy = 0;
        }
    }

    /// <summary>Called on a grid render thread after Present. Drives inertia.</summary>
    private void OnGridFrameTick()
    {
        var (dx, dy, stopped) = _inertia.Tick();

        // Snapshot once: the UI thread can null or replace this at any point.
        OverviewOverlay? target = _inertiaTarget;
        if (target == null || !target.IsHandleCreated) return;

        if (stopped)
        {
            PostToUi(target, () => { if (CurrentMode != OverviewMode.Hidden) TransitionTo(OverviewMode.Hidden); });
            return;
        }

        if (dx != 0 || dy != 0)
        {
            bool queue;
            lock (_inertiaQueueLock)
            {
                _pendingInertiaDx += dx;
                _pendingInertiaDy += dy;
                queue = !_inertiaPanQueued;
                if (queue) _inertiaPanQueued = true;
            }

            if (queue)
            {
                PostToUi(target, () =>
                {
                    int cdx, cdy;
                    lock (_inertiaQueueLock)
                    {
                        cdx = _pendingInertiaDx;
                        cdy = _pendingInertiaDy;
                        _pendingInertiaDx = 0;
                        _pendingInertiaDy = 0;
                        _inertiaPanQueued = false;
                    }
                    if (!_inertia.IsActive || (cdx == 0 && cdy == 0)) return;
                    _mainCanvas.Pan(cdx, cdy);
                });
            }
        }
    }

    /// <summary>
    /// Marshal <paramref name="action"/> onto the UI thread via <paramref name="target"/>.
    /// Called from the grid render thread, where the form's handle can be
    /// destroyed between the IsHandleCreated check and the post — swallow that
    /// race rather than letting it terminate the process.
    /// </summary>
    private static void PostToUi(OverviewOverlay target, Action action)
    {
        try
        {
            target.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
            // Handle destroyed while the overview was tearing down.
            // ObjectDisposedException derives from this, so it is covered too.
        }
    }

    /// <summary>Sync overview camera to the main canvas and update visuals on all passes.</summary>

    public void SyncCamera()
    {
        if (CurrentMode == OverviewMode.Hidden) return;
        _camera.SyncFrom(_mainCanvas);

        foreach (var p in _passes)
            p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);
        SyncMarkerProjection();
        _thumbnails.Reconcile();
    }

    /// <summary>Single entry point for every mode change.</summary>
    public void TransitionTo(OverviewMode target, bool syncCameraOnClose = true)
    {
        CancelInertia();

        OverviewMode from = CurrentMode;
        if (!_state.SetMode(target)) return;

        BeforeModeChanged?.Invoke(from, target);

        if (target == OverviewMode.Hidden)
            HideInternal(syncCamera: syncCameraOnClose && from != OverviewMode.Hidden);
        else if (from == OverviewMode.Hidden)
            ShowInternal();
        else
            ApplyConfig();

        AfterModeChanged?.Invoke(from, target);
    }

    private void ShowInternal()
    {
        EnsurePasses();
        WarmupPasses();

        if (_mmcssHandle == IntPtr.Zero)
            _mmcssHandle = Mmcss.Begin("Window Manager");

        _camera.SyncFrom(_mainCanvas);

        _wm.SuspendGreedyDraw = true;
        _wm.SuspendReconcile = true;
        _wm.UnclipAll();

        _thumbnails.Show();

        ApplyConfig();

        foreach (var p in _passes)
        {
            p.Show();
        }
        if (_passes.Count > 0) _passes[0].Activate();
        if (ShouldShowScreenFixedWindowsDuringPan)
            RaiseMyDockFinderWindowsAboveOverview();

        // Attach frame tick to the first pass's grid (drives inertia)
        if (_passes.Count > 0 && _passes[0].Grid != null)
            _passes[0].Grid!.OnFrameTick = OnGridFrameTick;

        foreach (var p in _passes)
            p.Grid?.Start(_camera.X, _camera.Y, _camera.Zoom);

        // The entry flight belongs to the Zooming overview only. A pan drag
        // opens the invisible Panning surface, whose camera must stay glued
        // to the main canvas: an unseen fit-all run there would be written
        // back on close and fling the desktop view away.
        if (CurrentMode == OverviewMode.Zooming)
            StartEntryZoomOut();
    }

    private void HideInternal(bool syncCamera)
    {
        _panningWatchdog.Enabled = false;

        // An overview that closes mid-gesture must not leave it armed: Esc or a
        // focus-driven hide during an RMB resize / window drag would otherwise
        // strand the state and let the next move mutate a window.
        CancelResize();
        _draggingWindow = false;
        _dragIndex = -1;
        _dragPending = false;
        _pendingHwnd = IntPtr.Zero;
        _draggingCluster = false;
        _dragClusterHwnds.Clear();
        _panning = false;
        _zoomAnimTimer.Stop();
        _zoomAnchor.Cancel();
        _zoomWheelTarget = null;
        _closeAfterDiveZoom = false;
        _mainCanvas.SetSnapVisuals(Array.Empty<SnapGuide>(), Array.Empty<WorldRect>());

        foreach (var p in _passes)
        {
            if (p.Grid != null) p.Grid.OnFrameTick = null;
            p.Grid?.Stop();
        }

        if (syncCamera)
        {
            var (vx, vy) = _camera.ViewportCamera;
            _mainCanvas.SetCamera(vx, vy);
        }

        _wm.SuspendGreedyDraw = false;
        _wm.ReclipAll();
        _mainCanvas.Commit();
        _wm.SuspendReconcile = false;
        _wm.SuspendProjection = false;

        _thumbnails.Hide();
        foreach (var p in _passes)
            p.Hide();
        _windows.Clear();

        _refreshTimer.Stop();
        ClearGhostVisuals();
        ClearMarkerVisuals();

        if (_mmcssHandle != IntPtr.Zero)
        {
            Mmcss.Revert(_mmcssHandle);
            _mmcssHandle = IntPtr.Zero;
        }
    }

    private void ApplyConfig()
    {
        _windows.Refresh(includeScreenFixedWindows: ShouldShowScreenFixedWindowsDuringPan);

        // WS_EX_LAYERED is added in Panning and removed in Zooming. Panning
        // is where background-throttle freezes were seen after losing
        // foreground (click lands on an underlying window on drag release);
        // layered compositing seems to keep DWM driving the overlay. Zooming
        // holds foreground itself so it doesn't need the layered cost.
        bool wantLayered = (CurrentMode == OverviewMode.Panning);
        bool wantNoActivate = (CurrentMode == OverviewMode.Panning);
        foreach (var p in _passes)
        {
            if (p.Grid != null) p.Grid.DrawGrid = _cfg.GridVisible;
            p.SetModeStyle(wantLayered, wantNoActivate);
            p.SetClickThrough(!_cfg.InputEnabled);
        }
        _thumbnails.Reconcile();
        SyncMarkerProjection();
        if (ShouldShowScreenFixedWindowsDuringPan && AnyPassVisible())
            RaiseMyDockFinderWindowsAboveOverview();
        else if (CurrentMode == OverviewMode.Zooming && AnyPassVisible())
            RaiseOverviewPassesAboveTopmostWindows();

        // During Zooming, real-window positions don't need to track the camera
        // (click-through is off — clicks land on the overview form, not real
        // windows). Suppressing projection eliminates the worker-job wait at
        // close-time ReprojectSync.
        _wm.SuspendProjection = (CurrentMode == OverviewMode.Zooming);

        // Ghost cards are interactive in Zooming only: Panning is click-through
        // and grid-free, so there is nothing to click and nothing to draw on.
        // The refresh timer (ghost poll + marker re-projection) runs in Zooming
        // only too — Panning re-projects markers on every camera move anyway.
        if (CurrentMode == OverviewMode.Zooming)
        {
            _refreshTimer.Start();
            MaybeRefreshGhosts();
        }
        else
        {
            _refreshTimer.Stop();
            ClearGhostVisuals();
        }
    }

    private bool AnyPassVisible()
    {
        foreach (var p in _passes)
        {
            if (p.Visible) return true;
        }
        return false;
    }

    private bool ShouldShowScreenFixedWindowsDuringPan
    {
        get { return CurrentMode == OverviewMode.Panning && _appConfig.ShowScreenFixedWindowsDuringPan; }
    }

    private void RaiseOverviewPassesAboveTopmostWindows()
    {
        HWND topMost = (HWND)new IntPtr(-1);
        var flags =
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
            SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
            SET_WINDOW_POS_FLAGS.SWP_NOSENDCHANGING;

        foreach (var p in _passes)
        {
            if (p.IsHandleCreated)
                PInvoke.SetWindowPos((HWND)p.Handle, topMost, 0, 0, 0, 0, flags);
        }
    }

    private void RaiseMyDockFinderWindowsAboveOverview()
    {
        var windows = new List<IntPtr>();
        uint ownPid = (uint)Environment.ProcessId;

        _win32.EnumWindows(hWnd =>
        {
            if (IsMyDockFinderWindow(hWnd, ownPid))
                windows.Add(hWnd);
            return true;
        });

        HWND topMost = (HWND)new IntPtr(-1);
        var flags =
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE |
            SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
            SET_WINDOW_POS_FLAGS.SWP_NOSENDCHANGING;

        // EnumWindows is topmost-first; raising bottom-to-top preserves the
        // dock/finder order while still putting the group above the overlay.
        for (int i = windows.Count - 1; i >= 0; i--)
        {
            PInvoke.SetWindowPos((HWND)windows[i], topMost, 0, 0, 0, 0, flags);
        }
    }

    private bool IsMyDockFinderWindow(IntPtr hWnd, uint ownPid)
    {
        if (!_win32.IsWindowVisible(hWnd))
            return false;

        uint pid = _win32.GetWindowProcessId(hWnd);
        if (pid == 0 || pid == ownPid)
            return false;

        if (!IsMyDockFinderProcess(pid))
            return false;

        int style = _win32.GetWindowStyle(hWnd);
        if ((style & (int)WINDOW_STYLE.WS_MINIMIZE) != 0)
            return false;

        var (_, _, w, h) = _win32.GetWindowRect(hWnd);
        return w > 0 && h > 0;
    }

    private bool IsMyDockFinderProcess(uint pid)
    {
        var (name, exe) = _win32.GetProcessInfo(pid);
        return IsMyDockFinderProcessName(name) || IsMyDockFinderProcessName(exe);
    }

    private static bool IsMyDockFinderProcessName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string normalized = value.Trim();
        if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[..^4];

        foreach (string name in MyDockFinderExactProcessNames)
        {
            if (string.Equals(normalized, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (string name in MyDockFinderProcessHints)
        {
            if (value.Contains(name, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Raise the window at the given _windows index in both the system
    /// z-order and the overview thumbnail draw order; move its entry to index 0.
    /// </summary>
    private void BringWindowToFront(int index)
    {
        if (index <= 0 || index >= _windows.Count) return;

        IntPtr hWnd = _windows.Windows[index].HWnd;
        _windows.MoveToFront(index);

        // System z-order — HWND_TOP (0), no move/size/activate
        PInvoke.SetWindowPos((HWND)hWnd, HWND.Null, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

        _thumbnails.BringToFront(hWnd);
        _thumbnails.Reconcile();
    }

    // ==================== INPUT ====================

    private void HandleKeyDown(OverviewOverlay _, KeyEventArgs e)
    {
        if (!_cfg.InputEnabled) return;

        if (e.KeyCode == Keys.Escape)
        {
            TransitionTo(OverviewMode.Hidden);
            e.Handled = true;
            return;
        }

        if (e.KeyCode == Keys.C)
        {
            if (_windows.Count == 0 && !_windows.IsClusterOnly) return;
            IntPtr root = _windows.SelectedIndex >= 0
                ? _windows.Windows[_windows.SelectedIndex].HWnd
                : _windows.Count > 0 ? _windows.Windows[0].HWnd : IntPtr.Zero;
            _windows.ToggleClusterOnly(root);
            _windows.Refresh(includeScreenFixedWindows: ShouldShowScreenFixedWindowsDuringPan);
            _thumbnails.Reconcile();
            RefreshClusterVisuals();
            e.Handled = true;
            return;
        }

        if (_windows.Count == 0 && _ghosts.Count == 0) return;

        if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Down)
        {
            AdvanceSelection(forward: true);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Up)
        {
            AdvanceSelection(forward: false);
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            if (_ghostSel >= 0)
            {
                // Keyboard parity with the click-to-relaunch path: Enter on a
                // focused ghost card launches the suspended app.
                ActivateGhost(_ghostSel);
                e.Handled = true;
            }
            else if (_windows.SelectedIndex >= 0)
            {
                var entry = _windows.Windows[_windows.SelectedIndex];
                GoToWindow(entry.HWnd, entry.World);
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// Arrow-key selection cycles the live windows first, then the ghost
    /// cards: stepping forward off the last navigable window enters the
    /// ghost zone at its first card, backward off the first window lands on
    /// the last card, and stepping off either end returns to the windows.
    /// </summary>
    private void AdvanceSelection(bool forward)
    {
        if (_ghostSel >= 0)
        {
            int next = _ghostSel + (forward ? 1 : -1);
            if (next >= 0 && next < _ghosts.Count)
            {
                _ghostSel = next;
            }
            else
            {
                // Leaving the ghost zone: the cycle re-enters the window zone
                // at its first (forward) or last (backward) navigable entry,
                // never one step past the window the zone was entered from.
                _ghostSel = -1;
                _windows.Deselect();
                if (forward) _windows.SelectNext();
                else _windows.SelectPrev();
            }
            NavigateToSelected();
            return;
        }

        if (_ghosts.Count > 0 && (_windows.Count == 0 ||
                (forward ? _windows.IsLastNavigable() : _windows.IsFirstNavigable())))
        {
            _ghostSel = forward ? 0 : _ghosts.Count - 1;
        }
        else if (forward)
        {
            _windows.SelectNext();
        }
        else
        {
            _windows.SelectPrev();
        }
        NavigateToSelected();
    }

    private void NavigateToSelected()
    {
        if (_ghostSel >= 0)
        {
            if (_ghostSel >= _ghosts.Count) return;
            var ghost = _ghosts.Ghosts[_ghostSel];
            // Center overview camera on the focused ghost card (do NOT change
            // zoom) — the visible feedback that a ghost holds the selection.
            _camera.CenterOnWorld(ghost.World.X, ghost.World.Y, ghost.World.W, ghost.World.H);
            foreach (var p in _passes)
                p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);
            SyncMarkerProjection();
            return;
        }

        if (_windows.SelectedIndex < 0 || _windows.SelectedIndex >= _windows.Count) return;
        var world = _windows.Windows[_windows.SelectedIndex].World;

        // Center overview camera on selected window (do NOT change zoom)
        _camera.CenterOnWorld(world.X, world.Y, world.W, world.H);

        foreach (var p in _passes)
            p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);
        SyncMarkerProjection();
        _thumbnails.Reconcile();
    }

    private void HandleMouseDown(OverviewOverlay pass, MouseEventArgs e)
    {
        if (!_cfg.InputEnabled)
        {
            TransitionTo(OverviewMode.Hidden);
            return;
        }

        int vx = e.X + pass.OriginX;
        int vy = e.Y + pass.OriginY;
        var (wx, wy) = _camera.WorldFromVirtual(vx, vy);

        // Ghost cards win over live windows: a suspended window's saved rect
        // may overlap tracked ones, but the card is the only thing there to
        // click — the window itself is gone.
        int ghostHit = _ghosts.HitTest(wx, wy);

        if (e.Button == MouseButtons.Left)
        {
            if (ghostHit >= 0)
            {
                ActivateGhost(ghostHit);
                return;
            }

            int hit = _windows.HitTest(wx, wy);
            TrayApp.Log($"ov-down: LMB hit={hit} world=({wx:F0},{wy:F0})");
            if (hit >= 0)
            {
                BringWindowToFront(hit);
                // The press does not drag yet: DragArmDelayMs later (or on the
                // first move past the delay) it arms; released before that it
                // is a click and selects the window.
                _dragPending = true;
                _dragPendingTick = Environment.TickCount64;
                _pendingHwnd = _windows.Windows[0].HWnd;
                _dragClusterHwnds.Clear();
                _draggingCluster = (Control.ModifierKeys & Keys.Shift) != 0;
                if (_draggingCluster)
                {
                    foreach (IntPtr member in FindOverviewCluster(_windows.Windows[0].HWnd))
                        _dragClusterHwnds.Add(member);
                    _draggingCluster = _dragClusterHwnds.Count > 1;
                }
                if (!_draggingCluster)
                    _dragClusterHwnds.Add(_windows.Windows[0].HWnd);
                PublishClusterVisuals(_dragClusterHwnds);
                _dragStartVx = vx;
                _dragStartVy = vy;
                _pressStartVx = vx;
                _pressStartVy = vy;
                return;
            }

            CancelCameraFlight();
            _panning = true;
            _panStartVx = vx;
            _panStartVy = vy;
        }
        else if (e.Button == MouseButtons.Middle)
        {
            if (ghostHit >= 0)
            {
                RemoveGhost(ghostHit);
                return;
            }

            CancelCameraFlight();
            _panning = true;
            _panStartVx = vx;
            _panStartVy = vy;
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (ghostHit >= 0)
            {
                RemoveGhost(ghostHit);
                return;
            }

            // Hold-RMB to resize the window under the cursor. No-op on empty
            // space, on a non-resizable window (no WS_THICKFRAME), and on a
            // window that died since the last Refresh (GetWindowLong -> style 0).
            int hit = _windows.HitTest(wx, wy);
            if (hit >= 0 && IsResizable(_windows.Windows[hit].HWnd))
                BeginResize(hit, vx, vy, (Control.ModifierKeys & Keys.Shift) != 0);
        }
    }

    /// <summary>True when the window carries a sizing border (WS_THICKFRAME).</summary>
    private bool IsResizable(IntPtr hWnd)
    {
        int style = _win32.GetWindowStyle(hWnd);
        return (style & (int)WINDOW_STYLE.WS_THICKFRAME) != 0;
    }

    private void BeginResize(int index, int vx, int vy, bool clusterResize)
    {
        var entry = _windows.Windows[index];
        _resizing = true;
        _resizeIndex = index;
        _resizeTargetHwnd = entry.HWnd;
        _resizeStartVx = vx;
        _resizeStartVy = vy;
        _resizeStartW = entry.World.W;
        _resizeStartH = entry.World.H;
        _resizeClusterRects = new Dictionary<IntPtr, WindowRect>();
        if (clusterResize)
        {
            var members = FindOverviewCluster(entry.HWnd);
            if (members.Count > 1)
            {
                foreach (var member in members)
                {
                    int memberIndex = _windows.IndexOfHwnd(member);
                    if (memberIndex < 0) continue;
                    var world = _windows.Windows[memberIndex].World;
                    _resizeClusterRects[member] = new WindowRect(
                        (int)Math.Round(world.X),
                        (int)Math.Round(world.Y),
                        (int)Math.Round(world.W),
                        (int)Math.Round(world.H));
                }
            }
        }
        if (_resizeClusterRects.Count > 1)
            PublishClusterVisuals(_resizeClusterRects.Keys);
    }

    private void CancelResize()
    {
        _resizing = false;
        _resizeIndex = -1;
        _resizeTargetHwnd = IntPtr.Zero;
        _resizeClusterRects.Clear();
    }

    private void HandleMouseMove(OverviewOverlay pass, MouseEventArgs e)
    {
        if (!_cfg.InputEnabled) return;

        int vx = e.X + pass.OriginX;
        int vy = e.Y + pass.OriginY;

        if (_resizing && _resizeIndex >= 0 && _resizeIndex < _windows.Count)
        {
            // Top-left anchored: the drag delta in world space is added to the
            // size captured at press. ResizeAt clamps to the 200x100 floor.
            double newW = _resizeStartW + (vx - _resizeStartVx) / _camera.Zoom;
            double newH = _resizeStartH + (vy - _resizeStartVy) / _camera.Zoom;
            if (_resizeClusterRects.Count > 1)
            {
                var resized = SnapCluster.ResizeClusterProportional(
                    _resizeClusterRects,
                    _resizeTargetHwnd,
                    (int)Math.Round(newW),
                    (int)Math.Round(newH));
                _windows.ApplyClusterRects(resized);
                foreach (IntPtr hWnd in _resizeClusterRects.Keys)
                    UpdateOverviewWindow(hWnd);
            }
            else
            {
                _windows.ResizeAt(_resizeIndex, newW, newH);
                UpdateOverviewWindow(_resizeTargetHwnd);
            }
            if (_resizeClusterRects.Count > 1)
                PublishClusterVisuals(_resizeClusterRects.Keys);
            _thumbnails.Reconcile();
        }
        else if (_dragPending)
        {
            // Arm the drag after the hold delay. Motion inside the delay is
            // ignored; resetting the drag origin to the current position makes
            // the window start following without a jump.
            if (Environment.TickCount64 - _dragPendingTick >= DragArmDelayMs)
            {
                _dragPending = false;
                _draggingWindow = true;
                _dragIndex = 0;
                _dragStartVx = vx;
                _dragStartVy = vy;
            }
        }
        else if (_draggingWindow && _dragIndex >= 0 && _dragIndex < _windows.Count)
        {
            double dx = (vx - _dragStartVx) / _camera.Zoom;
            double dy = (vy - _dragStartVy) / _camera.Zoom;
            _dragStartVx = vx;
            _dragStartVy = vy;

            if (_draggingCluster)
                _windows.TranslateCluster(_dragClusterHwnds, dx, dy);
            else
                _windows.TranslateAt(_dragIndex, dx, dy);
            foreach (IntPtr hWnd in _dragClusterHwnds)
                UpdateOverviewWindow(hWnd);
            PublishClusterVisuals(_dragClusterHwnds);
            _thumbnails.Reconcile();
        }
        else if (_panning)
        {
            int dx = vx - _panStartVx;
            int dy = vy - _panStartVy;
            _panStartVx = vx;
            _panStartVy = vy;

            double worldDx = dx / _camera.Zoom;
            double worldDy = dy / _camera.Zoom;
            _camera.PanByVirtual(dx, dy);

            foreach (var p in _passes)
            {
                p.Grid?.AccumulatePan(worldDx, worldDy);
                p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);
            }
            SyncMarkerProjection();
            _thumbnails.Reconcile();
        }
    }

    private void HandleMouseUp(OverviewOverlay pass, MouseEventArgs e)
    {
        if (_resizing)
            CommitResize();

        if (_dragPending)
        {
            // Released inside the drag delay: the press was a click, not a
            // drag — select the window and hand the desktop back.
            IntPtr clicked = _pendingHwnd;
            _dragPending = false;
            _pendingHwnd = IntPtr.Zero;
            _draggingCluster = false;
            _dragClusterHwnds.Clear();
            RefreshClusterVisuals();
            int idx = _windows.IndexOfHwnd(clicked);
            TrayApp.Log($"ov-up: pending-click idx={idx}");
            SelectWindow(idx);
        }
        else if (_draggingWindow)
        {
            int vx = e.X + pass.OriginX;
            int vy = e.Y + pass.OriginY;
            int clickedIndex = _dragIndex;
            bool stationaryClick = !_draggingCluster
                && Math.Abs(vx - _pressStartVx) <= ClickSlopPx
                && Math.Abs(vy - _pressStartVy) <= ClickSlopPx;

            _wm.Reproject(true);
            _draggingWindow = false;
            _dragIndex = -1;
            _draggingCluster = false;
            _dragClusterHwnds.Clear();
            RefreshClusterVisuals();

            TrayApp.Log($"ov-up: drag stationary={stationaryClick} idx={clickedIndex}");
            if (stationaryClick)
                SelectWindow(clickedIndex);
        }
        _panning = false;
    }

    /// <summary>
    /// Click-selection: activate the window, fly the camera to it, and close
    /// the overview when the flight lands. A hold-dive still in flight is
    /// cancelled first, so releasing Alt+Q cannot dive again into the window
    /// that was just selected. Selection alone left the camera behind
    /// («окно выбирается, но камера не летит к нему», user report) — the
    /// click flies now, on the same anchored run a dive commit uses.
    /// </summary>
    private void SelectWindow(int index)
    {
        if (index < 0 || index >= _windows.Count)
        {
            TrayApp.Log($"ov-select: skipped index={index} count={_windows.Count}");
            return;
        }
        IntPtr hWnd = _windows.Windows[index].HWnd;

        if (_holdDive.IsActive)
            _holdDive.Cancel();

        PInvoke.SetForegroundWindow((HWND)hWnd);

        if (CurrentMode == OverviewMode.Zooming)
        {
            WorldRect world = _windows.Windows[index].World;
            double centerX = world.X + world.W / 2.0;
            double centerY = world.Y + world.H / 2.0;

            if (Math.Abs(_camera.Zoom - 1.0) < 1e-9)
            {
                // The anchored run is a no-op when the target zoom already
                // equals the current one (ZoomAnimationAnchor.Start early-
                // returns): snap the view onto the window instead of closing
                // blind with the camera unmoved.
                TrayApp.Log("ov-select: snap (zoom already 1.0)");
                _camera.CenterOnWorld(centerX, centerY, world.W, world.H);
                foreach (var p in _passes)
                    p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);
                SyncMarkerProjection();
                _thumbnails.Reconcile();
                TransitionTo(OverviewMode.Hidden);
            }
            else
            {
                TrayApp.Log($"ov-select: fly idx={index} zoom={_camera.Zoom:F3}");
                StartDiveZoom(1.0, centerX, centerY);
                _closeAfterDiveZoom = true;
            }
            return;
        }

        TrayApp.Log($"ov-select: close-only mode={CurrentMode}");
        if (CurrentMode != OverviewMode.Hidden)
            TransitionTo(OverviewMode.Hidden);
    }


    /// <summary>
    /// Push the resized rect to the real window. ApplyLayout(only:) is the only
    /// projection path that carries size (Reproject is move-only), and it floors
    /// at the canvas MinWindowWidth/Height (200x100) — matching ResizeAt.
    /// It also reads the actual rect back
    /// into WindowManager._lastScreen and invalidates the window.
    /// </summary>
    private void CommitResize()
    {
        IntPtr target = _resizeTargetHwnd;
        IntPtr[] clusterMembers = _resizeClusterRects.Keys.ToArray();
        CancelResize();
        if (target == IntPtr.Zero) return;
        if (clusterMembers.Length > 1)
        {
            foreach (IntPtr hWnd in clusterMembers)
                _wm.ApplyLayout(only: hWnd);
        }
        else
        {
            _wm.ApplyLayout(only: target);
        }
        RefreshClusterVisuals();
    }

    private void HandleMouseWheel(OverviewOverlay pass, MouseEventArgs e)
    {
        if (!_cfg.InputEnabled) return;

        double notches = e.Delta / MouseWheelDeltaPerNotch;
        int vx = e.X + pass.OriginX;
        int vy = e.Y + pass.OriginY;

        // Smooth zoom (step 8.3): retarget the anchored animation from
        // wherever the zoom currently sits; OnZoomAnimTick applies the frames.
        // A burst of notches accumulates on _zoomWheelTarget - restarting from
        // the mid-flight zoom each event made a fast spin crawl.
        double basis = _zoomWheelTarget is double pending && _zoomAnchor.IsAnimating
            ? pending
            : _camera.Zoom;
        double target = OverviewCamera.ZoomAfterNotchesFrom(basis, notches);
        if (Math.Abs(target - basis) < OverviewCamera.ZoomEpsilon) return;
        _zoomWheelTarget = target;

        var (wx, wy) = _camera.WorldFromVirtual(vx, vy);
        _zoomAnchor.Start(_camera.Zoom, target, wx, wy, vx, vy,
            OverviewCamera.ZoomMin, OverviewCamera.ZoomMax,
            _appConfig.ReduceMotion ? 0 : WheelZoomDurationMs);
        _zoomAnimTimer.Start();
    }

    /// <summary>
    /// A camera flight (entry zoom-out, dive anticipation/landing, wheel zoom)
    /// rewrites the camera every tick, so a pan drag started mid-flight would
    /// be overwritten — the drag reads as dead input. A grabbed camera wins:
    /// cancel the running flight and keep the overview open where it landed.
    /// </summary>
    private void CancelCameraFlight()
    {
        if (!_zoomAnchor.IsAnimating) return;
        _zoomAnchor.Cancel();
        _zoomAnimTimer.Stop();
        _zoomWheelTarget = null;
        _closeAfterDiveZoom = false;
    }

    private void OnZoomAnimTick(object? sender, EventArgs e)
    {
        ZoomFrame? frame = _zoomAnchor.Tick();
        if (frame is null)
        {
            _zoomAnimTimer.Stop();
            _zoomWheelTarget = null; // burst is over; next wheel starts fresh
            if (_closeAfterDiveZoom)
            {
                // The dive flight has landed: hand the desktop back at the
                // target camera instead of stranding the user in overview.
                _closeAfterDiveZoom = false;
                TrayApp.Log($"ov-anim: landed at zoom={_camera.Zoom:F3} cam=({_camera.X:F0},{_camera.Y:F0}) — closing");
                TransitionTo(OverviewMode.Hidden);
            }
            return;
        }

        _camera.SetTo(frame.Value.X, frame.Value.Y, frame.Value.Zoom);
        foreach (var p in _passes)
            p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);

        SyncMarkerProjection();
        _thumbnails.Reconcile();
    }

    private void HandleDoubleClick(OverviewOverlay pass, MouseEventArgs e)
    {
        if (!_cfg.InputEnabled) return;
        if (e.Button != MouseButtons.Left) return;

        int vx = e.X + pass.OriginX;
        int vy = e.Y + pass.OriginY;
        var (wx, wy) = _camera.WorldFromVirtual(vx, vy);

        int hit = _windows.HitTest(wx, wy);
        if (hit >= 0)
        {
            var entry = _windows.Windows[hit];
            GoToWindow(entry.HWnd, entry.World);
        }
    }

    // ==================== F15 CLOSE ====================

    /// <summary>
    /// F15 closes the window the overview is targeting: the hovered one, else the
    /// selected one. Scoped to Zooming mode so it is a no-op while the search
    /// overlay or the panning overview is up. Closing is a polite WM_CLOSE
    /// (<see cref="IWindowApi.CloseWindow"/>), never a process kill.
    /// </summary>
    private void OnCloseWindowHotkey()
    {
        if (CurrentMode != OverviewMode.Zooming) return;

        var pos = Control.MousePosition; // screen coords == virtual-desktop coords
        var (wx, wy) = _camera.WorldFromVirtual(pos.X, pos.Y);
        int hover = _windows.HitTest(wx, wy);

        IntPtr target = _windows.ResolveCloseTargetHwnd(hover, _windows.SelectedIndex);
        if (target != IntPtr.Zero)
            _win32.CloseWindow(target);
    }

    /// <summary>
    /// A tracked window died while the overview was zoomed. Cancel any gesture
    /// aimed at it, rebuild the list + thumbnails, and re-resolve the resize
    /// index (the rebuild shifts indices).
    /// </summary>
    private void OnCanvasWindowRemoved(IntPtr hWnd)
    {
        if (CurrentMode != OverviewMode.Zooming) return;

        _dragClusterHwnds.Remove(hWnd);
        _resizeClusterRects.Remove(hWnd);
        if (_resizing && _resizeTargetHwnd == hWnd)
            CancelResize();

        if (_dragPending && _pendingHwnd == hWnd)
        {
            _dragPending = false;
            _pendingHwnd = IntPtr.Zero;
        }

        bool dragTargetDied = _draggingWindow && _dragIndex >= 0 && _dragIndex < _windows.Count
                              && _windows.Windows[_dragIndex].HWnd == hWnd;
        if (dragTargetDied)
        {
            _draggingWindow = false;
            _dragIndex = -1;
        }

        _windows.Refresh(includeScreenFixedWindows: ShouldShowScreenFixedWindowsDuringPan);
        _thumbnails.Reconcile();
        RefreshClusterVisuals();

        // The list was rebuilt; the resize target may have shifted index.
        if (_resizing)
        {
            _resizeIndex = _windows.IndexOfHwnd(_resizeTargetHwnd);
            if (_resizeIndex < 0)
                CancelResize();
        }
    }

    // ==================== HELPERS ====================

    private IReadOnlyList<IntPtr> FindOverviewCluster(IntPtr rootHwnd)
    {
        var candidates = new List<ClusterWindow>(_windows.Count);
        foreach (var entry in _windows.Windows)
        {
            var world = entry.World;
            candidates.Add(new ClusterWindow(
                entry.HWnd,
                new WindowRect(
                    (int)Math.Round(world.X),
                    (int)Math.Round(world.Y),
                    (int)Math.Round(world.W),
                    (int)Math.Round(world.H)),
                world.State,
                world.PinnedToScreen,
                _metadata?.GetWidgetMode(entry.HWnd) ?? WidgetMode.None));
        }
        return SnapCluster.FindCluster(candidates, rootHwnd);
    }

    private void UpdateOverviewWindow(IntPtr hWnd)
    {
        int index = _windows.IndexOfHwnd(hWnd);
        if (index < 0) return;
        var world = _windows.Windows[index].World;
        _thumbnails.UpdateWorldRect(hWnd, world);
        _mainCanvas.SetWindow(hWnd, world.X, world.Y, world.W, world.H);
    }

    private void PublishClusterVisuals(IEnumerable<IntPtr> hWnds)
    {
        var rects = new List<WorldRect>();
        foreach (IntPtr hWnd in hWnds)
            if (_mainCanvas.Windows.TryGetValue(hWnd, out var world))
                rects.Add(world);
        _mainCanvas.SetSnapVisuals(Array.Empty<SnapGuide>(), rects);
    }

    private void RefreshClusterVisuals()
    {
        if (_windows.IsClusterOnly && _windows.ClusterRootHwnd != IntPtr.Zero)
            PublishClusterVisuals(FindOverviewCluster(_windows.ClusterRootHwnd));
        else
            _mainCanvas.SetSnapVisuals(Array.Empty<SnapGuide>(), Array.Empty<WorldRect>());
    }

    private void UpdateSnapVisuals()
    {
        foreach (var pass in _passes)
            pass.Grid?.SetSnapVisuals(_mainCanvas.ActiveSnapGuides, _mainCanvas.ActiveClusterRects);
        PushAudioVisuals();
    }

    // ==================== AUDIO HIGHLIGHT (step 17) ====================

    private void OnAudioHighlightChanged() => PushAudioVisuals();

    /// <summary>
    /// Push the lit windows' world rects to every pass's grid. Membership
    /// changes are event-driven and rare (hysteresis); the snap-visual hook
    /// re-pushes after pass rebuilds and window moves so the frames never
    /// lag a drag.
    /// </summary>
    private void PushAudioVisuals()
    {
        if (_audio is null) return;

        var rects = new List<WorldRect>();
        foreach (KeyValuePair<IntPtr, WorldRect> entry in _mainCanvas.Windows)
            if (_audio.HighlightedWindows.Contains(entry.Key))
                rects.Add(entry.Value);

        WorldRect[] array = rects.ToArray();
        foreach (var p in _passes)
            p.Grid?.SetAudioVisuals(array);
    }

    // ==================== GHOST CARDS (suspended windows) ====================

    /// <summary>
    /// Left-click on a ghost: relaunch the suspended exe. The entry survives
    /// the relaunch (re-keyed to the new pid) and is consumed when the spawned
    /// window is discovered — per RestoreWindowsMode — which the poll below
    /// notices and the card disappears.
    /// </summary>
    private void ActivateGhost(int index)
    {
        if (_suspend is null || index < 0 || index >= _ghosts.Count) return;
        _suspend.Restore(_ghosts.Ghosts[index].Pid);
        MaybeRefreshGhosts();
    }

    /// <summary>Right/middle-click on a ghost: forget the entry and its snapshot for good.</summary>
    private void RemoveGhost(int index)
    {
        if (_suspend is null || index < 0 || index >= _ghosts.Count) return;
        int pid = _ghosts.Ghosts[index].Pid;
        _suspend.Delete(pid);
        _ghostCards.Invalidate(pid);
        MaybeRefreshGhosts();
    }

    /// <summary>
    /// Push ghost cards when the suspended-entry set changed since the last
    /// push. The signature is the pid list, so a restore re-key, a delete, a
    /// post-relaunch consumption, or an external IPC suspend all register
    /// without the manager owning any of those events.
    /// </summary>
    private void MaybeRefreshGhosts()
    {
        if (_suspend is null || CurrentMode != OverviewMode.Zooming) return;

        string signature = string.Join(",", _suspend.Entries.Select(e => e.Pid.ToString()));
        if (signature == _ghostSignature) return;
        _ghostSignature = signature;
        PushGhostVisuals();
    }

    private void PushGhostVisuals()
    {
        _ghosts.Refresh(_suspend!.Entries, ScreenRectToWorld);
        // A relaunch or delete may have removed the focused card.
        if (_ghostSel >= _ghosts.Count) _ghostSel = _ghosts.Count - 1;

        var visuals = new List<GhostVisual>(_ghosts.Count);
        foreach (OverviewGhostList.Ghost ghost in _ghosts.Ghosts)
        {
            int slot = visuals.Count < GridRenderer.GhostBufferCapacity ? visuals.Count : -1;
            if (slot >= 0)
            {
                byte[]? card = _ghostCards.GetOrCompose(ghost.Pid, ghost.Title, ghost.SnapshotPath);
                if (card is not null)
                    foreach (var p in _passes)
                        p.Grid?.SetGhostCard(slot, card);
            }
            visuals.Add(new GhostVisual(ghost.World, slot));
        }

        GhostVisual[] array = visuals.ToArray();
        foreach (var p in _passes)
            p.Grid?.SetGhostVisuals(array);

        _ghostCards.Retain(_suspend.Entries.Select(e => e.Pid));
    }

    private void ClearGhostVisuals()
    {
        _ghosts.Clear();
        _ghostSel = -1;
        _ghostSignature = null;
        GhostVisual[] empty = Array.Empty<GhostVisual>();
        foreach (var p in _passes)
            p.Grid?.SetGhostVisuals(empty);
    }

    // ==================== OVERLAY MARKERS (monitor outlines, bookmarks, Home) ====================

    /// <summary>
    /// Re-project monitor outlines, bookmark pins, and the Home crosshair for
    /// every pass (step 8.1). Called on every camera change and on the refresh
    /// tick: bookmarks and Home are written by hotkeys and IPC straight into
    /// <see cref="WindowPositionStore"/>, which the manager gets no events from.
    /// </summary>
    private void SyncMarkerProjection()
    {
        if (_positions is null || CurrentMode == OverviewMode.Hidden) return;

        IReadOnlyList<ScreenRect> screens = _screens.AllBounds;
        foreach (var p in _passes)
        {
            var camera = new MarkerCamera(_camera.X, _camera.Y, _camera.Zoom, p.OriginX, p.OriginY);
            p.Grid?.SetMarkerVisuals(
                OverlayMarkerProjector.MonitorOutlines(camera, screens),
                OverlayMarkerProjector.BookmarkPins(camera, _positions.Bookmarks),
                OverlayMarkerProjector.ProjectHome(camera, _positions.Home));
        }
    }

    private void ClearMarkerVisuals()
    {
        foreach (var p in _passes)
            p.Grid?.SetMarkerVisuals(null, null, null);
    }

    /// <summary>
    /// Saved screen rect to world rect under the current canvas camera — the
    /// same conversion <see cref="SuspendService.ConsumeMatch"/> lands on, so
    /// a ghost sits exactly where its window will come back.
    /// </summary>
    private WorldRect ScreenRectToWorld(WindowRect rect)
    {
        var (x, y) = _mainCanvas.ScreenToWorld(rect.X, rect.Y);
        var (w, h) = _mainCanvas.ScreenToWorldSize(rect.W, rect.H);
        return new WorldRect { X = x, Y = y, W = w, H = h };
    }

    // ==================== HOLD-AND-DIVE (step 15) ====================

    public bool IsHoldDiveActive { get { return _holdDive.IsActive; } }

    /// <summary>
    /// Consume an Alt+Q press as the start of a hold-and-dive gesture.
    /// Returns false when the feature is off — the caller then runs the
    /// legacy overview toggle. While a gesture is in flight, extra presses
    /// (Windows auto-repeat never reaches WM_HOTKEY, but a second physical
    /// tap could) are swallowed.
    /// </summary>
    public bool TryBeginHoldAndDive()
    {
        if (!_appConfig.EnableHoldAndDive) return false;
        if (_holdDive.IsActive) return true;

        _holdDiveCamX = _mainCanvas.CamX;
        _holdDiveCamY = _mainCanvas.CamY;
        _holdDiveZoom = _mainCanvas.Zoom;
        _holdDiveModeAtPress = CurrentMode;
        _holdDive.OnKeyDown(isRepeat: false);
        _holdDiveTimer.Start();
        return true;
    }

    public void CancelHoldAndDive()
    {
        _holdDive.Cancel();
    }

    private void OnHoldDiveAltTab()
    {
        CancelHoldAndDive();
    }

    private void OnHoldDivePoll(object? sender, EventArgs e)
    {
        // Q-up decides tap-vs-dive, so it is checked first: when both keys go
        // up within one poll tick (the natural release), the old Alt-first
        // order cancelled a hold that had already crossed the threshold and
        // the dive never committed. Alt-up while Q is still down is a broken
        // combo — that cancels (it also covers focus loss with Q held).
        bool altHeld = (PInvoke.GetAsyncKeyState(HoldDiveVkMenu) & HoldDiveKeyStateDownBit) != 0;
        bool qHeld = (PInvoke.GetAsyncKeyState(HoldDiveVkQ) & HoldDiveKeyStateDownBit) != 0;
        if (qHeld && !altHeld)
            _holdDive.Cancel();
        else if (!qHeld)
            _holdDive.OnKeyUp();
        else
            _holdDive.Tick();

        // Safety net: any terminal path (tap, commit, cancel, timeout) leaves
        // the FSM inactive — never let the poll spin without a gesture.
        if (!_holdDive.IsActive)
            _holdDiveTimer.Stop();
    }

    private void OnHoldDiveThreshold()
    {
        // The fly-out: from the desktop, open the overview while the key is
        // still held and let the entry zoom-out play. The old anticipation
        // zoom re-targeted that same run to zoom 1.0 at the cursor — from
        // the desktop's own zoom that is no movement at all, so a hold showed
        // no zoom-out while a tap did ("перепутано", user report). The dive
        // flight happens on release (CommitDive).
        if (CurrentMode != OverviewMode.Zooming)
            TransitionTo(OverviewMode.Zooming);
    }

    private void OnHoldDiveTap()
    {
        // Short tap: the legacy overview toggle, unchanged.
        if (CurrentMode == OverviewMode.Zooming)
            TransitionTo(OverviewMode.Hidden);
        else
            TransitionTo(OverviewMode.Zooming);
    }

    private void OnHoldDiveCommitted()
    {
        try
        {
            CommitDive();
        }
        finally
        {
            _holdDive.Complete();
        }
    }

    /// <summary>
    /// Restore the camera (and the overview mode) captured at press time and
    /// stop any anticipation zoom.
    /// </summary>
    private void OnHoldDiveCancelled()
    {
        _zoomAnchor.Cancel();
        _zoomWheelTarget = null;
        _zoomAnimTimer.Stop();
        _closeAfterDiveZoom = false;

        if (CurrentMode != _holdDiveModeAtPress)
            TransitionTo(_holdDiveModeAtPress, syncCameraOnClose: false);

        if (_holdDiveModeAtPress == OverviewMode.Hidden)
        {
            _mainCanvas.SetView(_holdDiveCamX, _holdDiveCamY, _holdDiveZoom);
            _mainCanvas.Commit();
        }
        else
        {
            _camera.SetTo(_holdDiveCamX, _holdDiveCamY, _holdDiveZoom);
            foreach (var p in _passes)
                p.Grid?.UpdateCamera(_camera.X, _camera.Y, _camera.Zoom);
            SyncMarkerProjection();
            _thumbnails.Reconcile();
        }
    }

    /// <summary>
    /// Pick the target under the cursor at release time and dive into it:
    /// ghost card first (the existing precedence — a saved ghost rect may
    /// overlap tracked windows, but the card is the only clickable thing
    /// there), then a live window, then a bookmark pin, then a working-space
    /// zone, else the empty spot centred at zoom 1.0. Every non-ghost dive
    /// flies through the shared zoom-anchor animation and closes the
    /// overview when the run lands; a ghost dive restores and closes
    /// immediately.
    /// </summary>
    private void CommitDive()
    {
        if (CurrentMode != OverviewMode.Zooming)
            TransitionTo(OverviewMode.Zooming);
        if (_passes.Count == 0) return;

        var pos = Control.MousePosition;
        var (wx, wy) = _camera.WorldFromVirtual(pos.X, pos.Y);

        int ghostHit = _ghosts.HitTest(wx, wy);
        if (ghostHit >= 0)
        {
            // Restoring the app is the whole point of a ghost dive — hand
            // the desktop straight back.
            ActivateGhost(ghostHit);
            TransitionTo(OverviewMode.Hidden);
            return;
        }

        int hit = _windows.HitTest(wx, wy);
        if (hit >= 0)
        {
            WorldRect world = _windows.Windows[hit].World;
            // Diving onto a window selects it: activate it like the
            // double-click path does, fly to it, close on landing.
            PInvoke.SetForegroundWindow((HWND)_windows.Windows[hit].HWnd);
            StartDiveZoom(1.0, world.X + world.W / 2.0, world.Y + world.H / 2.0);
            _closeAfterDiveZoom = true;
            return;
        }

        double radius = HoldDiveBookmarkRadiusPx / Math.Max(_camera.Zoom, 1e-6);
        if (TryFindBookmark(wx, wy, radius, out double bx, out double by, out double bzoom))
        {
            StartDiveZoom(bzoom, bx, by);
            _closeAfterDiveZoom = true;
            return;
        }

        foreach (var (zx, zy, zw, zh) in WorkingSpaces.CurrentZones(_appConfig))
        {
            if (wx >= zx && wx < zx + zw && wy >= zy && wy < zy + zh)
            {
                StartDiveZoom(1.0, zx + zw / 2.0, zy + zh / 2.0);
                _closeAfterDiveZoom = true;
                return;
            }
        }

        StartDiveZoom(1.0, wx, wy);
        _closeAfterDiveZoom = true;
    }

    private bool TryFindBookmark(double wx, double wy, double radius,
        out double x, out double y, out double zoom)
    {
        x = y = 0;
        zoom = 1.0;
        if (_positions is null) return false;

        foreach (CameraPoint point in _positions.Bookmarks.Values)
        {
            double dx = point.X - wx;
            double dy = point.Y - wy;
            if (dx * dx + dy * dy <= radius * radius)
            {
                x = point.X;
                y = point.Y;
                zoom = point.Zoom;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Smoothly zoom toward <paramref name="targetZoom"/> with the anchor
    /// world point pinned under the REAL cursor — the same run shape as the
    /// step-8.3 wheel zoom. Anchoring at the pass centre instead made the
    /// camera fly toward the middle of a (possibly different) monitor.
    /// </summary>
    private void StartDiveZoom(double targetZoom, double anchorWorldX, double anchorWorldY)
    {
        OverviewOverlay? pass = PassUnderCursor() ?? (_passes.Count > 0 ? _passes[0] : null);
        if (pass is null)
        {
            TrayApp.Log("ov-divezoom: no pass — skipped");
            return;
        }

        var pos = Control.MousePosition;
        TrayApp.Log($"ov-divezoom: from={_camera.Zoom:F3} to={targetZoom:F3} " +
            $"anchor=({anchorWorldX:F0},{anchorWorldY:F0}) cursor=({pos.X},{pos.Y})");
        _zoomWheelTarget = null;
        _zoomAnchor.Start(_camera.Zoom, targetZoom, anchorWorldX, anchorWorldY,
            pos.X, pos.Y,
            OverviewCamera.ZoomMin, OverviewCamera.ZoomMax,
            _appConfig.ReduceMotion ? 0 : ZoomAnimationAnchor.DefaultDurationMs);
        _zoomAnimTimer.Start();
    }

    /// <summary>
    /// Automatic zoom-out when the overview opens: ease toward the zoom that
    /// fits every tracked window plus all working-space zones, zooming out in
    /// place — the world point under the primary pass centre stays pinned
    /// there for the whole flight. Pinning the global content centre instead
    /// panned the view across monitors toward wherever the windows happened
    /// to be, which read as a teleport to a far monitor. A hold-and-dive
    /// started right after opens retargets the same run.
    /// </summary>
    private void StartEntryZoomOut()
    {
        if (_passes.Count == 0) return;

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;

        if (_mainCanvas.GetWorldExtents() is (double wx0, double wy0, double wx1, double wy1))
        {
            minX = wx0; minY = wy0; maxX = wx1; maxY = wy1; any = true;
        }
        var zones = WorkingSpaces.CurrentZones(_appConfig);
        foreach (var (zx, zy, zw, zh) in zones)
        {
            minX = Math.Min(minX, zx); minY = Math.Min(minY, zy);
            maxX = Math.Max(maxX, zx + zw); maxY = Math.Max(maxY, zy + zh);
            any = true;
        }
        if (!any) return;

        var vs = _screens.VirtualScreen;
        double target = Math.Clamp(
            Math.Min(vs.Width / Math.Max(1.0, maxX - minX),
                     vs.Height / Math.Max(1.0, maxY - minY)),
            OverviewCamera.ZoomMin, OverviewCamera.ZoomMax);
        if (Math.Abs(target - _camera.Zoom) < OverviewCamera.ZoomEpsilon) return;

        var pb = _screens.PrimaryBounds;
        int anchorScreenX = pb.X + pb.Width / 2;
        int anchorScreenY = pb.Y + pb.Height / 2;
        var (anchorWorldX, anchorWorldY) =
            _camera.WorldFromVirtual(anchorScreenX, anchorScreenY);
        int extraSpaces = Math.Max(0, zones.Length - 1);
        _zoomWheelTarget = null;
        _zoomAnchor.Start(_camera.Zoom, target,
            anchorWorldX, anchorWorldY,
            anchorScreenX, anchorScreenY,
            OverviewCamera.ZoomMin, OverviewCamera.ZoomMax,
            _appConfig.ReduceMotion ? 0
                : EntryZoomOutBaseMs + extraSpaces * EntryZoomOutPerSpaceMs);
        _zoomAnimTimer.Start();
    }

    private OverviewOverlay? PassUnderCursor()
    {
        var pos = Control.MousePosition;
        foreach (var p in _passes)
        {
            var b = p.Screen.Bounds;
            if (pos.X >= b.X && pos.X < b.Right && pos.Y >= b.Y && pos.Y < b.Bottom)
                return p;
        }
        return null;
    }

    private void GoToWindow(IntPtr hWnd, WorldRect world)
    {
        if (_mainCanvas.IsCollapsed(hWnd))
            PInvoke.ShowWindow((HWND)hWnd, SHOW_WINDOW_CMD.SW_RESTORE);

        CanvasNavigation.CenterOnWindow(_mainCanvas, _screens, world);
        PInvoke.SetForegroundWindow((HWND)hWnd);
        TransitionTo(OverviewMode.Hidden, syncCameraOnClose: false);
    }

    public void Dispose()
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _appConfig.Changed -= OnConfigChanged;
        _input.CloseWindowHotkey -= OnCloseWindowHotkey;
        _input.AltTabStarted -= OnHoldDiveAltTab;
        _mainCanvas.WindowRemoved -= OnCanvasWindowRemoved;
        _mainCanvas.SnapVisualsChanged -= UpdateSnapVisuals;
        if (_audio != null) _audio.HighlightChanged -= OnAudioHighlightChanged;
        _holdDiveTimer.Stop();
        _holdDiveTimer.Dispose();

        if (CurrentMode != OverviewMode.Hidden)
            TransitionTo(OverviewMode.Hidden, syncCameraOnClose: false);
        _inputs.Dispose();
        _inertiaTarget = null;
        _panningWatchdog.Stop();
        _panningWatchdog.Dispose();
        _refreshTimer.Stop();
        _refreshTimer.Dispose();
        _zoomAnimTimer.Stop();
        _zoomAnimTimer.Dispose();
        _ghostCards.Clear();
        foreach (var p in _passes)
        {
            p.Close();
            p.Dispose();
        }
        _passes.Clear();
    }

}
