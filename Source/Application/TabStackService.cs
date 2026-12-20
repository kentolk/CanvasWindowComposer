using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace CanvasDesktop;

/// <summary>
/// Live wiring for window tab stacks (step 13). Stacks are created by
/// Ctrl-dropping one window onto another (the gesture coordinator's
/// StackDropRequested); the active tab then switches via the strip's wheel,
/// the Ctrl+Alt+PageDown hotkey or programmatic activation. Inactive members
/// are parked behind the active tab in the Z-order — never hidden, so the
/// applications keep rendering and Alt-Tab keeps seeing them. Whenever a
/// member lands (drag release, Alt+M fit) the whole stack adopts its rect:
/// that is the shared move/resize sync. The strip floats above the active
/// window only while a stack with at least two live members exists.
/// </summary>
internal sealed class TabStackService : IDisposable
{
    private const int IconSizePx = 16;

    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IWindowApi _api;
    private readonly IInputRouter _input;
    private readonly IAppConfig _config;
    private readonly TabStripOverlay? _strip;
    private readonly Action<IntPtr>? _activate;
    private readonly Dictionary<uint, Bitmap?> _iconCacheByPid = new();

    private TabStack? _stripStack;
    private bool _disposed;

    public TabStackService(
        Canvas canvas, WindowManager wm, IWindowApi api, IInputRouter input,
        IAppConfig config, TabStackStore? store = null,
        TabStripOverlay? strip = null, Action<IntPtr>? activate = null)
    {
        _canvas = canvas;
        _wm = wm;
        _api = api;
        _input = input;
        _config = config;
        Store = store ?? new TabStackStore();
        _strip = strip;
        _activate = activate;

        input.WindowDestroyed += OnWindowDestroyed;
        input.TabCycleHotkey += OnTabCycleHotkey;
        canvas.CameraChanged += OnCameraChanged;
        config.Changed += OnConfigChanged;
        if (strip != null)
        {
            strip.WheelScrolled += OnStripWheel;
            strip.DetachClicked += OnStripDetachClicked;
        }
    }

    /// <summary>The pure registry behind the service (tests, overview predicate).</summary>
    public TabStackStore Store { get; }

