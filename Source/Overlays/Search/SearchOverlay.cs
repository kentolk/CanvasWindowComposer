using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CanvasDesktop;

internal sealed class SearchOverlay : Form
{
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IInputRouter _input;
    private readonly IScreens _screens;
    private readonly WindowSearchService _searchService;
    private readonly TextBox _searchBox;
    private readonly Label _hintLabel;
    private readonly ListBox _resultsList;

    // Current search results
    private readonly List<SearchResult> _results = new();

    // Step 14: unified launcher mode. Exactly one of _results /
    // _launcherItems is populated at a time; ClearResults resets both.
    private readonly LauncherService? _launcher;
    private readonly IAppConfig? _launcherConfig;
    private readonly Action<LauncherItem>? _activateLauncherItem;
    private readonly IWindowApi? _win32;
    private readonly List<LauncherItem> _launcherItems = new();

    // Process icons for launcher rows, keyed by pid. Cleared on every open
    // like the search process cache, so stale icons and GDI handles do not
    // accumulate across sessions.
    private readonly Dictionary<uint, Bitmap?> _iconCacheByPid = new();

    // Alt-Tab style cycling. Engaged only when the Alt+S hotkey fires while the
    // overlay is ALREADY open, i.e. the user is holding Alt and tapping S. That
    // gate matters: opening with Alt+S and releasing Alt is the ordinary
    // type-to-search flow, and must not commit a selection on release.
    private const int AltReleasePollMs = 40;
    private const int KeyStateDownBit = 0x8000;
    private readonly Timer _altReleaseWatch;

