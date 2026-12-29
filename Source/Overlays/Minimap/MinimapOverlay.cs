using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Thin shell around <see cref="MinimapRenderer"/>. Canvas events translate
/// to a single <c>UpdateSnapshot</c> on the UI thread; drawing and fade
/// timing run on the render thread.
/// </summary>
internal sealed class MinimapOverlay : Form
{
    private const int MapWidth = 240;
    private const int MapHeight = 160;
    private const int ScreenMargin = 20;
    private const int InnerPadding = 8;
    private const double MinimapOpacity = 0.75;

    /// <summary>
    /// Steady-state map opacity; High Contrast forces 1.0 (alpha compositing
    /// defeats the theme's guaranteed pairing). The fade below ramps from
    /// this value down to zero, so hide-on-fade behaviour is unchanged.
    /// </summary>
    private double MapOpacity => OverlayPalette.OpacityFor(MinimapOpacity);

    // Fade: hold full for FadeHoldMs, then linear ramp to 0 over FadeMs.
    // Driven on the render thread via OnFrameTick; mirrors the overview's
    // inertia tick. A pinned map ignores the fade entirely.
    private long _fadeHoldMs = 2000;
    private const long FadeMs = 500;
    private const double OpacityQuantum = 0.02;

    /// <summary>
    /// How long the map stays fully opaque after the last touch, milliseconds.
    /// TrayApp feeds this from config (MinimapHoldSeconds); clamped to 0..60s.
    /// </summary>
    public long FadeHoldMs
    {
        get => _fadeHoldMs;
        set => _fadeHoldMs = Math.Clamp(value, 0, 60_000);
    }

    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_TOPMOST = 0x8;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly Canvas _canvas;
    private readonly IInputRouter _input;
    private readonly DesktopStateCache _desktops;
    private readonly IScreens _screens;
    private readonly WindowManager? _wm;
    private readonly WindowPositionStore? _positions;
    private readonly SuspendService? _suspend;

    private readonly MinimapRenderer _renderer = new();
    private readonly Action _applyFadeOnUi;
    private bool _rendererInitialized;

    private long _touchTicks;
    private double _lastAppliedOpacity = -1;
    private int _fadeUpdateQueued;
    private bool _subscriptionsDetached;
    private bool _rendererDisposed;

    // Scratch buffer reused across snapshots, refilled per snapshot by
    // sorting Canvas.Windows by WorldRect.ZOrder descending (topmost first).
    private readonly List<(IntPtr HWnd, WorldRect Rect)> _orderedWindows = new();
    private readonly List<MinimapWindow> _snapshot = new();
    private static readonly Comparison<(IntPtr HWnd, WorldRect Rect)> ZOrderDescending =
        (a, b) => b.Rect.ZOrder.CompareTo(a.Rect.ZOrder);

    // Scratch lists for the enhanced snapshot content, refilled per snapshot.
    private readonly List<MinimapMonitor> _monitors = new();
    private readonly List<MinimapMarker> _markers = new();
    private readonly List<MinimapGhost> _ghosts = new();
    private readonly List<(double x, double y, double w, double h)> _frameExtras = new();

    // Last projection the renderer drew with — hit-testing and drag deltas
    // must use exactly the mapping that produced the visible rects.
    private MinimapMapTransform _transform;
    private bool _hasTransform;

    // Space-switch widening: the frame stays widened for
    // MinimapFramePolicy.ZoneSwitchHoldMs after the active zone changes, so
    // a jump between spaces reads on the map before it collapses back.
    private int _lastActiveZoneSlot;
    private DateTime _zoneSwitchedAtUtc = DateTime.MinValue;
    private readonly System.Windows.Forms.Timer _zoneHoldTimer;

    // Interactive mode, gated on the Ctrl+Alt hold: the map takes mouse
    // input instead of being click-through. The low-level hook consumes the
    // clicks before the form ever sees them and routes them through the
    // public screen-point API: LMB over a window rect drags that window,
    // LMB over the empty map (or Shift-held) moves the map, middle-button
    // on the map is the camera-pan gesture owned by the input layer (the
    // router blocks its normal-queue delivery).
    private bool _interactive;
    private IntPtr _dragHWnd;
    private double _dragStartMapX, _dragStartMapY;
    private double _dragOrigX, _dragOrigY;

