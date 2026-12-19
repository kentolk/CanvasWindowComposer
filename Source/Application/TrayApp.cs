using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

internal sealed class TrayApp : ApplicationContext
{
    private const int ReconcileTimerIntervalMs = 500;
    private const int TrayIconSizePx = 32;
    private const float IconLineWidth = 2f;
    private const int IconArrowLength = 10;
    private const int IconArrowHead = 3;

    private readonly IClock _clock;
    private readonly IScreens _screens;
    private readonly AppConfig _config;
    private readonly NotifyIcon _trayIcon;
    private readonly Timer _bgTimer;
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly VirtualDesktopService _vds;
    private readonly MinimapOverlay _minimap;
    private readonly SearchOverlay _search;
    private readonly OverviewManager _overview;
    private readonly Win32InputRouter _input;
    private readonly DesktopStateCache _desktops;
    private readonly ForegroundCoordinator _foreground;
    private readonly CanvasNavigator _navigator;
    private readonly WorkspaceManager _workspaces;
    private readonly WindowGestureCoordinator _gestures;
    private readonly LauncherService _launcher;
    private readonly PortalManager _portal;
    private readonly EdgePanService _edgePan;
    private readonly FocusFollowMouseService _focusFollow;
    private readonly SuspendService _suspend;
    private readonly EcoQosService _eco;
    private readonly AudioSessionMonitor _audioMonitor;
    private readonly AudioHighlightService _audio;
    private readonly IpcServer? _ipc;
    private readonly DesktopWallpaperHost? _wallpaper;
    private bool _enabled = true;