    /// <summary>
    /// True while the window sits in any stack. The predicate overview
    /// navigation and the anti-overlap service skip stacked windows with.
    /// </summary>
    public bool IsStackedWindow(IntPtr hWnd) => Store.IsStacked(hWnd);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _input.WindowDestroyed -= OnWindowDestroyed;
        _input.TabCycleHotkey -= OnTabCycleHotkey;
        _canvas.CameraChanged -= OnCameraChanged;
        _config.Changed -= OnConfigChanged;
        if (_strip != null)
        {
            _strip.WheelScrolled -= OnStripWheel;
            _strip.DetachClicked -= OnStripDetachClicked;
        }
        foreach (var bmp in _iconCacheByPid.Values) bmp?.Dispose();
        _iconCacheByPid.Clear();
        _stripStack = null;
    }

    /// <summary>
    /// A window landed (drag release, Alt+M fit, registration): when it is a
    /// stack member the whole stack adopts its rect. The moved window is
    /// already there; the other members are shifted and reprojected.
    /// </summary>
    public void OnWindowLanded(IntPtr hWnd)
    {
        if (_disposed || !_config.EnableTabStacks) return;
        if (hWnd == IntPtr.Zero || !_canvas.HasWindow(hWnd)) return;
        var stack = Store.StackOf(hWnd);
        if (stack is null) return;
        ApplySharedRectToStack(stack, hWnd, _canvas.Windows[hWnd]);
    }

    /// <summary>
    /// Ctrl-drop finished: dragged landed onto onto. When onto is already
    /// stacked, dragged joins that stack and adopts its shared rect;
    /// otherwise the two become a fresh stack with dragged as the active
    /// tab. A drop on empty canvas is a no-op (the coordinator never
    /// raises it then).
    /// </summary>
    public void OnStackDropRequested(IntPtr dragged, IntPtr onto)
    {
        if (_disposed || !_config.EnableTabStacks) return;
        if (dragged == IntPtr.Zero || onto == IntPtr.Zero || dragged == onto) return;
        if (!_canvas.HasWindow(dragged)) return;

        var existing = Store.StackOf(onto);
        if (existing is not null)
        {
            if (existing.Members.Contains(dragged)) return;
            if (!Store.AddMember(dragged, onto)) return;

            IntPtr source = _canvas.HasWindow(onto) ? onto : dragged;
            if (_canvas.HasWindow(source))
                // The newcomer adopts the stack rect immediately too — a stack
                // where one member floats somewhere else is not a stack.
                ApplySharedRectToStack(existing, IntPtr.Zero, _canvas.Windows[source]);
            else
                UpdateStrip();
            return;
        }

        if (!_canvas.HasWindow(onto)) return;
        var stack = Store.Create(new[] { dragged, onto }, active: dragged);
        if (stack is null) return;
        ActivateTab(dragged);
    }

    /// <summary>
    /// Makes <paramref name="hWnd"/> the active tab of its stack: parks the
    /// inactive members behind it in the Z-order, brings the active tab to
    /// the front and focuses it. Never hides or minimizes anything.
    /// </summary>
    public void ActivateTab(IntPtr hWnd)
    {
        if (_disposed) return;
        var stack = Store.StackOf(hWnd);
        if (stack is null) return;
        if (stack.Active != hWnd) Store.Activate(hWnd);

        foreach (IntPtr member in stack.Members)
            if (member != hWnd && _canvas.HasWindow(member))
                _api.ParkWindowBehind(member, hWnd);
        if (_canvas.HasWindow(hWnd))
            _api.BringWindowToFront(hWnd);
        _activate?.Invoke(hWnd);

        _stripStack = stack;
        UpdateStrip();
    }

    /// <summary>
    /// Advance the active tab one step (+1/-1, wrapping). Prefers the stack
    /// of the foreground window; falls back to the stack the strip shows so
    /// the wheel keeps working when focus sits outside both.
    /// </summary>
    public void CycleStack(int direction)
    {
        if (_disposed || !_config.EnableTabStacks) return;
        IntPtr fg = _api.GetForegroundWindow();
        var stack = fg != IntPtr.Zero ? Store.StackOf(fg) : null;
        if (stack is null) stack = _stripStack;
        if (stack is null || !Store.CycleActive(stack.Active, direction)) return;
        ActivateTab(stack.Active);
    }

    private void OnStripWheel(int delta) => CycleStack(delta);

    private void OnTabCycleHotkey() => CycleStack(1);

    private void OnStripDetachClicked()
    {
        if (_disposed || !_config.EnableTabStacks) return;
        var stack = _stripStack;
        if (stack is null) return;

        IntPtr active = stack.Active;
        if (!Store.RemoveMember(active)) return;

        // Decide on the captured stack object, not Store.StackOf(active):
        // the removed tab is no longer a member, so StackOf(active) is always
        // null — on a 3+ stack that wrongly took the disband branch and left
        // the survivors with a hidden strip and stale parking.
        if (stack.Members.Count < 2)
        {
            // Two-member stack: detaching disbands it, both windows stay free.
            if (ReferenceEquals(_stripStack, stack)) _stripStack = null;
            UpdateStrip();
            return;
        }
        // RemoveMember re-keyed Active to the first remaining member.
        ActivateTab(stack.Active);
    }

    private void OnWindowDestroyed(IntPtr hWnd)
    {
        if (_disposed || hWnd == IntPtr.Zero) return;
        if (!Store.RemoveMember(hWnd)) return;
        PruneDeadIconCache();
        UpdateStrip();
    }

    /// <summary>
    /// Drops icon-cache entries whose process is gone: Win32WindowApi reports
    /// an empty exe for dead pids. Removal only — the strip may still display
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

    private void OnCameraChanged() => UpdateStrip();

    private void OnConfigChanged()
    {
        if (_config.EnableTabStacks) return;
        // Flag switched off: tear every stack down so none survives the toggle.
        Store.Clear();
        _stripStack = null;
        UpdateStrip();
    }

    /// <summary>
    /// Applies the shared rect of <paramref name="stack"/>: every member ends
    /// up on <paramref name="shared"/>, the rect of <paramref name="movedHwnd"/>
    /// (which is already there and is skipped). Canvas first, then the real
    /// windows, reconcile suspended so nothing fights the batch.
    /// </summary>
    private void ApplySharedRectToStack(TabStack stack, IntPtr movedHwnd, WorldRect shared)
    {
        var rects = TabStackStore.ApplySharedRect(stack.Members, shared);
        _wm.SuspendReconcile = true;
        try
        {
            foreach (var (member, rect) in rects)
            {
                if (member == movedHwnd || !_canvas.HasWindow(member)) continue;
                _canvas.SetWindow(member, rect.X, rect.Y, rect.W, rect.H);
            }
            foreach (var member in rects.Keys)
            {
                if (member == movedHwnd || !_canvas.HasWindow(member)) continue;
                _wm.ReprojectWindow(member);
            }
        }
        finally
        {
            _wm.SuspendReconcile = false;
        }
        UpdateStrip();
    }

    /// <summary>Refreshes (or hides) the strip for the stack it currently shows.</summary>
    private void UpdateStrip()
    {
        var strip = _strip;
        if (strip is null) return;

        if (_disposed || !_config.EnableTabStacks)
        {
            _stripStack = null;
            if (strip.Visible) strip.Hide();
            return;
        }

        var stack = _stripStack;
        if (stack is null || stack.Members.Count < 2 || !StillTracked(stack))
        {
            _stripStack = null;
            if (strip.Visible) strip.Hide();
            return;
        }

        IntPtr active = stack.Active;
        if (!_canvas.HasWindow(active))
        {
            // The active tab died without the destroy event reaching us:
            // fall back to the first live member, or retire the strip.
            IntPtr fallback = IntPtr.Zero;
            foreach (IntPtr member in stack.Members)
                if (_canvas.HasWindow(member)) { fallback = member; break; }
            if (fallback == IntPtr.Zero)
            {
                _stripStack = null;
                if (strip.Visible) strip.Hide();
                return;
            }
            stack.Active = fallback;
            active = fallback;
        }

        var screen = _canvas.WorldToScreen(_canvas.Windows[active]);
        strip.SetContent(
            _api.GetWindowTitle(active),
            GetIcon(active),
            stack.Members.Count,
            stack.Members.IndexOf(active));
        strip.PositionAbove(new Rectangle(screen.X, screen.Y, Math.Max(1, screen.W), Math.Max(1, screen.H)));
        if (!strip.Visible) strip.Show();
    }

    /// <summary>True while the stack object is still in the registry (not disbanded).</summary>
    private bool StillTracked(TabStack stack)
    {
        foreach (var candidate in Store.Stacks)
            if (ReferenceEquals(candidate, stack)) return true;
        return false;
    }

    /// <summary>
    /// 16px icon for a stack member, cached per process (negative results are
    /// cached too). The service owns the bitmaps; the strip only displays them.
    /// </summary>
    private Bitmap? GetIcon(IntPtr hWnd)
    {
        uint pid = _api.GetWindowProcessId(hWnd);
        if (pid == 0) return null;

        if (_iconCacheByPid.TryGetValue(pid, out var cached))
            return cached;

        Bitmap? bmp = null;
        byte[]? pixels = _api.GetProcessIconBgra(pid, IconSizePx);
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
}