using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Per-monitor-topology camera and layout profiles (step 24). Subscribes to
/// SystemEvents.DisplaySettingsChanged (the managed WM_DISPLAYCHANGE), waits
/// out a 1200ms stabilization window so a flapping or waking monitor does
/// not trigger half-applied switches, then: saves a snapshot of the OLD
/// topology (camera + every unpinned window's world rect) and, for the NEW
/// topology, either restores the snapshot saved under its key or gently
/// pulls windows that ended up fully outside the visible area back into it.
/// </summary>
internal sealed class TopologyProfileService : IDisposable
{
    /// <summary>Spec window is 1000-1500ms; mid-range picks the quietest point.</summary>
    private const int StabilizeMs = 1200;

    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly WindowManager _wm;
    private readonly WorkspaceManager _workspaces;
    private readonly IScreens _screens;
    private readonly TopologyProfileStore _store;
    private readonly Func<int> _readDpi;
    private readonly Action<string>? _log;
    private readonly Timer _stabilizeTimer;

    private string _currentKey;
    private bool _disposed;

    public TopologyProfileService(
        Canvas canvas, IWindowApi api, WindowManager wm, WorkspaceManager workspaces,
        IScreens screens, TopologyProfileStore? store = null,
        Func<int>? dpiReader = null, Action<string>? log = null)
    {
        _canvas = canvas;
        _api = api;
        _wm = wm;
        _workspaces = workspaces;
        _screens = screens;
        _store = store ?? new TopologyProfileStore();
        _readDpi = dpiReader ?? ReadDpi;
        _log = log;

        _stabilizeTimer = new Timer { Interval = StabilizeMs };
        _stabilizeTimer.Tick += OnStabilizeTick;

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _currentKey = DisplayTopologyProfile.BuildKey(_screens.AllBounds, _readDpi());
    }

    /// <summary>Current topology key (test visibility).</summary>
    public string CurrentKey => _currentKey;

    private static int ReadDpi()
    {
        // GDI system DPI (primary monitor). GetDpiForSystem would be the
        // cleaner API but it is Win10-only and this project declares no
        // minimum platform, so the call site would trip CA1416 even through
        // a method group. GDI needs no platform guard.
        try
        {
            using var graphics = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
            return (int)Math.Round(graphics.DpiX);
        }
        catch { return 96; }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Monitors flap and wake in bursts (especially from sleep): restart
        // the stabilization window on every event so only the settled
        // topology gets evaluated.
        if (_disposed) return;
        _stabilizeTimer.Stop();
        _stabilizeTimer.Start();
    }

    private void OnStabilizeTick(object? sender, EventArgs e)
    {
        _stabilizeTimer.Stop();
        EvaluateTopology();
    }

    /// <summary>
    /// Compare the live topology with the last seen one. A change saves the
    /// old topology's snapshot and either restores the snapshot kept under
    /// the new key or pulls off-screen windows back into view. Called by the
    /// stabilization timer and directly by tests.
    /// </summary>
    internal void EvaluateTopology()
    {
        if (_disposed) return;

        string key = DisplayTopologyProfile.BuildKey(_screens.AllBounds, _readDpi());
        if (key == _currentKey) return;

        CaptureSnapshot(_currentKey);
        _currentKey = key;

        if (_store.TryGet(key, out TopologySnapshot? saved) && saved is not null)
        {
            _log?.Invoke("topology: restored the saved profile");
            Restore(saved);
        }
        else
        {
            _log?.Invoke("topology: no saved profile — pulled windows into view");
            PullWindowsIntoView();
        }
    }

    private void CaptureSnapshot(string key)
    {
        var windows = new List<TopologyWindow>();
        foreach (var (hWnd, world) in _canvas.Windows.ToArray())
        {
            if (world.PinnedToScreen) continue;
            var (proc, _) = _api.GetProcessInfo(_api.GetWindowProcessId(hWnd));
            string title = _api.GetWindowTitle(hWnd);
            windows.Add(new TopologyWindow(proc, title,
                (int)Math.Round(world.X), (int)Math.Round(world.Y),
                (int)Math.Round(world.W), (int)Math.Round(world.H)));
        }

        _store.Save(key, new TopologySnapshot(_canvas.CamX, _canvas.CamY, _canvas.Zoom, windows));
    }