    public TrayApp(IClock? clock = null, IScreens? screens = null)
    {
        _clock = clock ?? SystemClock.Instance;
        _screens = screens ?? WinFormsScreens.Instance;
        _config = new AppConfig();
        _config.Load();
        _config.StartObservingChanges();
        GridRenderer.CompileShaders();
        MinimapRenderer.CompileShaders();

        var winApi = new Win32WindowApi(_screens);
        _vds = new VirtualDesktopService();
        _canvas = new Canvas();
        _input = new Win32InputRouter(_config);
        var rulesStore = new WindowRulesStore();
        rulesStore.Load();
        var positionsStore = new WindowPositionStore();
        positionsStore.Load();
        var sessionStore = new SessionStore();
        sessionStore.Load();
        var windowMetadata = new TrackedWindowMetadata();
        _suspend = new SuspendService(_canvas, winApi, windowMetadata, rulesStore, sessionStore,
            new WindowSnapshotCapture(), new ProcessLauncher(), _config);
        _wm = new WindowManager(_canvas, winApi, _config, _input, _clock, _vds, useAsyncProjection: true,
            rules: rulesStore, metadata: windowMetadata, positions: positionsStore,
            sessionRestore: _suspend.ConsumeMatch);
        // Audio highlight (step 17): the session monitor and the highlight
        // service exist before the overview and the minimap because both of
        // those consume the service; EcoQoS consumes the raw monitor.
        _audioMonitor = new AudioSessionMonitor();
        _audio = new AudioHighlightService(_canvas, winApi, _audioMonitor, _config, _clock);
        _overview = new OverviewManager(_canvas, _wm, winApi, _input, _config, _screens, windowMetadata, _suspend, positionsStore, _audio);
        _overview.Warmup();
        _foreground = new ForegroundCoordinator(
            _canvas, _overview, _input, _clock, _screens, _config, winApi.GetForegroundWindow);
        _desktops = new DesktopStateCache(_canvas, _wm, _overview, _vds);
        _navigator = new CanvasNavigator(
            _canvas, _wm, _input, winApi, _screens, _config, _clock, windowMetadata, positionsStore);
        // Portals fly the camera through the navigator and die with their source
        // window, so they are constructed right after it.
        _portal = new PortalManager(_canvas, _wm, winApi, _screens, _input, _navigator);
        _gestures = new WindowGestureCoordinator(_canvas, _wm, _input, windowMetadata, rulesStore, winApi, _screens);
        _workspaces = new WorkspaceManager(_canvas, _wm, _input, _screens, _config,
            positions: positionsStore, moveDraggedWindow: _gestures.MoveDraggedWindowWithCamera);
        _edgePan = new EdgePanService(_canvas, _wm, _screens, _config, _input, _gestures, _clock);
        _launcher = new LauncherService(new WindowSearchService(_canvas, winApi), _suspend, positionsStore);
        _focusFollow = new FocusFollowMouseService(
            _canvas, winApi, _config, _clock,
            () => _overview.CurrentMode == OverviewMode.Hidden,
            windowMetadata, rulesStore);
        // EcoQoS (step 20): built before the IPC dispatcher so eco.status /
        // eco.toggle can reach it; the timer only runs while the flag is on.
        _eco = new EcoQosService(_canvas, winApi, _screens, _config,
            new Win32ProcessThrottleApi(), _clock, windowMetadata, rulesStore, _audioMonitor);
        _input.ToggleCursorPanHotkey += OnToggleCursorPan;
        _input.PortalHotkey += OnPortalHotkey;
        _input.PeekHotkey += OnPeekHotkey;
        // Startup-gated (EnableIpc): flipping the flag needs an app restart.
        // Step 25 wiring: window landing, layout toggles, pid resolution,
        // screenshot capture and rules reload all come from the live services;
        // step 20 adds eco.status/eco.toggle on the EcoQoS service.
        if (_config.EnableIpc)
            _ipc = new IpcServer(new IpcDispatcher(_canvas, _workspaces, positionsStore, _suspend, _portal,
                windows: _wm, navigator: _navigator, api: winApi, capture: new WindowSnapshotCapture(),
                input: _input,
                setForeground: hWnd => PInvoke.SetForegroundWindow((HWND)hWnd),
                snapshotsDir: _suspend.SnapshotsDir,
                eco: _eco));

        // Startup-gated (EnableInfiniteWallpaper): flipping the flag needs an
        // app restart, same as IPC. Failures log and leave the desktop alone.
        if (_config.EnableInfiniteWallpaper)
        {
            var wallpaper = new DesktopWallpaperHost(_canvas, _config);
            if (wallpaper.TryStart())
                _wallpaper = wallpaper;
            else
                wallpaper.Dispose();
        }

        // Constructed last so they can self-subscribe to canvas/input/desktops events.
        _minimap = new MinimapOverlay(_canvas, _input, _desktops, winApi, _screens, _workspaces,
            _wm, positionsStore, _suspend, _audio);
        _search = new SearchOverlay(_canvas, _wm, winApi, _input, _screens, _launcher, _config, ActivateLauncherItem);

        _bgTimer = new Timer { Interval = ReconcileTimerIntervalMs };
        _bgTimer.Tick += OnBgTick;
        _bgTimer.Start();

        var toggleItem = new ToolStripMenuItem("Enabled", null, OnToggle) { Checked = true };
        var showScreenFixedItem = new ToolStripMenuItem(
            "Show Pinned/Fullscreen While Panning",
            null,
            OnToggleScreenFixedWindowsDuringPan)
        {
            Checked = _config.ShowScreenFixedWindowsDuringPan
        };
        var arrangeGridItem = new ToolStripMenuItem("Arrange in Grid (Ctrl+Alt+G)", null, OnArrangeGrid);
        var autoGridItem = new ToolStripMenuItem("Auto-Grid New Windows", null, OnToggleAutoGrid)
        {
            Checked = _config.AutoGridNewWindows
        };
        var followFocusItem = new ToolStripMenuItem(
            "Follow Focused Windows",
            null,
            OnToggleFollowFocusedWindows)
        {
            Checked = _config.FollowFocusedWindows
        };
        var interactiveMinimapItem = new ToolStripMenuItem(
            "Interactive Minimap", null, OnToggleInteractiveMinimap);
        var refreshItem = new ToolStripMenuItem("Refresh", null, OnRefresh);
        var openConfigItem = new ToolStripMenuItem("Open Config Directory", null,
            (_, _) => OpenConfigDirectory());
        var exitItem = new ToolStripMenuItem("Exit", null, OnExit);

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripLabel("Canvas Desktop") { Font = new Font("Segoe UI", 9, FontStyle.Bold) });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(toggleItem);
        menu.Items.Add(showScreenFixedItem);
        menu.Items.Add(arrangeGridItem);
        menu.Items.Add(autoGridItem);
        menu.Items.Add(followFocusItem);
        menu.Items.Add(interactiveMinimapItem);
        menu.Items.Add(refreshItem);
        menu.Items.Add(openConfigItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = CreateIcon(),
            Text = "Canvas Desktop - Middle-click drag to pan",
            ContextMenuStrip = menu,
            Visible = true
        };

        // Relaunch mode restarts suspended exes before discovery runs, so the
        // spawned windows match through the PID tier when they appear.
        _suspend.RestoreStartup();

