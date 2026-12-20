using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace CanvasDesktop;

/// <summary>
/// Window Shade wiring (step 21): shades a window by parking it far below
/// the working area (<see cref="ParkOffsetWorldPx"/>) and floating a
/// compact plate over its ORIGINAL spot — title, icon, expand button. The
/// canvas world rect follows the parked window, so reprojection, minimap
/// and overview agree, and greedy draw already hides off-screen windows;
/// expand restores the saved world rect.
///
/// Why not resize or clip: apps clamp resizes to their own minimum height
/// (real windows refused 34px strips — logged at 243px and 103px) and some
/// refuse region clips outright (the broken-under-plate screenshots).
/// Moving a window is the one operation every window accepts, and the
/// plate covers the whole strip width anyway, so the shade look is the
/// same while the window keeps its size.
///
/// Emergency restores, per spec: Dispose, Maximized, PinnedToScreen,
/// WindowDestroyed, gaining focus, the flag going off, and the tray
/// "Expand All Strips" item.
/// </summary>
internal sealed class WindowShadeService : IDisposable
{
    // SWP_NOZORDER | SWP_NOACTIVATE: shade/expand must not restack or
    // activate the window — the plate is non-activating on purpose.
    private const uint ShadeMoveFlags = 0x0004u | 0x0010u;

    // Park depth in world px. At the overview's minimum zoom (0.05) the
    // whole viewport is ~21.6k px tall, so a parked window stays out of
    // sight by a wide margin unless the user deliberately pans down to it.
    private const double ParkOffsetWorldPx = 100_000;

    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly IInputRouter _input;
    private readonly IAppConfig _config;
    private readonly TrackedWindowMetadata? _metadata;

    private readonly WindowShadeState _state = new();
    private readonly Dictionary<IntPtr, ShadeStripOverlay> _strips = new();
    private readonly Dictionary<IntPtr, (double X, double Y, double W, double H)> _savedWorld = new();
    private readonly Func<IntPtr, ShadeStripOverlay?> _createStrip;
    private readonly Dictionary<uint, Bitmap?> _iconCacheByPid = new();
    private readonly Action<string>? _log;
    private bool _disposed;

    public WindowShadeService(
        Canvas canvas, IWindowApi api, IInputRouter input,
        IAppConfig config, TrackedWindowMetadata? metadata = null,
        Func<IntPtr, ShadeStripOverlay?>? createStrip = null,
        Action<string>? log = null)
    {
        _canvas = canvas;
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
        if (nowShaded && !ApplyShade(hWnd))
        {
            // Refused (app clamped the resize, window vanished from canvas):
            // the registry must not remember a shade that never happened.
            _state.Unshade(hWnd);
            return false;
        }
        return nowShaded;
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
            Expand(hWnd);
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
        if (!_canvas.Windows.TryGetValue(hWnd, out var world)) return false;

        _savedWorld[hWnd] = (world.X, world.Y, world.W, world.H);
        double parkedY = world.Y - ParkOffsetWorldPx;
        _canvas.SetWindow(hWnd, world.X, parkedY, world.W, world.H);
        var (sx, sy) = _canvas.WorldToScreen(world.X, parkedY);
        var (sw, sh) = _canvas.WorldToScreenSize(world.W, world.H);
        _api.SetWindowPosition(hWnd, sx, sy, sw, sh, ShadeMoveFlags);
        _log?.Invoke($"shade: window {hWnd} parked (world y {parkedY})");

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
        // (button, protection, toggle) must clear it, not just the geometry.
        _state.Unshade(hWnd);
        if (_savedWorld.Remove(hWnd, out var saved))
        {
            _canvas.SetWindow(hWnd, saved.X, saved.Y, saved.W, saved.H);
            var (sx, sy) = _canvas.WorldToScreen(saved.X, saved.Y);
            var (sw, sh) = _canvas.WorldToScreenSize(saved.W, saved.H);
            _api.SetWindowPosition(hWnd, sx, sy, sw, sh, ShadeMoveFlags);
            _log?.Invoke($"shade: window {hWnd} expanded back to {saved.X},{saved.Y} {saved.W}x{saved.H}");
        }
        HideStrip(hWnd);
    }

    private ShadeStripOverlay? GetOrCreateStrip(IntPtr hWnd)
    {
        if (_strips.TryGetValue(hWnd, out var existing)) return existing;
        var strip = _createStrip(hWnd);
        if (strip is null) return null;
        strip.ExpandRequested += () => Expand(hWnd);
        strip.PlateMoved += p => ApplyPlatePosition(hWnd, p);
        _strips[hWnd] = strip;
        return strip;
    }

    /// <summary>
    /// The plate is the shaded window's home spot: dragging it moves where
    /// the window will appear on expand. The parked window itself stays
    /// where it is (invisible); expand writes the saved rect from here.
    /// </summary>
    internal void ApplyPlatePosition(IntPtr hWnd, Point screenTopLeft)
    {
        if (_disposed || !_savedWorld.TryGetValue(hWnd, out var saved)) return;
        var (wx, wy) = _canvas.ScreenToWorld(screenTopLeft.X, screenTopLeft.Y);
        _savedWorld[hWnd] = (wx, wy, saved.W, saved.H);
    }

    private void PositionStrip(IntPtr hWnd)
    {
        if (!_strips.TryGetValue(hWnd, out var strip)) return;
        int height = Math.Max(1, _state.StripHeightOf(hWnd));
        // The plate stays over the window's ORIGINAL spot — the window
        // itself is parked off-screen while shaded, so its current world
        // rect is the wrong anchor.
        if (!_canvas.HasWindow(hWnd) || !_savedWorld.TryGetValue(hWnd, out var saved))
        {
            if (strip.Visible) strip.Hide();
            return;
        }
        var (sx, sy) = _canvas.WorldToScreen(saved.X, saved.Y);
        var (sw, _) = _canvas.WorldToScreenSize(saved.W, saved.H);
        strip.PositionOn(new Rectangle(sx, sy, Math.Max(1, sw), height), height);
    }

    private void HideStrip(IntPtr hWnd)
    {
        if (_strips.Remove(hWnd, out var strip))
            strip.Dispose();
    }

    private void OnWindowDestroyed(IntPtr hWnd)
    {
        if (_disposed || hWnd == IntPtr.Zero) return;
        // PruneDead takes an ALIVE predicate: everything for which it returns
        // false is dead and gets dropped. The dead window is hWnd.
        foreach (IntPtr dead in _state.PruneDead(h => h != hWnd))
        {
            HideStrip(dead);
            _savedWorld.Remove(dead);
        }
        PruneDeadIconCache();
    }

    /// <summary>
    /// Drops icon-cache entries whose process is gone: Win32WindowApi reports
    /// an empty exe for dead pids. Removal only — a strip may still display
    /// the bitmap, and its finalizer releases the GDI handle.
    /// </summary>
    private void PruneDeadIconCache()
    {
        foreach (uint pid in _iconCacheByPid.Keys.ToArray())
        {
            if (_api.GetProcessInfo(pid).exe.Length > 0) continue;
            _iconCacheByPid.Remove(pid);
        }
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