    /// <summary>
    /// Puts saved windows back: exact process+title tier first, then the
    /// process-only fallback — the same two-tier convention
    /// WindowPositionStore and scene replay use; each tracked window is
    /// consumed once. Finally the camera jumps to the saved view.
    /// </summary>
    private void Restore(TopologySnapshot snapshot)
    {
        var remaining = new List<TopologyWindow>(snapshot.Windows);
        var landed = new HashSet<IntPtr>();

        for (int pass = 0; pass < 2 && remaining.Count > 0; pass++)
        {
            for (int i = remaining.Count - 1; i >= 0; i--)
            {
                TopologyWindow entry = remaining[i];
                if (!FindWindowMatch(entry, pass, landed, out IntPtr hWnd)) continue;

                Land(hWnd, entry.X, entry.Y, entry.W, entry.H);
                landed.Add(hWnd);
                remaining.RemoveAt(i);
            }
        }

        _workspaces.JumpToView(snapshot.CameraX, snapshot.CameraY, snapshot.Zoom);
    }

    private bool FindWindowMatch(TopologyWindow entry, int pass,
        HashSet<IntPtr> landed, out IntPtr hWnd)
    {
        foreach (var (candidate, world) in _canvas.Windows)
        {
            if (world.PinnedToScreen || landed.Contains(candidate)) continue;

            var (proc, _) = _api.GetProcessInfo(_api.GetWindowProcessId(candidate));
            bool sameProcess = string.Equals(proc, entry.Process, StringComparison.OrdinalIgnoreCase);
            if (!sameProcess) continue;

            if (pass == 0)
            {
                string title = _api.GetWindowTitle(candidate);
                if (!string.Equals(title, entry.Title, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            hWnd = candidate;
            return true;
        }

        hWnd = IntPtr.Zero;
        return false;
    }

    /// <summary>
    /// No profile exists for the new topology: windows that ended up fully
    /// outside the visible area get clamped back into it — the same gentle
    /// SuspendReconcile+ApplyLayout landing everything else uses. Partially
    /// visible windows are left alone, pinned windows never move (they are
    /// screen furniture by design).
    /// </summary>
    private void PullWindowsIntoView()
    {
        var virtualScreen = _screens.VirtualScreen;
        if (virtualScreen.Width <= 0 || virtualScreen.Height <= 0) return;

        foreach (var (hWnd, world) in _canvas.Windows.ToArray())
        {
            if (world.PinnedToScreen) continue;

            bool fullyOutside =
                world.X + world.W <= virtualScreen.X ||
                world.X >= virtualScreen.X + virtualScreen.Width ||
                world.Y + world.H <= virtualScreen.Y ||
                world.Y >= virtualScreen.Y + virtualScreen.Height;
            if (!fullyOutside) continue;

            double x = Math.Clamp(world.X, virtualScreen.X,
                Math.Max(virtualScreen.X, virtualScreen.X + virtualScreen.Width - world.W));
            double y = Math.Clamp(world.Y, virtualScreen.Y,
                Math.Max(virtualScreen.Y, virtualScreen.Y + virtualScreen.Height - world.H));

            Land(hWnd, (int)Math.Round(x), (int)Math.Round(y),
                (int)Math.Round(world.W), (int)Math.Round(world.H));
        }
    }

    private void Land(IntPtr hWnd, int x, int y, int w, int h)
    {
        // Save/restore like every other suspend site: a bare `= true` here
        // would leave reconcile permanently off after the first profile
        // restore, silently freezing canvas-vs-window sync for the session.
        bool wasSuspendingReconcile = _wm.SuspendReconcile;
        _wm.SuspendReconcile = true;
        try
        {
            _canvas.SetWindow(hWnd, x, y, w, h);
            _wm.ApplyLayout(only: hWnd);
        }
        finally
        {
            _wm.SuspendReconcile = wasSuspendingReconcile;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _stabilizeTimer.Stop();
        _stabilizeTimer.Dispose();
    }
}