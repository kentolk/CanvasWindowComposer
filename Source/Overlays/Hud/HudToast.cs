using System;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Small grey translucent HUD notification at the bottom centre of the primary
/// working area - the feedback launcher commands lacked when they activated
/// (user request: "Suspend Front" and friends must say they fired). Borderless,
/// click-through and never activated: WS_EX_TRANSPARENT | WS_EX_NOACTIVATE |
/// WS_EX_TOOLWINDOW | WS_EX_TOPMOST. Translucency comes from Form.Opacity -
/// an alpha BackColor on a non-layered form throws on creation. Closes itself
/// after a short lifetime; the caller may close an earlier toast first.
/// </summary>
internal sealed class HudToast : Form
{
    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_TOPMOST = 0x8;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int PaddingXPx = 18;
    private const int PaddingYPx = 10;
    private const int BottomMarginPx = 24;
    private const int LifetimeMs = 2200;
    private const double ToastOpacity = 0.85;

    private readonly System.Windows.Forms.Timer _lifetime;

    public HudToast(string text)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = OverlayPalette.SurfaceToast;
        ForeColor = OverlayPalette.TextPrimary;
        Opacity = OverlayPalette.OpacityFor(ToastOpacity);

        var label = new Label
        {
            Text = text,
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Color.Transparent,
            ForeColor = ForeColor
        };
        Controls.Add(label);

        Size measured = TextRenderer.MeasureText(text, Font);
        Size = new Size(measured.Width + PaddingXPx * 2, measured.Height + PaddingYPx * 2);

        _lifetime = new System.Windows.Forms.Timer { Interval = LifetimeMs };
        _lifetime.Tick += OnLifetimeTick;
    }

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

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);

        var wa = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(
            wa.X + (wa.Width - Width) / 2,
            wa.Bottom - Height - BottomMarginPx);
        _lifetime.Start();
    }

    private void OnLifetimeTick(object? sender, EventArgs e)
    {
        _lifetime.Stop();
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _lifetime.Dispose();
        base.OnFormClosed(e);
    }
}