    // Pinned: the map never fades away and stays where the user dragged it.
    // Unpinning restores the fade and disables interactivity; pinning back
    // re-enables it (user spec, Ctrl+Alt suite).
    private bool _pinned;
    private bool _screenDragging;
    private Point _screenDragOffset;
    // Set once the user dragged the map somewhere: the re-show placement
    // then keeps the user's spot instead of snapping back to the corner
    // (hide/show cycles must not lose the position).
    private bool _userPlaced;

    public bool Pinned => _pinned;

    private readonly IconSlotCache _iconSlots;
    private readonly WorkspaceManager? _workspaces;
    private readonly AudioHighlightService? _audio;


    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW
                        | WS_EX_TOPMOST | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation
    {
        get { return true; }
    }

    public MinimapOverlay(Canvas canvas, IInputRouter input, DesktopStateCache desktops,
        IWindowApi win32, IScreens? screens = null, WorkspaceManager? workspaces = null,
        WindowManager? wm = null, WindowPositionStore? positions = null,
        SuspendService? suspend = null, AudioHighlightService? audio = null)
    {
        _canvas = canvas;
        _input = input;
        _desktops = desktops;
        _workspaces = workspaces;
        _wm = wm;
        _positions = positions;
        _suspend = suspend;
        _audio = audio;
        _iconSlots = new IconSlotCache(
            win32, MinimapRenderer.IconSlotCount, MinimapRenderer.IconPx, _renderer.SetIcon);

        _screens = screens ?? WinFormsScreens.Instance;

        _applyFadeOnUi = ApplyFadeOnUi;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        Size = new Size(MapWidth + InnerPadding * 2, MapHeight + InnerPadding * 2);
        BackColor = Color.Black;
        Opacity = MapOpacity;

        PositionOnScreen();

        canvas.CameraChanged       += NotifyCanvasChanged;
        canvas.CollapseChanged     += OnCanvasWindowVisualChanged;
        canvas.MaximizeChanged    += OnCanvasWindowVisualChanged;
        canvas.PinnedChanged      += OnCanvasWindowVisualChanged;
        canvas.FrontChanged       += OnCanvasFrontChanged;
        canvas.SnapVisualsChanged += OnSnapVisualsChanged;
        _input.DragStarted        += BringToFront;
        _desktops.AfterStateLoaded += NotifyCanvasChanged;
        canvas.WindowRemoved      += OnCanvasWindowRemoved;
        if (workspaces != null)
        {
            workspaces.ZonesChanged += NotifyCanvasChanged;
            workspaces.WindowMovedToZone += OnWorkspaceWindowMoved;
        }
        // Audio membership changes refresh highlights without waking a hidden
        // minimap, same policy as SnapVisualsChanged.
        if (audio != null)
            audio.HighlightChanged += OnAudioHighlightChanged;

        _zoneHoldTimer = new System.Windows.Forms.Timer { Interval = MinimapFramePolicy.ZoneSwitchHoldMs };
        _zoneHoldTimer.Tick += OnZoneHoldExpired;
    }

    private void OnZoneHoldExpired(object? sender, EventArgs e)
    {
        _zoneHoldTimer.Stop();
        RefreshSnapshotIfVisible();
    }

    /// <summary>
    /// A window teleported into a zone (Ctrl+Alt+1-5): rebuild the snapshot
    /// and widen the frame to every zone — the same widening a space switch
    /// gets — so the landing spot reads on the map instead of staying stale
    /// (or clipped outside the neighborhood frame) until the next camera move.
    /// </summary>
    private void OnWorkspaceWindowMoved(int slot)
    {
        _zoneSwitchedAtUtc = DateTime.UtcNow;
        _zoneHoldTimer?.Start();
        NotifyCanvasChanged();
    }

    /// <summary>Called on canvas changes + by <see cref="DesktopStateCache"/> after restore.</summary>
    public void NotifyCanvasChanged()
    {
        EnsureRendererInitialized();
        RebuildSnapshot();

        _touchTicks = Environment.TickCount64;
        if (!Visible)
        {
            // Only when (re)showing. This fires on every camera change — i.e.
            // every input frame during a pan — and PositionOnScreen reaches
            // Screen.PrimaryScreen, which re-enumerates monitors each call. The
            // minimap fades out and comes back constantly, so placement still
            // tracks display changes without paying for it per frame. A map
            // the user dragged keeps its own spot.
            if (!_userPlaced) PositionOnScreen();
            Opacity = MapOpacity;
            _lastAppliedOpacity = MapOpacity;
            Show();
            _renderer.Start();
        }
    }