    private const int WS_EX_TOOLWINDOW = 0x80;
    private const int WS_EX_TOPMOST = 0x8;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            return cp;
        }
    }

    private const string HintText = "Search windows...";
    private const string LauncherHintText = "Search windows, apps, places... (@ windows, : places, > commands)";
    private const int IconSizePx = 16;
    private const double OpacityIdle = 0.6;
    private const double OpacityActive = 0.92;
    private const int MaxVisibleResults = 5;
    private const float StandardDpi = 96f;

    // Base dimensions (scaled by DPI at construction)
    private const int FormWidthBase = 400;
    private const int FormBaseHeightBase = 42;
    private const int PaddingBase = 8;
    private const int ItemHeightBase = 28;
    private const int CornerRadiusBase = 12;
    private const int SearchBoxMarginX = 12;
    private const int SearchBoxMarginY = 10;
    private const int SearchBoxHeight = 26;
    private const int HintLabelMarginX = 14;
    private const int HintLabelMarginY = 13;
    private const float SearchBoxFontSize = 12f;
    private const float HintFontSize = 11f;
    private const float ResultFontSize = 10f;
    private const int ResultsListTopOffset = 2;
    private const int ResultTextPaddingX = 6;
    private const int ResultTextPaddingY = 4;
    private const int PinCheckSizeBase = 14;
    private const int PinCheckMarginLeftBase = 7;
    private const int PinCheckTextGapBase = 8;

    // DPI-scaled dimensions
    private readonly int _formWidth;
    private readonly int _formBaseHeight;
    private readonly int _padding;
    private readonly int _itemHeight;
    private readonly int _cornerRadius;
    private readonly int _pinCheckSize;
    private readonly int _pinCheckMarginLeft;
    private readonly int _pinCheckTextGap;

    public SearchOverlay(Canvas canvas, WindowManager wm, IWindowApi positioner, IInputRouter input,
        IScreens? screens = null, LauncherService? launcher = null, IAppConfig? config = null,
        Action<LauncherItem>? activateLauncherItem = null)
    {
        _canvas = canvas;
        _wm = wm;
        _input = input;
        _screens = screens ?? WinFormsScreens.Instance;
        _searchService = new WindowSearchService(canvas, positioner);
        _win32 = positioner;
        _launcher = launcher;
        _launcherConfig = config;
        _activateLauncherItem = activateLauncherItem;
        _input.SearchHotkey += OnSearchHotkey;
        if (_launcher != null)
            _launcher.AppsIndexed += OnAppsIndexed;

        // Compute DPI scale factor
        float dpiScale;
        using (var g = Graphics.FromHwnd(IntPtr.Zero))
            dpiScale = g.DpiX / StandardDpi;

        int S(int px) => (int)(px * dpiScale);

        _formWidth = S(FormWidthBase);
        _formBaseHeight = S(FormBaseHeightBase);
        _padding = S(PaddingBase);
        _itemHeight = S(ItemHeightBase);
        _cornerRadius = S(CornerRadiusBase);
        _pinCheckSize = S(PinCheckSizeBase);
        _pinCheckMarginLeft = S(PinCheckMarginLeftBase);
        _pinCheckTextGap = S(PinCheckTextGapBase);

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = OverlayPalette.SurfacePanel;
        Size = new Size(_formWidth, _formBaseHeight);
        Opacity = OverlayPalette.OpacityFor(OpacityIdle);
        KeyPreview = true;

        _searchBox = new TextBox
        {
            Location = new Point(S(SearchBoxMarginX), S(SearchBoxMarginY)),
            Size = new Size(_formWidth - S(SearchBoxMarginX * 2), S(SearchBoxHeight)),
            Font = new Font("Segoe UI", SearchBoxFontSize * dpiScale),
            BackColor = OverlayPalette.SurfaceInput,
            ForeColor = OverlayPalette.TextBright,
            BorderStyle = BorderStyle.None
        };
        _searchBox.TextChanged += OnSearchChanged;
        Controls.Add(_searchBox);

        _hintLabel = new Label
        {
            Text = HintText,
            Location = new Point(S(HintLabelMarginX), S(HintLabelMarginY)),
            AutoSize = true,
            Font = new Font("Segoe UI", HintFontSize * dpiScale),
            ForeColor = OverlayPalette.TextHint,
            BackColor = OverlayPalette.SurfaceInput,
            Cursor = Cursors.IBeam
        };
        _hintLabel.Click += (_, _) => _searchBox.Focus();
        _hintLabel.Text = LauncherMode ? LauncherHintText : HintText;
        Controls.Add(_hintLabel);
        _hintLabel.BringToFront();

        _resultsList = new ListBox
        {
            Location = new Point(_padding, _formBaseHeight - S(ResultsListTopOffset)),
            Size = new Size(_formWidth - _padding * 2, 0),
            Font = new Font("Segoe UI", ResultFontSize * dpiScale),
            BackColor = OverlayPalette.SurfaceList,
            ForeColor = OverlayPalette.TextBright,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = _itemHeight
        };
        _resultsList.DrawItem += OnDrawItem;
        _resultsList.MouseClick += OnResultClick;
        Controls.Add(_resultsList);

        KeyDown += OnKeyDown;
        Deactivate += (_, _) => HideOverlay();

        // Polled rather than driven off KeyUp: the overlay is shown while Alt is
        // already physically down, so it never sees the matching keydown, and if
        // focus drifts it would never see the keyup either — leaving the overlay
        // stuck open waiting for a release that never arrives.
        _altReleaseWatch = new Timer { Interval = AltReleasePollMs };
        _altReleaseWatch.Tick += OnAltReleaseTick;

        ApplyRoundedRegion();
    }

    /// <summary>
    /// Launcher mode is on when a LauncherService was supplied and the config
    /// flag has not disabled it. Off, the overlay keeps its legacy
    /// windows-only behavior untouched.
    /// </summary>
    private bool LauncherMode => _launcher != null && (_launcherConfig?.EnableFuzzyLauncher ?? true);

    private int ItemCount => LauncherMode ? _launcherItems.Count : _results.Count;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _input.SearchHotkey -= OnSearchHotkey;
            if (_launcher != null)
                _launcher.AppsIndexed -= OnAppsIndexed;
            foreach (var bmp in _iconCacheByPid.Values)
                bmp?.Dispose();
            _iconCacheByPid.Clear();
            _altReleaseWatch.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            // The fonts assigned to the children are owned by this form —
            // dispose them once the HWND is gone.
            _searchBox.Font?.Dispose();
            _hintLabel.Font?.Dispose();
            _resultsList.Font?.Dispose();
        }
    }

    private void ApplyRoundedRegion()
    {
        HRGN rgn = PInvoke.CreateRoundRectRgn(0, 0, Width, Height, _cornerRadius, _cornerRadius);
        if (rgn == (HRGN)IntPtr.Zero) return;

        try
        {
            // Region.FromHrgn copies the GDI region rather than taking ownership,
            // so the handle we created is ours to delete. OnResize runs on every
            // result-list height change (i.e. most keystrokes), so skipping this
            // leaks a GDI object per keystroke.
            Region? previous = Region;
            Region = Region.FromHrgn((IntPtr)rgn.Value);
            previous?.Dispose();
        }
        finally
        {
            PInvoke.DeleteObject((HGDIOBJ)rgn.Value);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ApplyRoundedRegion();
    }

    private void UpdateHintVisibility()
    {
        bool empty = string.IsNullOrEmpty(_searchBox.Text);
        _hintLabel.Visible = empty;
        Opacity = OverlayPalette.OpacityFor(empty ? OpacityIdle : OpacityActive);
    }

    private void OnSearchHotkey()
    {
        // No DisableSearch check needed: when the flag is set, Win32InputRouter
        // never registers Alt+S, so this handler never fires.
        if (!Visible)
        {
            Toggle();
            return;
        }

        // Already open and the hotkey fired again — the user is tapping S with
        // Alt still held. Advance the highlight and start watching for the
        // release that commits it. RegisterHotKey consumes the combination
        // globally, so the "s" never reaches the search box.
        AdvanceSelection();
        _altReleaseWatch.Start();
    }

    /// <summary>Next index with wrap-around; -1 when there is nothing to select.</summary>
    internal static int NextIndex(int current, int count)
    {
        if (count <= 0) return -1;
        int next = current + 1;
        return next >= count ? 0 : next;
    }

    private void AdvanceSelection()
    {
        int next = NextIndex(_resultsList.SelectedIndex, _resultsList.Items.Count);
        if (next < 0) return;
        _resultsList.SelectedIndex = next;
        Opacity = OverlayPalette.OpacityFor(OpacityActive);
    }

    private void OnAltReleaseTick(object? sender, EventArgs e)
    {
        if (IsAltDown()) return;

        StopCycling();
        SelectCurrent();
    }

    private static bool IsAltDown()
    {
        return (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_MENU) & KeyStateDownBit) != 0;
    }

    /// <summary>Leave cycling mode. The timer running IS the cycling state.</summary>
    private void StopCycling()
    {
        _altReleaseWatch.Stop();
    }

    private IntPtr _foregroundAtOpen;

    /// <summary>
    /// The window that was in the foreground when the overlay opened. Launcher
    /// commands acting on "the front window" (Suspend Front) must use this:
    /// by the time a command runs, the overlay itself is the foreground.
    /// </summary>
    public IntPtr ForegroundWindowAtOpen => _foregroundAtOpen;

    /// <summary>
    /// Handle of the highlighted search result, or Zero when the overlay is
    /// closed, in launcher mode, or nothing is highlighted. Read by the
    /// hold-to-peek hotkey (step 16) — the peek never closes the search.
    /// </summary>
    public IntPtr SelectedWindowHWnd
    {
        get
        {
            if (!Visible || LauncherMode) return IntPtr.Zero;
            int idx = _resultsList.SelectedIndex;
            return idx >= 0 && idx < _results.Count ? _results[idx].HWnd : IntPtr.Zero;
        }
    }


    public void Toggle()
    {
        if (Visible)
        {
            HideOverlay();
        }
        else
        {
            _searchBox.Text = "";
            ClearResults();
            _resultsList.Size = new Size(_resultsList.Width, 0);
            Size = new Size(_formWidth, _formBaseHeight);
            _hintLabel.Visible = true;
            Opacity = OverlayPalette.OpacityFor(OpacityIdle);
            _searchService.ClearCache();
            _launcher?.ClearCache();

            foreach (var bmp in _iconCacheByPid.Values)
                bmp?.Dispose();
            _iconCacheByPid.Clear();

            var screen = _screens.PrimaryWorkingArea;
            Location = new Point(
                screen.X + (screen.Width - Width)   / 2, // center horizontally
                screen.Y + (screen.Height - Height) / 3  // upper third, Spotlight-style
            );

            if (LauncherMode)
                PopulateLauncher(_launcher!.DefaultItems());
            else
                PopulateResults(_searchService.GetRecentWindows());

            // Capture the real foreground window BEFORE Show()/Activate():
            // the overlay becomes the foreground itself, and launcher
            // commands that act on "the front window" (Suspend Front) would
            // otherwise read the overlay's own HWND and find nothing to do.
            _foregroundAtOpen = PInvoke.GetForegroundWindow();

            Show();
            Activate();
            _searchBox.Focus();
        }
    }

    private void HideOverlay()
    {
        StopCycling();
        Hide();
    }


    private void OnSearchChanged(object? sender, EventArgs e)
    {
        UpdateHintVisibility();

        string query = _searchBox.Text.Trim();
        ClearResults();

        if (LauncherMode)
        {
            // Query handles the empty case (recent windows) and the '@'/':'/'>'
            // filter prefixes internally.
            PopulateLauncher(_launcher!.Query(query));
            return;
        }

        if (query.Length == 0)
        {
            PopulateResults(_searchService.GetRecentWindows());
            return;
        }

        PopulateResults(_searchService.Search(query));
    }

    private void ClearResults()
    {
        _results.Clear();
        _launcherItems.Clear();
        _resultsList.Items.Clear();
    }

    private void PopulateResults(List<SearchResult> results)
    {
        foreach (var r in results)
        {
            _results.Add(r);
            _resultsList.Items.Add(r.Display);
        }

        UpdateResultsLayout();

        if (_resultsList.Items.Count > 0)
            _resultsList.SelectedIndex = 0;
    }

    private void PopulateLauncher(List<LauncherItem> items)
    {
        foreach (var item in items)
        {
            _launcherItems.Add(item);
            _resultsList.Items.Add(DescribeLauncherItem(item));
        }

        UpdateResultsLayout();

        if (_resultsList.Items.Count > 0)
            _resultsList.SelectedIndex = 0;
    }

    private static string DescribeLauncherItem(LauncherItem item) =>
        string.IsNullOrEmpty(item.Subtitle) ? item.Display : $"{item.Display}  ·  {item.Subtitle}";

    /// <summary>
    /// Re-populate after the background Start Menu scan finished. Runs on the
    /// UI thread (LauncherService posts through its SynchronizationContext).
    /// </summary>
    private void OnAppsIndexed()
    {
        if (!LauncherMode || !Visible) return;

        string query = _searchBox.Text.Trim();
        ClearResults();
        PopulateLauncher(_launcher!.Query(query));
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape:
                HideOverlay();
                e.SuppressKeyPress = true;
                break;

            case Keys.Down:
                if (_resultsList.Items.Count > 0)
                {
                    _resultsList.SelectedIndex = Math.Min(_resultsList.SelectedIndex + 1, _resultsList.Items.Count - 1);
                    Opacity = OverlayPalette.OpacityFor(OpacityActive);
                }
                e.SuppressKeyPress = true;
                break;

            case Keys.Up:
                if (_resultsList.Items.Count > 0)
                {
                    _resultsList.SelectedIndex = Math.Max(_resultsList.SelectedIndex - 1, 0);
                    Opacity = OverlayPalette.OpacityFor(OpacityActive);
                }
                e.SuppressKeyPress = true;
                break;

            case Keys.Enter:
                SelectCurrent();
                e.SuppressKeyPress = true;
                break;

            case Keys.Space:
                // Ctrl+Space only. The form sets KeyPreview, so handling a bare
                // Space here ran before the search box ever saw it and swallowed
                // it via SuppressKeyPress — a query containing a space could not
                // be typed, and each space silently pinned the highlighted
                // window instead. Pinned windows are skipped by reprojection, so
                // the victim then sat fixed on screen while the canvas moved
                // around it, looking like it was stuck on top of everything.
                if (!e.Control) break;
                TogglePinnedAt(_resultsList.SelectedIndex);
                Opacity = OverlayPalette.OpacityFor(OpacityActive);
                e.SuppressKeyPress = true;
                break;

        }
    }

    private void OnResultClick(object? sender, MouseEventArgs e)
    {
        int idx = _resultsList.IndexFromPoint(e.Location);
        if (idx >= 0 && idx < ItemCount && LauncherCanPinAt(idx) && GetPinCheckBounds(idx).Contains(e.Location))
        {
            TogglePinnedAt(idx);
            Opacity = OverlayPalette.OpacityFor(OpacityActive);
            return;
        }

        SelectCurrent();
    }

    private void SelectCurrent()
    {
        int idx = _resultsList.SelectedIndex;
        if (idx < 0 || idx >= ItemCount)
            return;

        if (LauncherMode)
        {
            var item = _launcherItems[idx];
            if (item.Kind == LauncherItemKind.Window)
            {
                ActivateWindow(item.HWnd, default);
                HideOverlay();
                return;
            }

            _activateLauncherItem?.Invoke(item);
            HideOverlay();
            return;
        }

        ActivateWindow(_results[idx].HWnd, _results[idx].World);
        HideOverlay();
    }

    private void ActivateWindow(IntPtr hWnd, WorldRect fallbackWorld)
    {
        HWND h = (HWND)hWnd;

        RestoreOrShowWindow(hWnd);

        // Register into canvas if not already tracked
        if (!_canvas.HasWindow(hWnd))
            _wm.RegisterWindow(hWnd);

        // Re-read world position; the fallback only matters for a window that
        // was just registered and still has no canvas rect.
        if (!_canvas.Windows.TryGetValue(hWnd, out var world))
            world = fallbackWorld;

        PInvoke.SetForegroundWindow(h);

        if (_canvas.IsPinnedToScreen(hWnd))
            return;

        CanvasNavigation.CenterOnWindow(_canvas, _screens, world);
        _canvas.Commit();
    }

    private bool LauncherCanPinAt(int idx) =>
        !LauncherMode || (idx < _launcherItems.Count && _launcherItems[idx].Kind == LauncherItemKind.Window);

    private void TogglePinnedAt(int idx)
    {
        if (idx < 0 || idx >= ItemCount || !LauncherCanPinAt(idx))
            return;

        var hWnd = LauncherMode ? _launcherItems[idx].HWnd : _results[idx].HWnd;
        bool nextPinned = !_canvas.IsPinnedToScreen(hWnd);
        _wm.SetWindowPinnedToScreen(hWnd, nextPinned);
        _resultsList.Invalidate(_resultsList.GetItemRectangle(idx));
    }

    private void UpdateResultsLayout()
    {
        int listHeight = Math.Min(ItemCount, MaxVisibleResults) * _itemHeight;
        _resultsList.Size = new Size(_resultsList.Width, listHeight);

        Size = new Size(_formWidth, _formBaseHeight + listHeight + _padding / 2);
    }

    private static void RestoreOrShowWindow(IntPtr hWnd)
    {
        HWND h = (HWND)hWnd;
        int style = PInvoke.GetWindowLong(h, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        if ((style & (int)WINDOW_STYLE.WS_MINIMIZE) != 0)
            PInvoke.ShowWindow(h, SHOW_WINDOW_CMD.SW_RESTORE);
        else if (!PInvoke.IsWindowVisible(h))
            PInvoke.ShowWindow(h, SHOW_WINDOW_CMD.SW_SHOW);
    }

    private void OnDrawItem(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;

        bool selected = (e.State & DrawItemState.Selected) != 0;
        var bgColor = selected ? Color.FromArgb(60, 80, 160) : OverlayPalette.SurfaceList;

        using var bgBrush = new SolidBrush(bgColor);
        e.Graphics.FillRectangle(bgBrush, e.Bounds);

        int textLeft = e.Bounds.X + _pinCheckMarginLeft + _pinCheckSize + _pinCheckTextGap;

        if (LauncherMode)
        {
            if (e.Index < _launcherItems.Count)
                textLeft = DrawLauncherDecoration(e.Graphics, e.Index, e.Bounds, textLeft);
        }
        else if (e.Index < _results.Count)
            DrawPinCheckBox(e.Graphics, GetPinCheckBounds(e.Index), _canvas.IsPinnedToScreen(_results[e.Index].HWnd));

        string text = _resultsList.Items[e.Index]?.ToString() ?? "";
        using var textBrush = new SolidBrush(OverlayPalette.TextBright);
        e.Graphics.DrawString(text, e.Font!, textBrush,
            textLeft + ResultTextPaddingX, e.Bounds.Y + ResultTextPaddingY);
    }

    /// <summary>
    /// Launcher-row decoration in the pin-checkbox column: window rows keep
    /// the checkbox plus the process icon when one exists; every other kind
    /// gets its colored badge. Returns the x where the row text starts.
    /// </summary>
    private int DrawLauncherDecoration(Graphics g, int index, Rectangle bounds, int fallbackTextLeft)
    {
        var item = _launcherItems[index];
        Rectangle badge = GetPinCheckBounds(index);

        if (item.Kind == LauncherItemKind.Window)
        {
            DrawPinCheckBox(g, badge, _canvas.IsPinnedToScreen(item.HWnd));

            Bitmap? icon = GetWindowIcon(item.HWnd);
            if (icon == null) return fallbackTextLeft;

            int iconSize = Math.Min(badge.Height, IconSizePx);
            int x = badge.Right + _pinCheckTextGap;
            int y = bounds.Y + (bounds.Height - iconSize) / 2;
            g.DrawImage(icon, new Rectangle(x, y, iconSize, iconSize));
            return x + iconSize + _pinCheckTextGap / 2;
        }

        DrawKindBadge(g, badge, item.Kind);
        return badge.Right + _pinCheckTextGap;
    }

    private Bitmap? GetWindowIcon(IntPtr hWnd)
    {
        if (_win32 == null) return null;

        uint pid = _win32.GetWindowProcessId(hWnd);
        if (pid == 0) return null;

        if (_iconCacheByPid.TryGetValue(pid, out var cached))
            return cached;

        // Negative caching: a failed extraction is remembered so per-keystroke
        // redraws do not re-extract the same missing icon forever.
        Bitmap? bmp = null;
        byte[]? pixels = _win32.GetProcessIconBgra(pid, IconSizePx);
        if (pixels != null && pixels.Length == IconSizePx * IconSizePx * 4)
        {
            bmp = new Bitmap(IconSizePx, IconSizePx, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, IconSizePx, IconSizePx),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < IconSizePx; y++)
                    Marshal.Copy(pixels, y * IconSizePx * 4, data.Scan0 + y * data.Stride, IconSizePx * 4);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        _iconCacheByPid[pid] = bmp;
        return bmp;
    }

    private static void DrawKindBadge(Graphics g, Rectangle bounds, LauncherItemKind kind)
    {
        var (color, tag) = kind switch
        {
            LauncherItemKind.SuspendedApp => (Color.FromArgb(200, 140, 60), "gh"),
            LauncherItemKind.Bookmark => (Color.FromArgb(220, 180, 60), "bm"),
            LauncherItemKind.Workspace => (Color.FromArgb(80, 180, 220), "ws"),
            LauncherItemKind.Anchor => (Color.FromArgb(100, 200, 120), "an"),
            LauncherItemKind.Scene => (Color.FromArgb(230, 130, 170), "sc"),
            LauncherItemKind.App => (Color.FromArgb(170, 120, 220), "ap"),
            LauncherItemKind.Command => (Color.FromArgb(140, 150, 170), ">"),
            _ => (Color.FromArgb(90, 90, 90), "?"),
        };

        using (var fill = new SolidBrush(color))
            g.FillRectangle(fill, bounds);

        using var tagFont = new Font("Segoe UI", 7f, FontStyle.Bold);
        using var tagBrush = new SolidBrush(OverlayPalette.TextOnAccent);
        using var fmt = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString(tag, tagFont, tagBrush, bounds, fmt);
    }

    private Rectangle GetPinCheckBounds(int index)
    {
        var item = _resultsList.GetItemRectangle(index);
        int size = Math.Min(_pinCheckSize, Math.Max(1, item.Height - 6));
        return new Rectangle(
            item.X + _pinCheckMarginLeft,
            item.Y + (item.Height - size) / 2,
            size,
            size);
    }

    private static void DrawPinCheckBox(Graphics g, Rectangle bounds, bool isChecked)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var fill = new SolidBrush(isChecked ? OverlayPalette.Accent : OverlayPalette.SurfaceControl);
        using var border = new Pen(isChecked ? OverlayPalette.AccentBorder : OverlayPalette.TextHint);
        g.FillRectangle(fill, bounds);
        g.DrawRectangle(border, bounds);

        if (!isChecked)
            return;

        using var checkPen = new Pen(Color.White, 2f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        var p1 = new Point(bounds.Left + bounds.Width / 4, bounds.Top + bounds.Height / 2);
        var p2 = new Point(bounds.Left + bounds.Width / 2, bounds.Bottom - bounds.Height / 4);
        var p3 = new Point(bounds.Right - bounds.Width / 5, bounds.Top + bounds.Height / 4);
        g.DrawLines(checkPen, new[] { p1, p2, p3 });
    }
}
