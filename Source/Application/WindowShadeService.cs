using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CanvasDesktop;

/// <summary>
/// Experimental Window Shade wiring (step 21): shades a window by clipping
/// its region to the top strip (ShadeStripHeightPx) WITHOUT resizing it, and
/// floats a compact plate over the strip with the title, icon and an expand
/// button. All region writes go through <see cref="WindowManager"/> — the
/// single region owner — so greedy draw's off-screen empty clip and the
/// shade strip never clobber each other.
///
/// Honest risks (spec): Electron/WinUI3/UWP/browser windows often refuse to
/// paint below their own minimum, so a shaded one may look wrong; and a hard
/// process crash can leave strip regions behind — the tray "Refresh"
/// recovery clears every region in the system, which is the documented
/// way out.
///
/// Emergency restores, per spec: Dispose, Reset (inside WindowManager),
/// Maximized, PinnedToScreen, WindowDestroyed, gaining focus, the flag
/// going off, and the tray "Expand All Strips" item.
/// </summary>
internal sealed class WindowShadeService : IDisposable
{
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IWindowApi _api;
    private readonly IInputRouter _input;
    private readonly IAppConfig _config;
    private readonly TrackedWindowMetadata? _metadata;

    private readonly WindowShadeState _state = new();
    private readonly Dictionary<IntPtr, ShadeStripOverlay> _strips = new();
    private readonly Func<IntPtr, ShadeStripOverlay?> _createStrip;
    private readonly Dictionary<uint, Bitmap?> _iconCacheByPid = new();
    private readonly Action<string>? _log;
    private bool _disposed;

    public WindowShadeService(
        Canvas canvas, WindowManager wm, IWindowApi api, IInputRouter input,
        IAppConfig config, TrackedWindowMetadata? metadata = null,
        Func<IntPtr, ShadeStripOverlay?>? createStrip = null,
        Action<string>? log = null)
    {
        _canvas = canvas;
        _wm = wm;
        _api = api;
        _input = input;
        _config = config;
        _metadata = metadata;
        _log = log;
        // Headless seam (same spirit as TabStack's strip:null tests): xUnit
        // never creates Forms, so tests pass a factory returning null and
        // exercise the region bookkeeping only. The plate UI is a manual check.
        _createStrip = createStrip ?? (_ => new ShadeStripOverlay());

        input.WindowDestroyed += OnWindowDestroyed;
        input.WindowFocused += OnWindowFocused;
        canvas.MaximizeChanged += OnMaximizeChanged;
        canvas.PinnedChanged += OnPinnedChanged;
        canvas.CameraChanged += OnCameraChanged;
        config.Changed += OnConfigChanged;
    }

    /// <summary>The pure registry behind the service (tests).</summary>
    public WindowShadeState State => _state;

    public bool IsShaded(IntPtr hWnd) => _state.IsShaded(hWnd);

    /// <summary>
    /// Toggle entry point for the tray: shades or expands the focused window.
    /// </summary>
    public void ToggleShadeFocused()
    {
        if (_disposed || !_config.EnableWindowShade) return;
        IntPtr fg = _api.GetForegroundWindow();
        if (fg != IntPtr.Zero) ToggleShade(fg);
    }

    /// <summary>
    /// Shades or expands one window; returns the new shaded state. Refusals
    /// (ineligible window, flag off, bad height) leave everything untouched.
    /// </summary>
    public bool ToggleShade(IntPtr hWnd)
    {
        if (_disposed || !_config.EnableWindowShade) return false;
        if (hWnd == IntPtr.Zero) return false;

        bool wasShaded = _state.IsShaded(hWnd);
        bool nowShaded = _state.ToggleShade(hWnd, IsEligible(hWnd), _config.ShadeStripHeightPx);

        if (wasShaded)
        {
            Expand(hWnd);
            return false;
        }
        return nowShaded && ApplyShade(hWnd);
    }

    /// <summary>Expands every shaded window (tray "Expand All Strips", flag off).</summary>
    public void ExpandAll()
    {
        if (_disposed) return;
        ExpandAllCore();
    }

