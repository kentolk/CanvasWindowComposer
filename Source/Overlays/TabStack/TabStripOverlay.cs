using System;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// The tab strip of a window stack (step 13): a compact, non-activating
/// tool window sitting above the active tab showing its icon, title, tab
/// position and a detach button. Unlike the pulse overlay this one is NOT
/// click-through — the wheel over it cycles tabs and the button detaches the
/// active window from the stack. It never takes focus (WS_EX_NOACTIVATE +
/// ShowWithoutActivation), so the window underneath keeps the keyboard.
/// </summary>
internal sealed class TabStripOverlay : Form
{
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEWHEEL = 0x020A;

    public const int StripHeightPx = 30;
    public const int StripWidthPx = 280;

    private readonly Label _titleLabel = new();
    private readonly Label _positionLabel = new();
    private readonly Button _detachButton = new();
    private readonly PictureBox _iconBox = new();

    /// <summary>Raised with +1/-1 per wheel notch over the strip.</summary>
    public event Action<int>? WheelScrolled;

    /// <summary>Raised when the detach button is clicked.</summary>
    public event Action? DetachClicked;

    public TabStripOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        // WinForms rejects an alpha-carrying BackColor on sight; the slightly
        // translucent plate look comes from Form.Opacity instead.
        BackColor = OverlayPalette.SurfaceStrip;
        Opacity = OverlayPalette.OpacityFor(248d / 255d);
        Width = StripWidthPx;
        Height = StripHeightPx;

        _iconBox.Bounds = new Rectangle(6, (StripHeightPx - 16) / 2, 16, 16);
        _iconBox.SizeMode = PictureBoxSizeMode.CenterImage;
        Controls.Add(_iconBox);

        _titleLabel.AutoSize = false;
        _titleLabel.Bounds = new Rectangle(28, 0, 170, StripHeightPx);
        _titleLabel.ForeColor = OverlayPalette.TextPrimary;
        _titleLabel.Font = new Font("Segoe UI", 9f);
        _titleLabel.UseMnemonic = false;
        Controls.Add(_titleLabel);

        _positionLabel.AutoSize = false;
        _positionLabel.Bounds = new Rectangle(200, 0, 40, StripHeightPx);
        _positionLabel.ForeColor = OverlayPalette.TextMuted;
        _positionLabel.Font = new Font("Segoe UI", 8f);
        _positionLabel.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(_positionLabel);

        _detachButton.Bounds = new Rectangle(244, 4, 32, StripHeightPx - 8);
        _detachButton.Text = "out";
        _detachButton.Font = new Font("Segoe UI", 7.5f);
        _detachButton.FlatStyle = FlatStyle.Flat;
        _detachButton.FlatAppearance.BorderColor = OverlayPalette.ButtonBorder;
        _detachButton.FlatAppearance.BorderSize = 1;
        _detachButton.BackColor = OverlayPalette.SurfaceButton;
        _detachButton.ForeColor = OverlayPalette.TextPrimary;
        _detachButton.Click += (_, _) => DetachClicked?.Invoke();
        Controls.Add(_detachButton);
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

    protected override bool ShowWithoutActivation => true;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            // The fonts assigned to the children are owned by this form —
            // dispose them once the HWND is gone.
            _titleLabel.Font?.Dispose();
            _positionLabel.Font?.Dispose();
            _detachButton.Font?.Dispose();
        }
    }

    /// <summary>
    /// Wheel is caught at the form level so it cycles tabs even when the
    /// cursor is over a child control (labels do not consume it; the small
    /// detach button does not scroll either).
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEWHEEL)
        {
            int delta = ((short)((int)m.WParam >> 16)) < 0 ? 1 : -1;
            WheelScrolled?.Invoke(delta);
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>
    /// Shows the strip content for the active tab. <paramref name="tabCount"/>
    /// and <paramref name="activeIndex"/> render as "n/m". The caller owns
    /// <paramref name="icon"/> (cached bitmaps are shared, never disposed here).
    /// </summary>
    public void SetContent(string title, Image? icon, int tabCount, int activeIndex)
    {
        title ??= "";
        _titleLabel.Text = title.Length <= 22 ? title : title.Substring(0, 21) + "...";
        _positionLabel.Text = tabCount > 0 ? $"{Math.Min(activeIndex + 1, tabCount)}/{tabCount}" : "";
        _iconBox.Image = icon;
    }

    /// <summary>
    /// Places the strip above the window's screen rect; when there is no room
    /// above (window at the top of the screen) it sits inside the window's
    /// top edge instead.
    /// </summary>
    public void PositionAbove(Rectangle windowScreenRect)
    {
        int y = windowScreenRect.Top - Height - 2;
        if (y < 0) y = windowScreenRect.Top + 2;
        Bounds = new Rectangle(windowScreenRect.Left, y, Width, Height);
    }
}