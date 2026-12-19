using System;
using System.Drawing;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// The minimap settings popup (Ctrl+Alt+RMB): pin toggle and fade time.
/// A small ordinary form - it takes focus so its controls work, and closes
/// itself when the user clicks anywhere else. Both edits apply live: pin
/// straight to the overlay, fade time through the config setter so
/// config.ini stays the source of truth.
/// </summary>
internal sealed class MinimapSettingsPopup : Form
{
    private readonly MinimapOverlay _minimap;
    private readonly IAppConfig _config;

    public MinimapSettingsPopup(MinimapOverlay minimap, IAppConfig config)
    {
        _minimap = minimap;
        _config = config;

        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        MaximizeBox = false;
        MinimizeBox = false;
        // The minimap itself is topmost; without this the popup opened
        // underneath every canvas window (user report: Ctrl+Alt+RMB popup
        // "appears below all windows").
        TopMost = true;
        Text = "Minimap";

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            AutoSize = true,
            Padding = new Padding(10),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var pinCheck = new CheckBox
        {
            Text = "Pinned (never fades)",
            AutoSize = true,
            Checked = minimap.Pinned,
        };
        pinCheck.CheckedChanged += (_, _) => _minimap.SetPinned(pinCheck.Checked);

        var holdLabel = new Label
        {
            Text = "Fade after (s):",
            AutoSize = true,
            Margin = new Padding(3, 6, 3, 3),
        };
        var holdSeconds = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 60,
            Value = Math.Clamp(_config.MinimapHoldSeconds, 0, 60),
            Margin = new Padding(3, 6, 3, 3),
            Width = 56,
        };
        holdSeconds.ValueChanged += (_, _) =>
        {
            int seconds = (int)holdSeconds.Value;
            _config.SetMinimapHoldSeconds(seconds);
            _minimap.FadeHoldMs = seconds * 1000L;
        };

        layout.Controls.Add(pinCheck, 0, 0);
        layout.SetColumnSpan(pinCheck, 2);
        layout.Controls.Add(holdLabel, 0, 1);
        layout.Controls.Add(holdSeconds, 1, 1);
        Controls.Add(layout);

        AutoSize = true;
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }
}