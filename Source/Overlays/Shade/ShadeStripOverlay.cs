using System;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// The chrome of a shaded window (step 21): a compact, non-activating plate
/// over the shaded window's home spot — process icon, title and an expand
/// button (a double-click on the plate works too). The plate is also
/// draggable: moving it moves where the window will appear on expand. The
/// plate never takes focus (WS_EX_NOACTIVATE), so the shaded window
/// underneath keeps the keyboard, and it is NOT click-through: the button
/// has to receive clicks.
/// </summary>
internal sealed class ShadeStripOverlay : Form
{
    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int MinWidthPx = 160;
    private const int ButtonWidthPx = 62;
    private const int ButtonHeightPx = 24;
    private const int MarginPx = 6;

    private readonly Label _titleLabel = new();
    private readonly Button _expandButton = new();
    private readonly PictureBox _iconBox = new();

    /// <summary>Raised when the user asks for the window back at full size.</summary>
    public event Action? ExpandRequested;

    /// <summary>Raised while the plate is dragged, with its new screen position.</summary>
    public event Action<Point>? PlateMoved;

    private bool _dragging;
    private Point _dragAnchorCursor;
    private Point _dragAnchorLocation;

    public ShadeStripOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        // WinForms rejects an alpha-carrying BackColor on sight; the slightly
        // translucent plate look comes from Form.Opacity instead.
        BackColor = OverlayPalette.SurfaceStrip;
        Opacity = OverlayPalette.OpacityFor(248d / 255d);
        Height = 34; // placeholder; PositionOn sets the configured strip height

        _iconBox.SizeMode = PictureBoxSizeMode.CenterImage;
        Controls.Add(_iconBox);

        _titleLabel.AutoSize = false;
        _titleLabel.ForeColor = OverlayPalette.TextPrimary;
        _titleLabel.Font = new Font("Segoe UI", 9f);
        _titleLabel.UseMnemonic = false;
        _titleLabel.TextAlign = ContentAlignment.MiddleLeft;
        Controls.Add(_titleLabel);

        _expandButton.Text = "expand";
        _expandButton.Font = new Font("Segoe UI", 8f);
        _expandButton.FlatStyle = FlatStyle.Flat;
        _expandButton.FlatAppearance.BorderColor = OverlayPalette.ButtonBorder;
        _expandButton.FlatAppearance.BorderSize = 1;
        _expandButton.BackColor = OverlayPalette.SurfaceButton;
        _expandButton.ForeColor = OverlayPalette.TextPrimary;
        _expandButton.Click += (_, _) => ExpandRequested?.Invoke();
        Controls.Add(_expandButton);

        MouseDoubleClick += (_, _) => ExpandRequested?.Invoke();

        // Dragging starts on the plate itself and on the icon/title children
        // (they swallow MouseDown, so the form never sees it); the expand
        // button keeps its own clicks. Double-click expands from every spot.
        Cursor = Cursors.SizeAll;
        MouseDown += OnPlateMouseDown;
        _iconBox.MouseDown += OnPlateMouseDown;
        _titleLabel.MouseDown += OnPlateMouseDown;
        _iconBox.MouseDoubleClick += (_, _) => ExpandRequested?.Invoke();
        _titleLabel.MouseDoubleClick += (_, _) => ExpandRequested?.Invoke();
    }

    private void OnPlateMouseDown(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _dragAnchorCursor = Cursor.Position;
        _dragAnchorLocation = Location;
        // Capture keeps the drag following the cursor outside the plate.
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        Location = new Point(
            _dragAnchorLocation.X + Cursor.Position.X - _dragAnchorCursor.X,
            _dragAnchorLocation.Y + Cursor.Position.Y - _dragAnchorCursor.Y);
        PlateMoved?.Invoke(Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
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
            // The fonts assigned to the children are owned by this form; a
            // strip lives and dies per shade/expand cycle, so the HFONTs
            // would otherwise leak with every toggle.
            _titleLabel.Font?.Dispose();
            _expandButton.Font?.Dispose();
        }
    }

    /// <summary>Shows the plate content for one shaded window. The caller owns <paramref name="icon"/>.</summary>
    public void SetContent(string title, Image? icon)
    {
        title ??= "";
        string text = title.Length <= 60 ? title : title.Substring(0, 59) + "...";
        _titleLabel.Text = text;
        _iconBox.Image = icon;
    }

    /// <summary>
    /// Lays the plate out over the window's screen rect at the configured
    /// strip height; children are positioned for the new size.
    /// </summary>
    public void PositionOn(Rectangle windowScreenRect, int stripHeight)
    {
        int height = Math.Max(1, stripHeight);
        int width = Math.Max(MinWidthPx, windowScreenRect.Width);
        Bounds = new Rectangle(windowScreenRect.X, windowScreenRect.Y, width, height);

        _iconBox.Bounds = new Rectangle(MarginPx, (height - 16) / 2, 16, 16);
        int buttonLeft = width - ButtonWidthPx - MarginPx;
        _expandButton.Bounds = new Rectangle(buttonLeft, (height - ButtonHeightPx) / 2, ButtonWidthPx, ButtonHeightPx);
        _titleLabel.Bounds = new Rectangle(MarginPx + 16 + 6, 0, Math.Max(0, buttonLeft - (MarginPx + 16 + 6) - 6), height);
    }
}