        _wm.DiscoverNewWindows();
        _wm.Reproject();
    }

    private void OnBgTick(object? sender, EventArgs e)
    {
        _wm.Tick();
    }

    private void OnToggle(object? sender, EventArgs e)
    {
        _enabled = !_enabled;
        _input.Enabled = _enabled;
        if (!_enabled)
            _overview.CancelInertia();
        _edgePan.ApplyConfig();

        if (sender is ToolStripMenuItem item)
            item.Checked = _enabled;

        _trayIcon.Text = _enabled
            ? "Canvas Desktop - Middle-click drag to pan"
            : "Canvas Desktop - Disabled";
    }

    /// <summary>
    /// Lay every canvas window out in a grid of screen-sized cells, then
    /// frame the window that was most recently in front so the user keeps
    /// looking at what they were already looking at.
    /// </summary>
    private void OnArrangeGrid(object? sender, EventArgs e)
    {
        _navigator.ArrangeGrid();
    }

    private void OnRefresh(object? sender, EventArgs e)
    {
        _wm.RefreshAllWindows();
    }

    /// <summary>
    /// Open %APPDATA%\CanvasWindowComposer in Explorer. Uses ArgumentList so the
    /// path is quoted for us — passing it as a raw argument string breaks for
    /// any user whose profile name contains a space.
    /// </summary>
    private static void OpenConfigDirectory()
    {
        try
        {
            Directory.CreateDirectory(AppConfig.ConfigDir);
            var psi = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            psi.ArgumentList.Add(AppConfig.ConfigDir);
            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
            // Explorer missing or replaced by a third-party shell — not worth
            // interrupting the user over.
        }
    }

    /// <summary>
    /// Toggle whether newly opened windows join an existing grid. Persisted to
    /// config.ini so the tray and the file agree, matching how the pinned /
    /// fullscreen toggle behaves.
    /// </summary>
    private void OnToggleAutoGrid(object? sender, EventArgs e)
    {
        bool enabled = !_config.AutoGridNewWindows;
        _config.SetAutoGridNewWindows(enabled);

        if (sender is ToolStripMenuItem item)
            item.Checked = enabled;
    }

    /// <summary>
    /// Toggle whether the camera travels to a focused window the user cannot
    /// properly see. Persisted to config.ini so the tray and the file agree.
    /// </summary>
    private void OnToggleFollowFocusedWindows(object? sender, EventArgs e)
    {
        bool enabled = !_config.FollowFocusedWindows;
        _config.SetFollowFocusedWindows(enabled);

        if (sender is ToolStripMenuItem item)
            item.Checked = enabled;
    }

    private void OnToggleInteractiveMinimap(object? sender, EventArgs e)
    {
        _minimap.ToggleInteractive();

        if (sender is ToolStripMenuItem item)
            item.Checked = _minimap.Interactive;
    }

    /// <summary>
    /// Ctrl+Alt+E: toggle edge pan (holding the cursor against a screen edge
    /// pans the canvas). Persisted to config.ini so the toggle and the file
    /// agree; the service re-applies immediately, and the config watcher's
    /// Changed event re-applies idempotently.
    /// </summary>
    private void OnToggleCursorPan()
    {
        _config.SetEnableCursorPan(!_config.EnableCursorPan);
        _edgePan.ApplyConfig();
    }

    /// <summary>
    /// Ctrl+Alt+P: open a live DWM PiP portal for the window under the
    /// cursor (step 18). The manager falls back to the front-most tracked
    /// window when the cursor is over nothing manageable.
    /// </summary>
    private void OnPortalHotkey()
    {
        _portal.AddPortalAtCursor();
    }

    /// <summary>
    /// Ctrl+Alt+O hold-to-peek (step 16): preview the window selected in the
    /// search overlay without closing it or stealing focus. A zero handle
    /// (overlay closed, launcher mode, nothing highlighted) makes the peek a
    /// no-op.
    /// </summary>
    private void OnPeekHotkey()
    {
        _workspaces.TryBeginWindowPeek(_search.SelectedWindowHWnd);
    }

    /// <summary>
    /// Activate a non-window launcher item (step 14). Window rows are handled
    /// inside SearchOverlay; everything else routes to the service that
    /// already owns the feature.
    /// </summary>
    private void ActivateLauncherItem(LauncherItem item)
    {
        switch (item.Kind)
        {
            case LauncherItemKind.SuspendedApp:
                _suspend.Restore(item.Pid);
                break;
            case LauncherItemKind.Bookmark:
                _workspaces.JumpToBookmark(item.Slot);
                break;
            case LauncherItemKind.Workspace:
                _workspaces.Teleport(item.Slot);
                break;
            case LauncherItemKind.Anchor:
                _workspaces.JumpToPoint(item.Display, item.WorldX, item.WorldY);
                break;
            case LauncherItemKind.App:
                LaunchPath(item.LaunchPath);
                break;
            case LauncherItemKind.Command:
                RunLauncherCommand(item.CommandId);
                break;
        }
    }

    private void RunLauncherCommand(string? commandId)
    {
        switch (commandId)
        {
            case LauncherCommands.ArrangeGrid: OnArrangeGrid(null, EventArgs.Empty); break;
            case LauncherCommands.Refresh: OnRefresh(null, EventArgs.Empty); break;
            case LauncherCommands.SuspendFront: _suspend.SuspendFrontWindow(); break;
            case LauncherCommands.ToggleEdgePan: OnToggleCursorPan(); break;
            case LauncherCommands.PortalAdd: _portal.AddPortalAtCursor(); break;
            case LauncherCommands.ToggleEcoQos: OnToggleEcoQos(); break;
            case LauncherCommands.Exit: OnExit(null, EventArgs.Empty); break;
        }
    }

    /// <summary>
    /// Launcher command: flip the EcoQoS flag (persisted through the config,
    /// hot reload re-applies the service) — the same path IPC eco.toggle
    /// takes through EcoQosService.ToggleEnabled.
    /// </summary>
    private void OnToggleEcoQos()
    {
        _eco.ToggleEnabled();
    }

    private static void LaunchPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            // UseShellExecute resolves .lnk shortcuts and plain commands the
            // way Explorer does; a moved exe or nonsense "Run" string just
            // throws, and there is nothing worth interrupting the user over.
            var psi = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
        }
    }

    private void OnToggleScreenFixedWindowsDuringPan(object? sender, EventArgs e)
    {
        bool enabled = !_config.ShowScreenFixedWindowsDuringPan;
        _config.SetShowScreenFixedWindowsDuringPan(enabled);

        if (sender is ToolStripMenuItem item)
            item.Checked = enabled;

        _overview.RefreshConfig();
    }

    private void OnExit(object? sender, EventArgs e)
    {
        _bgTimer.Stop();
        _bgTimer.Dispose();
        _ipc?.Dispose();
        _input.ToggleCursorPanHotkey -= OnToggleCursorPan;
        _input.PortalHotkey -= OnPortalHotkey;
        _input.PeekHotkey -= OnPeekHotkey;
        _edgePan.Dispose();
        _focusFollow.Dispose();
        // EcoQoS restore must happen while the Win32 api is untouched: every
        // throttled process leaves EcoQoS on shutdown, no exclusions.
        _eco.Dispose();
        // Portals close their DWM thumbnails before the navigator they fly
        // through is disposed.
        _portal.Dispose();
        _gestures.Dispose();
        _foreground.Dispose();
        _input.Dispose();
        // Workspaces dispose first: a peek still in flight restores its camera
        // through WindowManager, which Reset/Dispose below would tear down.
        _workspaces.Dispose();
        // SuspendOnClose: record (and politely close) the tracked windows
        // BEFORE Reset hands them back to the monitors.
        if (_config.SuspendOnClose)
            _suspend.SuspendTrackedWindows();
        _wm.SavePositions();
        _wm.Reset();
        _wm.Dispose();
        _navigator.Dispose();
        _overview.Dispose();
        _desktops.Dispose();
        _search.Dispose();
        _minimap.Dispose();
        // Audio highlight dies with its consumers (overview grid, minimap):
        // the service stops its timer first, then the COM enumerator releases.
        _audio.Dispose();
        _audioMonitor.Dispose();
        _wallpaper?.Dispose();
        _vds.Dispose();
        _config.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        Application.Exit();
    }

    private static Icon CreateIcon()
    {
        using var bmp = new Bitmap(TrayIconSizePx, TrayIconSizePx);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var pen = new Pen(Color.White, IconLineWidth);
        int cx = TrayIconSizePx / 2;
        int cy = TrayIconSizePx / 2;
        int len = IconArrowLength;
        int arrow = IconArrowHead;

        g.DrawLine(pen, cx - len, cy, cx + len, cy);
        g.DrawLine(pen, cx - len, cy, cx - len + arrow, cy - arrow);
        g.DrawLine(pen, cx - len, cy, cx - len + arrow, cy + arrow);
        g.DrawLine(pen, cx + len, cy, cx + len - arrow, cy - arrow);
        g.DrawLine(pen, cx + len, cy, cx + len - arrow, cy + arrow);

        g.DrawLine(pen, cx, cy - len, cx, cy + len);
        g.DrawLine(pen, cx, cy - len, cx - arrow, cy - len + arrow);
        g.DrawLine(pen, cx, cy - len, cx + arrow, cy - len + arrow);
        g.DrawLine(pen, cx, cy + len, cx - arrow, cy + len - arrow);
        g.DrawLine(pen, cx, cy + len, cx + arrow, cy + len - arrow);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            // Icon.FromHandle doesn't take ownership of the HICON, so returning
            // it directly strands the native handle for the process lifetime.
            // Clone into a self-contained managed Icon and free the original.
            using var native = Icon.FromHandle(hIcon);
            return (Icon)native.Clone();
        }
        finally
        {
            PInvoke.DestroyIcon(new HICON(hIcon));
        }
    }

    private static readonly string LogPath = Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "canvas_debug.log");

    internal static void Log(string msg)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n"); }
        catch { }
    }
}