    /// <summary>
    /// Rebuild the z-order snapshot but leave visibility and fade timer alone.
    /// For events that shouldn't wake a hidden minimap (e.g. FrontChanged).
    /// </summary>
    private void RefreshSnapshotIfVisible()
    {
        if (!Visible) return;
        EnsureRendererInitialized();
        RebuildSnapshot();
    }

    // ==================== INTERACTIVE MODE ====================

    /// <summary>
    /// Gate interactivity on the Ctrl+Alt hold (the router announces the
    /// hold state): held — the map wakes up and takes the mouse; released —
    /// it goes back to being a click-through HUD that retires on the fade
    /// clock.
    /// </summary>
    public void SetInteractive(bool interactive)
    {
        if (_interactive == interactive) return;
        _interactive = interactive;
        if (!interactive) EndDrag();

        if (interactive)
        {
            // First: NotifyCanvasChanged forces the HWND into existence, so the
            // style toggle below has a window to act on. Also never sit hidden
            // while interactive — the combo is being held.
            NotifyCanvasChanged();
            ApplyClickThroughStyle();
            if (Opacity != MapOpacity)
            {
                Opacity = MapOpacity;
                _lastAppliedOpacity = MapOpacity;
            }
        }
        else
        {
            ApplyClickThroughStyle();
            // Restart the fade clock so the map retires like it always did.
            _touchTicks = Environment.TickCount64;
        }
    }

    /// <summary>
    /// Pinning state (Ctrl+Alt+RMB settings). Pinned: the map never fades
    /// and stays where the user dragged it; unpinned: the fade clock
    /// resumes. Interactivity is separate — it follows the Ctrl+Alt hold
    /// (see <see cref="SetInteractive"/>) whether the map is pinned or not.
    /// </summary>
    public void SetPinned(bool pinned)
    {
        if (_pinned == pinned) return;
        _pinned = pinned;

        if (pinned)
        {
            Opacity = MapOpacity;
            _lastAppliedOpacity = MapOpacity;
        }
        else
        {
            // Restart the fade clock so the unpinned map retires on schedule.
            _touchTicks = Environment.TickCount64;
        }
    }

    /// <summary>True when the screen point falls inside the map's bounds.</summary>
    public bool IsOver(Point screenPoint) => Bounds.Contains(screenPoint);

    /// <summary>Ctrl+Alt+LMB anywhere: hide the map, or bring it back.</summary>
    public void ToggleVisible()
    {
        if (Visible)
        {
            Hide();
            _renderer.Stop();
            return;
        }
        NotifyCanvasChanged();
    }

    /// <summary>Starts moving the map with the Ctrl+Alt+LMB grab.</summary>
    public void BeginScreenDrag(Point screenPoint)
    {
        if (Visible)
        {
            _screenDragOffset = new Point(Location.X - screenPoint.X, Location.Y - screenPoint.Y);
            _screenDragging = true;
            _userPlaced = true;
        }
    }

    /// <summary>Moves the map while a Ctrl+Alt+LMB grab is active.</summary>
    public void DragScreenTo(Point screenPoint)
    {
        if (!_screenDragging) return;
        Location = new Point(screenPoint.X + _screenDragOffset.X, screenPoint.Y + _screenDragOffset.Y);
        // Keep the fade clock away from the map while the user holds it.
        _touchTicks = Environment.TickCount64;
    }

    public void EndScreenDrag() => _screenDragging = false;

