using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Owns the live DWM PiP portals (step 18): one borderless
/// <see cref="PortalOverlayForm"/> per source window. Entry points are the
/// Ctrl+Alt+P hotkey, the launcher command and the IPC portal.add /
/// portal.remove commands; portals die with their source window
/// (WindowDestroyed) or when the user closes them (× chip / MMB).
/// </summary>
internal sealed class PortalManager
{
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly IWindowApi _win32;
    private readonly IScreens _screens;
    private readonly IInputRouter _input;
    private readonly CanvasNavigator _navigator;
    private readonly Dictionary<IntPtr, PortalOverlayForm> _portals = new();

    public PortalManager(Canvas canvas, WindowManager wm, IWindowApi win32, IScreens screens,
        IInputRouter input, CanvasNavigator navigator)
    {
        _canvas = canvas;
        _wm = wm;
        _win32 = win32;
        _screens = screens;
        _input = input;
        _navigator = navigator;
        _input.WindowDestroyed += OnWindowDestroyed;
    }

    public int Count => _portals.Count;

    /// <summary>
    /// Hotkey/launcher target: the manageable window under the cursor, falling
    /// back to the front-most tracked window (the Alt+M pattern).
    /// </summary>
    public bool AddPortalAtCursor()
    {
        PInvoke.GetCursorPos(out var pt);
        IntPtr target = _wm.WindowAt(pt.X, pt.Y);
        if (target == IntPtr.Zero || !_win32.IsManageable(target, OwnPid, allowMinimized: true))
            target = WindowLayoutActions.FrontMostTracked(_canvas);
        return ActivateTarget(target);
    }

    /// <summary>Idempotent target activation: an existing portal counts as success.</summary>
    private bool ActivateTarget(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return false;
        return _portals.ContainsKey(hWnd) || AddPortal(hWnd, null);
    }

    /// <summary>
    /// IPC portal.add: best window of one process — the canvas-tracked one with
    /// the highest Z-order, else the first manageable window of that pid.
    /// </summary>
    public bool AddPortalForPid(int pid)
    {
        if (pid <= 0) return false;

        IntPtr best = IntPtr.Zero;
        long bestZ = long.MinValue;
        _win32.EnumWindows(hWnd =>
        {
            if (!_win32.IsManageable(hWnd, OwnPid, allowMinimized: true)) return true;
            if (_win32.GetWindowProcessId(hWnd) != (uint)pid) return true;

            if (_canvas.Windows.TryGetValue(hWnd, out var tracked))
            {
                if (tracked.ZOrder > bestZ) { bestZ = tracked.ZOrder; best = hWnd; }
            }
            else if (best == IntPtr.Zero)
            {
                best = hWnd;
            }
            return true;
        });

        return ActivateTarget(best);
    }

    public bool AddPortal(IntPtr hWnd, ScreenRect? placement)
    {
        if (hWnd == IntPtr.Zero || _portals.ContainsKey(hWnd)) return false;
        if (!_win32.IsManageable(hWnd, OwnPid, allowMinimized: true)) return false;

        var (x, y, w, h) = _win32.GetWindowRect(hWnd);
        var sourceBounds = new ScreenRect(x, y, Math.Max(1, w), Math.Max(1, h));

        // No crop from the interactive entry points — the whole window mirrors.
        var form = new PortalOverlayForm(hWnd, placement ?? PortalLayout.DefaultPlacement(sourceBounds, _screens),
            null, _screens, FlyToSource, OnFormClosed);
        _portals[hWnd] = form;

        try
        {
            form.Show();
        }
        catch
        {
            _portals.Remove(hWnd);
            form.Dispose();
            return false;
        }

        // DwmRegisterThumbnail may have failed during Show (source died in
        // between): drop the portal instead of leaving an empty frame.
        if (!form.ThumbnailRegistered)
        {
            _portals.Remove(hWnd);
            form.Dispose();
            return false;
        }

        return true;
    }

    public bool RemovePortal(IntPtr hWnd)
    {
        if (!_portals.TryGetValue(hWnd, out var form)) return false;
        _portals.Remove(hWnd);
        form.Dispose();
        return true;
    }

    /// <summary>portal.remove with a pid: every portal mirroring that process.</summary>
    public int RemovePortalsForPid(int pid)
    {
        if (pid <= 0) return 0;
        List<IntPtr> dead = _portals
            .Where(kv => _win32.GetWindowProcessId(kv.Key) == (uint)pid)
            .Select(kv => kv.Key)
            .ToList();
        foreach (IntPtr hWnd in dead)
            RemovePortal(hWnd);
        return dead.Count;
    }

    public int RemoveAllPortals()
    {
        int count = _portals.Count;
        foreach (var form in _portals.Values)
            form.Dispose();
        _portals.Clear();
        return count;
    }

    public void Dispose()
    {
        _input.WindowDestroyed -= OnWindowDestroyed;
        RemoveAllPortals();
    }

    private static uint OwnPid => (uint)Environment.ProcessId;

    private void FlyToSource(IntPtr hWnd) => _navigator.FlyToWindow(hWnd);

    private void OnFormClosed(PortalOverlayForm form)
    {
        if (_portals.TryGetValue(form.SourceHWnd, out var stored) && ReferenceEquals(stored, form))
            _portals.Remove(form.SourceHWnd);
        form.Dispose();
    }

    private void OnWindowDestroyed(IntPtr hWnd)
    {
        if (!_portals.TryGetValue(hWnd, out var form)) return;
        _portals.Remove(hWnd);
        form.Dispose();
    }
}