    private void ExpandAllCore()
    {
        foreach (IntPtr hWnd in _state.ExpandAll())
        {
            _wm.UnshadeWindow(hWnd);
            HideStrip(hWnd);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _input.WindowDestroyed -= OnWindowDestroyed;
        _input.WindowFocused -= OnWindowFocused;
        _canvas.MaximizeChanged -= OnMaximizeChanged;
        _canvas.PinnedChanged -= OnPinnedChanged;
        _canvas.CameraChanged -= OnCameraChanged;
        _config.Changed -= OnConfigChanged;

        // Guaranteed auto-expand on the way out: regions and plates go away
        // while the window manager is still alive to clear them. The core,
        // not the guarded ExpandAll — _disposed is already set above.
        ExpandAllCore();

        foreach (var bmp in _iconCacheByPid.Values) bmp?.Dispose();
        _iconCacheByPid.Clear();
    }

    private bool IsEligible(IntPtr hWnd)
    {
        if (!_canvas.HasWindow(hWnd)) return false;
        var world = _canvas.Windows[hWnd];
        bool fixedWidget = (_metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None) == WidgetMode.Fixed;
        return WindowShadePolicy.IsEligible(world.State, world.PinnedToScreen, fixedWidget, world.W, world.H);
    }

    private bool ApplyShade(IntPtr hWnd)
    {
        int height = _state.StripHeightOf(hWnd);
        if (!_wm.ShadeWindow(hWnd, height))
        {
            // SetWindowRgn rejected the strip: the window would keep painting
            // full-size under the plate — a broken shade look. Refuse cleanly
            // and say so in the log instead of leaving it half-shaded.
            _state.Unshade(hWnd);
            _wm.UnshadeWindow(hWnd);
            HideStrip(hWnd);
            _log?.Invoke($"shade: window {hWnd} rejected the strip region — shade refused");
            return false;
        }
        var strip = GetOrCreateStrip(hWnd);
        if (strip is null) return true;
        strip.SetContent(_api.GetWindowTitle(hWnd), GetIcon(hWnd));
        PositionStrip(hWnd);
        if (!strip.Visible) strip.Show();
        return true;
    }

    private void Expand(IntPtr hWnd)
    {
        // The registry is authoritative for IsShaded: every expansion path
        // (button, protection, toggle) must clear it, not just the region.
        _state.Unshade(hWnd);
        _wm.UnshadeWindow(hWnd);
        HideStrip(hWnd);
    }

    private ShadeStripOverlay? GetOrCreateStrip(IntPtr hWnd)
    {
        if (_strips.TryGetValue(hWnd, out var existing)) return existing;
        var strip = _createStrip(hWnd);
        if (strip is null) return null;
        strip.ExpandRequested += () => Expand(hWnd);
        _strips[hWnd] = strip;
        return strip;
    }

    private void PositionStrip(IntPtr hWnd)
    {
        if (!_strips.TryGetValue(hWnd, out var strip)) return;
        int height = Math.Max(1, _state.StripHeightOf(hWnd));
        if (!_canvas.HasWindow(hWnd) || !_wm.IsShadedWindow(hWnd))
        {
            if (strip.Visible) strip.Hide();
            return;
        }
        var screen = _canvas.WorldToScreen(_canvas.Windows[hWnd]);
        strip.PositionOn(new Rectangle(screen.X, screen.Y, Math.Max(1, screen.W), Math.Max(1, screen.H)), height);
    }

    private void HideStrip(IntPtr hWnd)
    {
        if (_strips.Remove(hWnd, out var strip))
            strip.Dispose();
    }

    private void OnWindowDestroyed(IntPtr hWnd)
    {
        if (_disposed || hWnd == IntPtr.Zero) return;
        // PruneDead/PruneShaded take an ALIVE predicate: everything for which
        // it returns false is dead and gets dropped. The dead window is hWnd.
        foreach (IntPtr dead in _state.PruneDead(h => h != hWnd))
            HideStrip(dead);
        _wm.PruneShaded(h => h != hWnd);
    }

    // Protection: a shaded window that gets maximized or pinned can no longer
    // render its strip — expand it instead of leaving a broken shade behind.
    private void OnMaximizeChanged(IntPtr hWnd)
    {
        if (_disposed || hWnd == IntPtr.Zero) return;
        if (_state.IsShaded(hWnd)) Expand(hWnd);
    }

    private void OnPinnedChanged(IntPtr hWnd)
    {
        if (_disposed || hWnd == IntPtr.Zero) return;
        if (_state.IsShaded(hWnd) && _canvas.IsPinnedToScreen(hWnd)) Expand(hWnd);
    }

    // Protection: focus means the user wants the window — bring it back.
    private void OnWindowFocused(IntPtr hWnd)
    {
        if (_disposed || hWnd == IntPtr.Zero) return;
        if (_state.IsShaded(hWnd)) Expand(hWnd);
    }

    private void OnCameraChanged()
    {
        if (_disposed || !_config.EnableWindowShade) return;
        foreach (IntPtr hWnd in _state.ShadedWindows)
            PositionStrip(hWnd);
    }

    private void OnConfigChanged()
    {
        if (_disposed || _config.EnableWindowShade) return;
        // Flag switched off: every strip expands and its region is restored.
        ExpandAll();
    }

    /// <summary>
    /// 16px icon for a shaded window, cached per process (negative results
    /// cached too). The service owns the bitmaps; the plate only displays them.
    /// </summary>
    private Bitmap? GetIcon(IntPtr hWnd)
    {
        const int iconSizePx = 16;
        uint pid = _api.GetWindowProcessId(hWnd);
        if (pid == 0) return null;

        if (_iconCacheByPid.TryGetValue(pid, out var cached))
            return cached;

        Bitmap? bmp = null;
        byte[]? pixels = _api.GetProcessIconBgra(pid, iconSizePx);
        if (pixels != null && pixels.Length == iconSizePx * iconSizePx * 4)
        {
            bmp = new Bitmap(iconSizePx, iconSizePx, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, iconSizePx, iconSizePx),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < iconSizePx; y++)
                    Marshal.Copy(pixels, y * iconSizePx * 4, data.Scan0 + y * data.Stride, iconSizePx * 4);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        _iconCacheByPid[pid] = bmp;
        return bmp;
    }
}