    /// <summary>
    /// Adds or removes WS_EX_TRANSPARENT so the form either passes clicks
    /// through to the desktop or receives them. The style only sticks with a
    /// frame-changed repaint.
    /// </summary>
    private void ApplyClickThroughStyle()
    {
        if (!IsHandleCreated || IsDisposed) return;
        int ex = PInvoke.GetWindowLong((HWND)Handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        int wanted = _interactive ? ex & ~WS_EX_TRANSPARENT : ex | WS_EX_TRANSPARENT;
        if (wanted == ex) return;
        _ = PInvoke.SetWindowLong((HWND)Handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, wanted);
        PInvoke.SetWindowPos((HWND)Handle, HWND.Null, 0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE
            | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE
            | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }

    /// <summary>
    /// The topmost tracked window whose map rect contains the screen point,
    /// or zero. The Ctrl+Alt+LMB hook consumes the click before the form
    /// ever sees it, so the router hit-tests through this.
    /// </summary>
    public IntPtr HitTestAtScreen(Point screenPoint)
    {
        if (!Visible) return IntPtr.Zero;
        return HitTestWindow(screenPoint.X - Location.X, screenPoint.Y - Location.Y);
    }

    /// <summary>
    /// Starts dragging a window's map rect from the screen point. False when
    /// the window is untracked, pinned to the screen, or the map has no
    /// usable transform yet.
    /// </summary>
    public bool BeginWindowDragAt(IntPtr hWnd, Point screenPoint)
    {
        if (!Visible || !_hasTransform || _transform.Scale <= 0) return false;
        if (!_canvas.Windows.TryGetValue(hWnd, out var world)) return false;
        // Pinned windows do not move with the canvas; dragging their map rect
        // would only desync it from the screen.
        if (world.PinnedToScreen) return false;

        _dragHWnd = hWnd;
        (_dragStartMapX, _dragStartMapY) =
            (screenPoint.X - Location.X - InnerPadding,
             screenPoint.Y - Location.Y - InnerPadding);
        _dragOrigX = world.X;
        _dragOrigY = world.Y;
        return true;
    }

    /// <summary>Moves the dragged window while a Ctrl+Alt+LMB grab is active.</summary>
    public void DragWindowTo(Point screenPoint)
    {
        if (_dragHWnd == IntPtr.Zero) return;
        if (!_canvas.Windows.TryGetValue(_dragHWnd, out var world) || !_hasTransform)
        {
            EndDrag();
            return;
        }

        // Map pixels are uniform-scale world deltas; mirror the overview's
        // "screen delta / zoom" move math in map space.
        double dx = (screenPoint.X - Location.X - InnerPadding - _dragStartMapX) / _transform.Scale;
        double dy = (screenPoint.Y - Location.Y - InnerPadding - _dragStartMapY) / _transform.Scale;
        _canvas.SetWindow(_dragHWnd, _dragOrigX + dx, _dragOrigY + dy, world.W, world.H);
        _wm?.ReprojectWindow(_dragHWnd);
        NotifyCanvasChanged();
    }

    public void EndWindowDrag()
    {
        if (_dragHWnd != IntPtr.Zero) EndDrag();
    }

    private void EndDrag() => _dragHWnd = IntPtr.Zero;

    /// <summary>
    /// Topmost window under a client point, resolved through the last drawn
    /// transform. _orderedWindows is z-order descending, so first hit wins.
    /// </summary>
    private IntPtr HitTestWindow(int clientX, int clientY)
    {
        if (!_hasTransform || _transform.Scale <= 0) return IntPtr.Zero;
        var (wx, wy) = _transform.ToWorld(clientX - InnerPadding, clientY - InnerPadding);
        foreach (var (hWnd, rect) in _orderedWindows)
        {
            if (wx >= rect.X && wx < rect.X + rect.W &&
                wy >= rect.Y && wy < rect.Y + rect.H)
                return hWnd;
        }
        return IntPtr.Zero;
    }

    private void RebuildSnapshot()
    {
        _orderedWindows.Clear();
        foreach (var kv in _canvas.Windows)
        {
            // Pinned windows are included deliberately. They stop being
            // reprojected, so on screen they sit still while everything else
            // moves — and while they were hidden here there was no way to tell a
            // pinned window from a broken one. The renderer draws them red.
            if (kv.Value.State == CanvasDesktop.WindowState.Normal)
                _orderedWindows.Add((kv.Key, kv.Value));
        }
        _orderedWindows.Sort(ZOrderDescending);

        _snapshot.Clear();
        foreach (var (hWnd, rect) in _orderedWindows)
            _snapshot.Add(new MinimapWindow(rect, _iconSlots.SlotFor(hWnd),
                _audio != null && _audio.HighlightedWindows.Contains(hWnd)));

        var primary = _screens.PrimaryBounds;
        var viewport = _canvas.GetViewport(primary.Width, primary.Height);

        // Zone tracking runs before the frame is built: a fresh space switch
        // widens the frame to cover every zone so the jump reads on the map.
        List<MinimapZone>? zones = null;
        int activeSlot = 0;
        if (_workspaces != null)
        {
            // The zone holding the viewport center reads as "current".
            double cx = viewport.x + viewport.w / 2;
            double cy = viewport.y + viewport.h / 2;

            zones = new List<MinimapZone>(WorkingSpaces.SlotCount);
            for (int slot = 1; slot <= WorkingSpaces.SlotCount; slot++)
            {
                var z = _workspaces.Zone(slot);
                bool active = cx >= z.X && cx < z.X + z.W && cy >= z.Y && cy < z.Y + z.H;
                if (active) activeSlot = slot;
                zones.Add(new MinimapZone(z.X, z.Y, z.W, z.H, active));
            }

            if (_lastActiveZoneSlot != 0 && activeSlot != 0 && activeSlot != _lastActiveZoneSlot)
            {
                _zoneSwitchedAtUtc = DateTime.UtcNow;
                _zoneHoldTimer?.Start();
            }
            if (activeSlot != 0) _lastActiveZoneSlot = activeSlot;
        }

        // Neighborhood frame, not fit-all: a shade-parked window 100k world
        // px below used to shrink the whole map to a postage stamp.
        var windowRects = new List<(double x, double y, double w, double h)>(_orderedWindows.Count);
        foreach (var (_, rect) in _orderedWindows)
            windowRects.Add((rect.X, rect.Y, rect.W, rect.H));
        var extents = MinimapFramePolicy.NearExtents(
            viewport, windowRects, MinimapFramePolicy.NearMarginWorldPx);

        bool zoneHoldActive = zones != null &&
            DateTime.UtcNow - _zoneSwitchedAtUtc < TimeSpan.FromMilliseconds(MinimapFramePolicy.ZoneSwitchHoldMs);
        if (zoneHoldActive)
        {
            var zoneRects = new List<(double x, double y, double w, double h)>(zones!.Count);
            foreach (MinimapZone z in zones)
                zoneRects.Add((z.X, z.Y, z.W, z.H));
            extents = MinimapFramePolicy.WithZones(extents, zoneRects);
        }

        _monitors.Clear();
        foreach (var b in _screens.AllBounds)
            _monitors.Add(new MinimapMonitor(b.X, b.Y, b.Width, b.Height));

        _markers.Clear();
        if (_positions != null)
        {
            foreach (CameraPoint bookmark in _positions.Bookmarks.Values)
                _markers.Add(new MinimapMarker(bookmark.X, bookmark.Y, 0));
            CameraPoint home = _positions.Home;
            _markers.Add(new MinimapMarker(home.X, home.Y, 1));
        }

        _ghosts.Clear();
        if (_suspend != null)
        {
            // Suspended entries store the screen rect they held; convert under
            // the current camera — the same landing spot ConsumeMatch uses.
            foreach (SuspendedWindowEntry entry in _suspend.Entries)
            {
                var (gx, gy) = _canvas.ScreenToWorld(entry.Rect.X, entry.Rect.Y);
                var (gw, gh) = _canvas.ScreenToWorldSize(entry.Rect.W, entry.Rect.H);
                _ghosts.Add(new MinimapGhost(gx, gy, gw, gh));
            }
        }

        // Mirrors the renderer's frame inputs exactly, so hit-testing and drag
        // deltas agree with the mapping that produced the drawn rects.
        _frameExtras.Clear();
        foreach (MinimapMonitor m in _monitors)
            _frameExtras.Add((m.X, m.Y, m.W, m.H));
        foreach (MinimapGhost g in _ghosts)
            _frameExtras.Add((g.X, g.Y, g.W, g.H));
        _hasTransform = MinimapMapTransform.TryCreate(
            viewport, extents,
            _frameExtras.Count > 0 ? _frameExtras : null,
            MapWidth, MapHeight, out _transform);

        _renderer.UpdateSnapshot(_snapshot, zones, extents, viewport,
            _monitors, _markers, _ghosts, _canvas.ActiveClusterRects);
    }

    private void EnsureRendererInitialized()

    {
        if (_rendererInitialized) return;
        _ = Handle; // force HWND
        MinimapRenderer.CompileShaders();
        _rendererInitialized = _renderer.Initialize(Handle, Width, Height,
            mapOriginX: InnerPadding, mapOriginY: InnerPadding, mapW: MapWidth, mapH: MapHeight);
        if (_rendererInitialized)
        {
            _renderer.OnFrameTick = OnRendererFrameTick;
            _renderer.StartThread();
        }
    }

    /// <summary>
    /// Render-thread tick. Coalesces into a single pending BeginInvoke — the
    /// UI handler recomputes the target so it isn't stale if the UI was busy.
    /// </summary>
    private void OnRendererFrameTick()
    {
        if (_rendererDisposed || IsDisposed || !IsHandleCreated) return;
        if (Interlocked.Exchange(ref _fadeUpdateQueued, 1) != 0) return;
        try
        {
            BeginInvoke(_applyFadeOnUi);
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _fadeUpdateQueued, 0);
        }
    }

    private void ApplyFadeOnUi()
    {
        _fadeUpdateQueued = 0;
        if (IsDisposed) return;

        // Interactive mode and pinned maps never fade or hide: the user is
        // actively using them, or asked for the map to stay put.
        if (_interactive || _pinned)
        {
            if (Opacity != MapOpacity)
            {
                Opacity = MapOpacity;
                _lastAppliedOpacity = MapOpacity;
            }
            return;
        }

        long elapsed = Environment.TickCount64 - _touchTicks;
        double fadeProgress = Math.Clamp((elapsed - _fadeHoldMs) / (double)FadeMs, 0.0, 1.0);
        double target = MapOpacity * (1.0 - fadeProgress);

        if (target > 0.0 && Math.Abs(target - _lastAppliedOpacity) < OpacityQuantum) return;

        _lastAppliedOpacity = target;
        if (target <= 0.0)
        {
            if (Visible) Hide();
            _renderer.Stop();
        }
        else
        {
            Opacity = target;
        }
    }

    private void PositionOnScreen()
    {
        var screen = _screens.PrimaryWorkingArea;
        Location = new Point(
            screen.Right - Width - ScreenMargin,
            screen.Bottom - Height - ScreenMargin
        );
    }

    private void OnCanvasWindowVisualChanged(IntPtr _) => NotifyCanvasChanged();

    private void OnCanvasFrontChanged(IntPtr _) => RefreshSnapshotIfVisible();

    // Cluster membership changes during Alt+drag gestures; refresh highlights
    // without waking a hidden minimap, same policy as FrontChanged.
    private void OnSnapVisualsChanged() => RefreshSnapshotIfVisible();

    // Audio highlight membership changes (step 17): same no-wake policy.
    private void OnAudioHighlightChanged() => RefreshSnapshotIfVisible();

    private void OnCanvasWindowRemoved(IntPtr hWnd) => _iconSlots.Forget(hWnd);

    private void DetachSubscriptions()
    {
        if (_subscriptionsDetached) return;
        _subscriptionsDetached = true;

        _canvas.CameraChanged -= NotifyCanvasChanged;
        _canvas.CollapseChanged -= OnCanvasWindowVisualChanged;
        _canvas.MaximizeChanged -= OnCanvasWindowVisualChanged;
        _canvas.PinnedChanged -= OnCanvasWindowVisualChanged;
        _canvas.FrontChanged -= OnCanvasFrontChanged;
        _canvas.SnapVisualsChanged -= OnSnapVisualsChanged;
        _canvas.WindowRemoved -= OnCanvasWindowRemoved;
        _input.DragStarted -= BringToFront;
        _desktops.AfterStateLoaded -= NotifyCanvasChanged;
        if (_workspaces != null)
        {
            _workspaces.ZonesChanged -= NotifyCanvasChanged;
            _workspaces.WindowMovedToZone -= OnWorkspaceWindowMoved;
        }
        if (_audio != null)
            _audio.HighlightChanged -= OnAudioHighlightChanged;
    }

    private void DisposeRenderer()
    {
        if (_rendererDisposed) return;
        _rendererDisposed = true;
        _renderer.OnFrameTick = null;
        _renderer.Dispose();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            return;
        }

        DetachSubscriptions();
        DisposeRenderer();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DetachSubscriptions();
            DisposeRenderer();
            _zoneHoldTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
