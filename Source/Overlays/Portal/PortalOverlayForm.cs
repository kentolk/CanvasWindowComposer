using System;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// One live PiP portal window (step 18): a borderless TopMost form whose
/// client area hosts a DWM thumbnail of the source window — DWM composites
/// the content at native FPS, the form never copies pixels. Interactive mode
/// (default): drag moves the portal and snaps flush to a monitor corner when
/// released within 5px of one; dragging the right/bottom edge resizes;
/// double-click glides the camera to the real window; MMB or the × chip
/// closes the portal only. Click-through mode flips WS_EX_TRANSPARENT
/// (minimap pattern) so clicks reach the windows underneath.
/// </summary>
internal sealed class PortalOverlayForm : Form
{
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int ResizeBorderPx = 8;
    private const int ResizeMinWidth = 120;
    private const int ResizeMinHeight = 80;
    private const int CloseChipSize = 22;
    private const int CloseChipMargin = 4;

    private readonly IntPtr _sourceHWnd;
    private readonly IScreens _screens;
    // Crop already converted to source-window coordinates (rcSource space).
    private readonly ScreenRect? _sourceCrop;
    private readonly Action<IntPtr> _flyToSource;
    private Action<PortalOverlayForm>? _closed;
    private readonly Label _closeChip;

    private nint _thumb;
    private bool _thumbRegistered;
    private bool _interactive = true;

    private bool _dragging;
    private bool _resizing;
    private bool _moved;
    private Point _gestureOrigin;
    private Rectangle _gestureBounds;

    public IntPtr SourceHWnd => _sourceHWnd;

    /// <summary>False when DwmRegisterThumbnail failed (source died early).</summary>
    public bool ThumbnailRegistered => _thumbRegistered;

    public PortalOverlayForm(IntPtr sourceHWnd, ScreenRect placement, ScreenRect? sourceCrop,
        IScreens screens, Action<IntPtr> flyToSource, Action<PortalOverlayForm> closed)
    {
        _sourceHWnd = sourceHWnd;
        _sourceCrop = sourceCrop;
        _screens = screens;
        _flyToSource = flyToSource;
        _closed = closed;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = OverlayPalette.SurfacePanel;
        Opacity = OverlayPalette.OpacityFor(PortalLayout.ClampOpacity(PortalLayout.DefaultOpacity));
        Bounds = new Rectangle(placement.X, placement.Y, placement.Width, placement.Height);

        _closeChip = new Label
        {
            Text = "×",
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            ForeColor = OverlayPalette.TextBright,
            BackColor = OverlayPalette.SurfaceControl,
            TextAlign = ContentAlignment.MiddleCenter,
            Cursor = Cursors.Hand,
        };
        _closeChip.Click += (_, _) => RequestClose();
        _closeChip.SetBounds(Width - CloseChipSize - CloseChipMargin, CloseChipMargin,
            CloseChipSize, CloseChipSize);
        Controls.Add(_closeChip);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        HRESULT hr = PInvoke.DwmRegisterThumbnail((HWND)Handle, (HWND)_sourceHWnd, out nint thumb);
        if (hr.Failed)
        {
            // The source died between target selection and handle creation.
            // ThumbnailRegistered stays false; the manager closes us after Show.
            return;
        }

        _thumb = thumb;
        _thumbRegistered = true;
        PushThumbnail();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _thumbRegistered)
        {
            PInvoke.DwmUnregisterThumbnail(_thumb);
            _thumbRegistered = false;
        }
        base.Dispose(disposing);
        if (disposing)
            _closeChip.Font?.Dispose(); // the form owns the font it assigned
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // The ctor's Bounds setter fires this before _closeChip is constructed.
        _closeChip?.SetBounds(Width - CloseChipSize - CloseChipMargin, CloseChipMargin,
            CloseChipSize, CloseChipSize);
        PushThumbnail();
    }

    /// <summary>Interactive mode off flips WS_EX_TRANSPARENT (click-through).</summary>
    public void SetInteractive(bool interactive)
    {
        _interactive = interactive;
        ApplyClickThroughStyle();
    }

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

    /// <summary>Close request from inside the form (× chip or MMB): the manager disposes.</summary>
    private void RequestClose() => _closed?.Invoke(this);

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!_interactive) return;

        if (e.Button == MouseButtons.Middle)
        {
            RequestClose();
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        // Double-click anywhere outside the resize zone flies the camera to
        // the real window instead of starting a drag.
        if (e.Clicks == 2 && !IsResizeZone(e.Location))
        {
            _flyToSource(_sourceHWnd);
            return;
        }

        _gestureOrigin = Cursor.Position;
        _gestureBounds = Bounds;
        _moved = false;
        _resizing = IsResizeZone(e.Location);
        _dragging = !_resizing;
        Capture = true;
    }

    private bool IsResizeZone(Point clientLocation) =>
        clientLocation.X >= Width - ResizeBorderPx || clientLocation.Y >= Height - ResizeBorderPx;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_interactive || (!_dragging && !_resizing)) return;

        Point delta = new(Cursor.Position.X - _gestureOrigin.X, Cursor.Position.Y - _gestureOrigin.Y);
        if (delta.X != 0 || delta.Y != 0) _moved = true;

        if (_dragging)
            Bounds = new Rectangle(_gestureBounds.X + delta.X, _gestureBounds.Y + delta.Y,
                _gestureBounds.Width, _gestureBounds.Height);
        else
            Bounds = new Rectangle(_gestureBounds.X, _gestureBounds.Y,
                Math.Max(ResizeMinWidth, _gestureBounds.Width + delta.X),
                Math.Max(ResizeMinHeight, _gestureBounds.Height + delta.Y));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        bool wasDragging = _dragging;
        _dragging = _resizing = false;
        Capture = false;

        if (wasDragging && _moved)
            SnapToMonitorCorner();
    }

    /// <summary>
    /// After a drag, snap flush to whichever monitor corner the portal centre
    /// sits on, when it ended within 5px of that corner.
    /// </summary>
    private void SnapToMonitorCorner()
    {
        var current = new ScreenRect(Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height);
        int cx = current.X + current.Width / 2;
        int cy = current.Y + current.Height / 2;

        foreach (var monitor in _screens.AllBounds)
        {
            if (cx < monitor.X || cx >= monitor.Right || cy < monitor.Y || cy >= monitor.Bottom)
                continue;

            ScreenRect snapped = PortalLayout.SnapToCorner(current, monitor);
            if (snapped.X != current.X || snapped.Y != current.Y)
                Bounds = new Rectangle(snapped.X, snapped.Y, snapped.Width, snapped.Height);
            return;
        }
    }

    private void PushThumbnail()
    {
        if (!_thumbRegistered) return;

        var props = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = PInvoke.DWM_TNP_RECTDESTINATION | PInvoke.DWM_TNP_VISIBLE,
            rcDestination = new RECT { left = 0, top = 0, right = ClientRectangle.Width, bottom = ClientRectangle.Height },
            fVisible = true,
        };

        if (_sourceCrop is ScreenRect crop)
        {
            props.dwFlags |= PInvoke.DWM_TNP_RECTSOURCE;
            props.rcSource = new RECT { left = crop.X, top = crop.Y, right = crop.X + crop.Width, bottom = crop.Y + crop.Height };
        }

        PInvoke.DwmUpdateThumbnailProperties(_thumb, props);
    }
}