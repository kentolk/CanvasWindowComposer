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

    // Fade: hold full for HoldMs, then linear ramp to 0 over FadeMs. Driven on
    // the render thread via OnFrameTick; mirrors the overview's inertia tick.
    private const long HoldMs = 2000;
    private const long FadeMs = 500;
    private const double OpacityQuantum = 0.02;

    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_TOPMOST = 0x8;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly Canvas _canvas;
    private readonly IInputRouter _input;
    private readonly DesktopStateCache _desktops;
    private readonly IScreens _screens;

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

    private readonly IconSlotCache _iconSlots;
    private readonly WorkspaceManager? _workspaces;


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
        IWindowApi win32, IScreens? screens = null, WorkspaceManager? workspaces = null)
    {
        _canvas = canvas;
        _input = input;
        _desktops = desktops;
        _workspaces = workspaces;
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
        Opacity = MinimapOpacity;

        PositionOnScreen();

        canvas.CameraChanged       += NotifyCanvasChanged;
        canvas.CollapseChanged     += OnCanvasWindowVisualChanged;
        canvas.MaximizeChanged    += OnCanvasWindowVisualChanged;
        canvas.PinnedChanged      += OnCanvasWindowVisualChanged;
        canvas.FrontChanged       += OnCanvasFrontChanged;
        _input.DragStarted        += BringToFront;
        _desktops.AfterStateLoaded += NotifyCanvasChanged;
        canvas.WindowRemoved      += OnCanvasWindowRemoved;
        if (workspaces != null)
            workspaces.ZonesChanged += NotifyCanvasChanged;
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
            // tracks display changes without paying for it per frame.
            PositionOnScreen();
            Opacity = MinimapOpacity;
            _lastAppliedOpacity = MinimapOpacity;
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
            _snapshot.Add(new MinimapWindow(rect, _iconSlots.SlotFor(hWnd)));

        var primary = _screens.PrimaryBounds;
        var viewport = _canvas.GetViewport(primary.Width, primary.Height);

        List<MinimapZone>? zones = null;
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
                zones.Add(new MinimapZone(z.X, z.Y, z.W, z.H, active));
            }
        }

        _renderer.UpdateSnapshot(_snapshot, zones, _canvas.GetWorldExtents(), viewport);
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

        long elapsed = Environment.TickCount64 - _touchTicks;
        double fadeProgress = Math.Clamp((elapsed - HoldMs) / (double)FadeMs, 0.0, 1.0);
        double target = MinimapOpacity * (1.0 - fadeProgress);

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
        _canvas.WindowRemoved -= OnCanvasWindowRemoved;
        _input.DragStarted -= BringToFront;
        _desktops.AfterStateLoaded -= NotifyCanvasChanged;
        if (_workspaces != null)
            _workspaces.ZonesChanged -= NotifyCanvasChanged;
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
        }
        base.Dispose(disposing);
    }
}
