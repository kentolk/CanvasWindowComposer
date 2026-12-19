using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// The focus-pulse visual (step 19): a click-through, non-activating layered
/// form drawing a 2px hollow frame around the newly focused window. Black is
/// the color key, so everything inside the frame stays transparent and the
/// frame's own fade comes from the alpha baked into each paint. The target
/// window's styles are never touched.
/// </summary>
internal sealed class FocusPulseOverlay : Form
{
    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_TOPMOST = 0x8;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int FramePx = 2;

    private Color _frameColor = Color.FromArgb(255, 0x8A, 0xB4, 0xF8);
    private int _frameAlpha;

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

    protected override bool ShowWithoutActivation => true;

    public FocusPulseOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Color.Black; // the color key — see OnHandleCreated
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
            | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Key out the black background so only the 2px frame is visible.
        _ = PInvoke.SetLayeredWindowAttributes((HWND)Handle, new COLORREF(0), 255,
            LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_COLORKEY);
    }

    /// <summary>Places the frame on the window's current screen rect.</summary>
    public void PositionAt(Rectangle screenRect)
    {
        if (Bounds != screenRect) Bounds = screenRect;
    }

    /// <summary>Schedules the next paint with a new frame color/alpha.</summary>
    public void SetFrame(Color color, int alpha)
    {
        _frameColor = color;
        _frameAlpha = Math.Clamp(alpha, 0, 255);
        if (IsHandleCreated) Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // Hard edges on purpose: the color key must not fringe on blends.
        e.Graphics.SmoothingMode = SmoothingMode.None;
        if (_frameAlpha <= 0 || Width < FramePx * 2 || Height < FramePx * 2) return;

        using var brush = new SolidBrush(Color.FromArgb(_frameAlpha, _frameColor));
        e.Graphics.FillRectangle(brush, 0, 0, Width, FramePx);
        e.Graphics.FillRectangle(brush, 0, Height - FramePx, Width, FramePx);
        e.Graphics.FillRectangle(brush, 0, 0, FramePx, Height);
        e.Graphics.FillRectangle(brush, Width - FramePx, 0, FramePx, Height);
    }
}