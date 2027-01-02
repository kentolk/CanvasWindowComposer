using System;
using System.Diagnostics;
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
    private readonly SceneStore _scenes;
    private readonly SceneService _sceneService;
    private readonly EcoQosService _eco;
    private readonly AutomationService _automation;
    private readonly TopologyProfileService _topology;
    private readonly CompanionLinkService _companion;
    private readonly AutoSuspendService _autoSuspend;
    private readonly InputSuspensionCoordinator _inputPause;
    private readonly AudioSessionMonitor _audioMonitor;
    private readonly AudioHighlightService _audio;
    private readonly TrackedWindowMetadata _windowMetadata;
    private readonly ClusterGroupStore _clusterGroups;
    private readonly WindowPositionStore _positions;
    private readonly FocusPulseService _focusPulse;
    private readonly TabStackService _tabStack;
    private readonly TabStripOverlay _tabStrip;
    private readonly WindowShadeService _shade;
    private readonly IpcServer? _ipc;
    private readonly DesktopWallpaperHost? _wallpaper;
    private readonly RulesFileWatcher _rulesWatcher;
    private HudToast? _hud;
    private MinimapSettingsPopup? _minimapSettings;
    private bool _enabled = true;

    public TrayApp(IClock? clock = null, IScreens? screens = null)
    {
        _clock = clock ?? SystemClock.Instance;
        _screens = screens ?? WinFormsScreens.Instance;
        _config = new AppConfig();
        _config.Load();
        _config.StartObservingChanges();
        // Before any overlay is constructed: the palette and their Opacity
        // assignments read the High Contrast state at build time.
        bool highContrast = HighContrastDetector.IsHighContrastOn();
        OverlayPalette.ConfigureHighContrast(highContrast);
        if (highContrast) Log("High contrast on: overlay palette adapted, overlays fully opaque");
        GridRenderer.CompileShaders();
        MinimapRenderer.CompileShaders();

        var winApi = new Win32WindowApi(_screens);
        _vds = new VirtualDesktopService();
        _canvas = new Canvas();
        _input = new Win32InputRouter(_config, Log);
        var rulesStore = new WindowRulesStore();
        rulesStore.Load();
        _positions = new WindowPositionStore();
        _positions.Load();
        var sessionStore = new SessionStore();
        sessionStore.Load();
        _scenes = new SceneStore();
        _scenes.Load();
        _clusterGroups = new ClusterGroupStore();
        _clusterGroups.Load();
        _windowMetadata = new TrackedWindowMetadata();
        var windowMetadata = _windowMetadata;
        _suspend = new SuspendService(_canvas, winApi, windowMetadata, rulesStore, sessionStore,
            new WindowSnapshotCapture(), new ProcessLauncher(), _config);
        _wm = new WindowManager(_canvas, winApi, _config, _input, _clock, _vds, useAsyncProjection: true,
            rules: rulesStore, metadata: windowMetadata, positions: _positions,
            sessionRestore: _suspend.ConsumeMatch);
        // Tab stacks (step 13): Ctrl-dropped windows share one rect. Built
        // before anti-overlap because stacked members share their rect by
        // design and the solver must never push them apart.
        _tabStrip = new TabStripOverlay();
        _tabStack = new TabStackService(_canvas, _wm, winApi, _input, _config,
            strip: _tabStrip, activate: hWnd => PInvoke.SetForegroundWindow((HWND)hWnd));
        // Window Shade (step 21): shade really resizes the window to the strip
        // and the canvas world rect follows — no regions involved at all.
        _shade = new WindowShadeService(_canvas, winApi, _input, _config, windowMetadata, log: Log);
        // Audio highlight (step 17): the session monitor and the highlight
        // service exist before the overview and the minimap because both of
        // those consume the service; EcoQoS consumes the raw monitor.
        _audioMonitor = new AudioSessionMonitor(Log);
        _audio = new AudioHighlightService(_canvas, winApi, _audioMonitor, _config, _clock, Log);
        // Inactive tab-stack members stay out of the overview: only the visible
        // tab is selectable there (the parked ones keep rendering underneath).
        _overview = new OverviewManager(_canvas, _wm, winApi, _input, _config, _screens, windowMetadata, _suspend, _positions, _audio,
            hiddenStackMember: hWnd =>
            {
                var stack = _tabStack.Store.StackOf(hWnd);
                return stack is not null && stack.Active != hWnd;
            });
        _overview.Warmup();
        _foreground = new ForegroundCoordinator(
            _canvas, _overview, _input, _clock, _screens, _config, winApi.GetForegroundWindow);
        _desktops = new DesktopStateCache(_canvas, _wm, _overview, _vds);
        _navigator = new CanvasNavigator(
            _canvas, _wm, _input, winApi, _screens, _config, _clock, windowMetadata, _positions);
        // Portals fly the camera through the navigator and die with their source
        // window, so they are constructed right after it.
        _portal = new PortalManager(_canvas, _wm, winApi, _screens, _input, _navigator);
        _gestures = new WindowGestureCoordinator(_canvas, _wm, _input, windowMetadata, rulesStore, winApi, _screens,
            groups: _clusterGroups);
        // Tab stacks sync the shared rect at the same landing points; the
        // Ctrl-drop event turns a drag-onto-a-window into a stack change.
        _gestures.GestureCompleted += _tabStack.OnWindowLanded;
        _navigator.FitApplied += _tabStack.OnWindowLanded;
        _gestures.StackDropRequested += _tabStack.OnStackDropRequested;
        _workspaces = new WorkspaceManager(_canvas, _wm, _input, _screens, _config,
            positions: _positions, moveDraggedWindow: _gestures.MoveDraggedWindowWithCamera,
            groups: _clusterGroups);
        _edgePan = new EdgePanService(_canvas, _wm, _screens, _config, _input, _gestures, _clock);
        // Scene switching (step 22): capture/replay the live canvas; the tray
        // menu, the launcher and the IPC dispatcher all share this instance.
        _sceneService = new SceneService(_scenes, _canvas, winApi, _workspaces, _suspend,
            new ProcessLauncher(), _wm, Log);
        _launcher = new LauncherService(new WindowSearchService(_canvas, winApi), _suspend,
            _positions, scenes: _scenes);
        _focusFollow = new FocusFollowMouseService(
            _canvas, winApi, _config, _clock,
            () => _overview.CurrentMode == OverviewMode.Hidden,
            windowMetadata, rulesStore);
        // EcoQoS (step 20): built before the IPC dispatcher so eco.status /
        // eco.toggle can reach it; the timer only runs while the flag is on.
        _eco = new EcoQosService(_canvas, winApi, _screens, _config,
            new Win32ProcessThrottleApi(), _clock, windowMetadata, rulesStore, _audioMonitor,
            _shade.IsShaded);
        // Focus pulse (step 19): a soft frame around newly focused windows;
        // built before the automation service so pause-effects/resume-effects
        // reach it.
        _focusPulse = new FocusPulseService(_canvas, winApi, _screens, _config, _input, _clock);
        // Automation (step 23): rules fire engine actions on the live services;
        // built before the IPC dispatcher so 'rules.reload' reaches it too.
        _automation = new AutomationService(_canvas, winApi, _wm, _input, _screens, _config,
            _workspaces, _sceneService, _suspend, _eco, _edgePan, new ProcessLauncher(),
            virtualDesktops: _vds, audio: _audio, clock: _clock,
            command: RunLauncherCommand, log: Log, focusPulse: _focusPulse);
        // Topology profiles (step 24): a monitor change snapshots the camera
        // and layout of the old topology and restores the saved one — or
        // pulls windows back into view — on the new topology.
        _topology = new TopologyProfileService(_canvas, winApi, _wm, _workspaces, _screens,
            log: Log);
        // Companion links (step 26): a rule's companionProcess/companionExe
        // pulls (or launches) the reference window next to the main window.
        _companion = new CompanionLinkService(_canvas, winApi, _wm, _input,
            rulesStore, new ProcessLauncher(), windowMetadata, log: Log);
        // Auto-suspend (step 26): once a minute, windows idle far off every
        // monitor are politely suspended through SuspendService — the ghost
        // card and the launcher bring them back.
        _autoSuspend = new AutoSuspendService(_canvas, winApi, _screens, _config, _suspend,
            _clock, windowMetadata, rulesStore, _audioMonitor, log: Log);
        // Game-mode input pause (user report: mouse lag / "capture" in EAC
        // games, occasionally outside them too): the auto half releases the
        // global input chain while a borderless-fullscreen game holds the
        // foreground, or whenever an EasyAntiCheat process is alive (user
        // directive: process alone triggers); the manual half is Ctrl+Alt+I /
        // the tray item.
        _inputPause = new InputSuspensionCoordinator(
            _input,
            new FullscreenDetector(
                getRect: winApi.GetWindowRect,
                getProcessId: winApi.GetWindowProcessId,
                getClassName: GetWindowClassNameSafe,
                isCanvasWindow: _canvas.HasWindow,
                getPrimaryBounds: () => _screens.PrimaryBounds,
                ownProcessId: (uint)Environment.ProcessId),
            autoEnabled: () => _config.EnableFullscreenInputPause,
            anticheat: new EasyAntiCheatDetector(),
            log: Log);
        _input.ToggleCursorPanHotkey += OnToggleCursorPan;
        _input.PortalHotkey += OnPortalHotkey;
        _input.PeekHotkey += OnPeekHotkey;
        _input.InputPauseHotkey += OnToggleInputPause;
        _input.ShadeHotkey += OnToggleShadeHotkey;
        // Hot reload for window_rules.json (same debounce idiom as the
        // automation-rules and config.ini watchers): every consumer queries
        // the store live, so one re-read reaches the app; border modes on
        // already-tracked windows are re-applied through the hook
        // RefreshBorderModes was built for.
        _rulesWatcher = new RulesFileWatcher(rulesStore.FilePath, () =>
        {
            rulesStore.Load();
            _wm.RefreshBorderModes();
            Log($"rules: window_rules.json reloaded ({rulesStore.Rules.Count} rules)");
        });
        // Startup-gated (EnableIpc): flipping the flag needs an app restart.
        // Step 25 wiring: window landing, layout toggles, pid resolution,
        // screenshot capture and rules reload all come from the live services;
        // step 20 adds eco.status/eco.toggle on the EcoQoS service.
        if (_config.EnableIpc)
            _ipc = new IpcServer(new IpcDispatcher(_canvas, _workspaces, _positions, _suspend, _portal,
                windows: _wm, navigator: _navigator, api: winApi, capture: new WindowSnapshotCapture(),
                input: _input,
                setForeground: hWnd => PInvoke.SetForegroundWindow((HWND)hWnd),
                snapshotsDir: _suspend.SnapshotsDir,
                eco: _eco,
                scenes: _sceneService,
                automation: _automation));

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
            _wm, _positions, _suspend, _audio);
        _minimap.FadeHoldMs = _config.MinimapHoldSeconds * 1000L;
        // Ctrl+Alt minimap suite: LMB toggles visibility (or grabs the map
        // while it is unpinned), RMB opens the settings popup, MMB pans the
        // camera (the raw-input side reads the same hit test). Interactivity
        // is gated on the Ctrl+Alt hold: held -> the map wakes up and takes
        // the mouse, released -> it goes back to being a click-through HUD.
        // The hit test lets the router keep Ctrl+Alt+LMB over a window for
        // the Alt window gesture instead (Ctrl = single-window drag /
        // Ctrl-drop stack).
        _input.MinimapHitTest = (x, y) => _minimap.Visible && _minimap.IsOver(new Point(x, y));
        _input.MinimapLeftPressed += OnMinimapLeftPressed;
        _input.MinimapSettingsRequested += (_, _) => ToggleMinimapSettings();
        // One grab is either the map move or a window drag; each target
        // ignores the call when its drag is not the active one.
        _input.MinimapDragMoved += (x, y) =>
        {
            var point = new Point(x, y);
            _minimap.DragScreenTo(point);
            _minimap.DragWindowTo(point);
        };
        _input.MinimapDragEnded += () =>
        {
            _minimap.EndScreenDrag();
            _minimap.EndWindowDrag();
        };
        _input.CtrlAltHoldChanged += held => _minimap.SetInteractive(held);
        // An external config.ini edit reloads MinimapHoldSeconds too; the
        // settings popup only refreshes the map on its own write path.
        _config.Changed += OnConfigChanged;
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
        var pauseInputItem = new ToolStripMenuItem(
            "Pause Input for Games (Ctrl+Alt+I)", null, (_, _) => OnToggleInputPause());
        var autoPauseInputItem = new ToolStripMenuItem(
            "Auto-Pause Input (Fullscreen Games / EasyAntiCheat)", null, OnToggleAutoPauseInput)
        {
            Checked = _config.EnableFullscreenInputPause
        };
        // The checkmarks of every config-backed toggle re-sync when the tray
        // menu opens (below): the flags also flip through IPC, the launcher and
        // config-file edits. Per-item DropDown.Opening resync was dead code —
        // a leaf item's own dropdown never opens — so the checkmark could stay
        // stale after launch and the first click flipped a working feature off.
        var ecoQosItem = new ToolStripMenuItem(
            "EcoQoS (throttle off-screen windows)", null, (_, _) => OnToggleEcoQos())
        {
            Checked = _config.EnableEcoQos
        };
        var audioHighlightItem = new ToolStripMenuItem(
            "Audio Highlight (pulse sounding windows)", null, OnToggleAudioHighlight)
        {
            Checked = _config.EnableAudioHighlight
        };
        var tabStacksItem = new ToolStripMenuItem(
            "Tab Stacks (Ctrl-drop onto window)", null, (_, _) => OnToggleTabStacks())
        {
            Checked = _config.EnableTabStacks
        };
        var scenesItem = new ToolStripMenuItem("Scenes");
        scenesItem.DropDownItems.Add(new ToolStripMenuItem("Save Current Scene", null, OnSaveScene));
        scenesItem.DropDownItems.Add(new ToolStripSeparator());
        // Scene rows are rebuilt every time the menu opens, so a deletion
        // through IPC never leaves a stale entry behind.
        scenesItem.DropDown.Opening += (_, _) => RebuildSceneItems(scenesItem);
        var clustersItem = new ToolStripMenuItem("Clusters");
        clustersItem.DropDownItems.Add(new ToolStripMenuItem("Group Windows Around Focus", null, OnGroupCluster));
        clustersItem.DropDownItems.Add(new ToolStripMenuItem("Ungroup Focused Window", null, OnUngroupFocused));
        var anchorsItem = new ToolStripMenuItem("Anchors");
        anchorsItem.DropDownItems.Add(new ToolStripMenuItem("Save Anchor Here", null, OnSaveAnchor));
        anchorsItem.DropDownItems.Add(new ToolStripSeparator());
        // Anchor rows rebuild on every menu opening (same as scenes): anchors
        // also change through the launcher and direct window_positions.json edits.
        anchorsItem.DropDown.Opening += (_, _) => RebuildAnchorItems(anchorsItem);
        var shadeItem = new ToolStripMenuItem("Window Shade");
        shadeItem.DropDownItems.Add(new ToolStripMenuItem("Shade Focused Window", null, OnShadeFocusedWindow));
        shadeItem.DropDownItems.Add(new ToolStripMenuItem("Expand All Strips", null, OnExpandAllStrips));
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
        menu.Items.Add(pauseInputItem);
        menu.Items.Add(autoPauseInputItem);
        menu.Items.Add(audioHighlightItem);
        menu.Items.Add(ecoQosItem);
        menu.Items.Add(tabStacksItem);
        menu.Items.Add(scenesItem);
        menu.Items.Add(clustersItem);
        menu.Items.Add(anchorsItem);
        menu.Items.Add(shadeItem);
        menu.Items.Add(refreshItem);
        menu.Items.Add(openConfigItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        menu.Opening += (_, _) =>
        {
            showScreenFixedItem.Checked = _config.ShowScreenFixedWindowsDuringPan;
            autoGridItem.Checked = _config.AutoGridNewWindows;
            followFocusItem.Checked = _config.FollowFocusedWindows;
            pauseInputItem.Checked = _inputPause.ManualPause;
            autoPauseInputItem.Checked = _config.EnableFullscreenInputPause;
            audioHighlightItem.Checked = _config.EnableAudioHighlight;
            ecoQosItem.Checked = _config.EnableEcoQos;
            tabStacksItem.Checked = _config.EnableTabStacks;
        };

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
        _inputPause.Tick();
    }

    /// <summary>
    /// Ctrl+Alt+I / tray: the manual half of the game-mode input pause. The
    /// HUD reports the effective state — the auto half can keep the pause on
    /// after the manual one turns off while a game still holds the foreground.
    /// </summary>
    private void OnToggleInputPause()
    {
        _inputPause.ToggleManual();
        bool suspended = _inputPause.ManualPause || _inputPause.AutoPause;
        ShowHud(suspended
            ? "Input pause: on — hooks released for games"
            : "Input pause: off");
    }

    private void OnConfigChanged()
    {
        _minimap.FadeHoldMs = _config.MinimapHoldSeconds * 1000L;
    }

    private void OnToggleAutoPauseInput(object? sender, EventArgs e)
    {
        bool enabled = !_config.EnableFullscreenInputPause;
        _config.SetEnableFullscreenInputPause(enabled);

        if (sender is ToolStripMenuItem item)
            item.Checked = enabled;

        Log($"Input auto-pause in fullscreen: {(enabled ? "enabled" : "disabled")} (user toggle)");
    }

    private static unsafe string? GetWindowClassNameSafe(IntPtr hWnd)
    {
        Span<char> buf = stackalloc char[256];
        int len;
        fixed (char* p = buf)
            len = PInvoke.GetClassName((HWND)hWnd, new PWSTR(p), buf.Length);
        return len <= 0 ? null : new string(buf[..len]);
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
        // Refresh clears every region system-wide (the escape hatch for a
        // crashed process that left a shade strip behind), so expand the
        // bookkeeping too — otherwise a revived window keeps a phantom strip.
        _shade.ExpandAll();
        _wm.RefreshAllWindows();
    }

    private void OnShadeFocusedWindow(object? sender, EventArgs e)
    {
        if (!_config.EnableWindowShade)
        {
            Log("shade: EnableWindowShade is off in config.ini");
            return;
        }
        _shade.ToggleShadeFocused();
    }

    /// <summary>
    /// Ctrl+Alt+H: shade/expand the focused window. The tray menu steals
    /// focus when opened, so this binding is the practical entry. The strip
    /// appearing or vanishing is the feedback itself; only the off-flag case
    /// needs a HUD.
    /// </summary>
    private void OnToggleShadeHotkey()
    {
        if (!_config.EnableWindowShade)
        {
            ShowHud("Window Shade: off (EnableWindowShade in config.ini)");
            return;
        }
        _shade.ToggleShadeFocused();
    }

    private void OnExpandAllStrips(object? sender, EventArgs e)
    {
        _shade.ExpandAll();
        Log("shade: all strips expanded");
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

    /// <summary>
    /// Ctrl+Alt+LMB: over the map, a window rect under the cursor drags that
    /// window; Shift-held (or an empty map area) drags the map itself,
    /// pinned or not. Anywhere else it toggles the map's visibility — for a
    /// pinned map an empty-area click is the hide gesture. The hook consumed
    /// the click before the form saw it; this is the only routing.
    /// </summary>
    private void OnMinimapLeftPressed(int x, int y)
    {
        var point = new Point(x, y);
        if (_minimap.Visible && _minimap.IsOver(point))
        {
            bool shift = KeyState.IsDown((int)VIRTUAL_KEY.VK_SHIFT);
            if (shift)
            {
                _minimap.BeginScreenDrag(point);
                return;
            }

            IntPtr hWnd = _minimap.HitTestAtScreen(point);
            if (hWnd != IntPtr.Zero && _minimap.BeginWindowDragAt(hWnd, point))
                return;

            if (!_minimap.Pinned)
            {
                _minimap.BeginScreenDrag(point);
                return;
            }
        }
        _minimap.ToggleVisible();
    }

    /// <summary>
    /// Ctrl+Alt+RMB: open (or close) the minimap settings popup, anchored
    /// above the map and clamped into the working area.
    /// </summary>
    private void ToggleMinimapSettings()
    {
        if (_minimapSettings is { Visible: true })
        {
            _minimapSettings.Close();
            return;
        }
        _minimapSettings?.Dispose();

        var popup = new MinimapSettingsPopup(_minimap, _config);
        var area = Screen.FromPoint(_minimap.Location).WorkingArea;
        int px = Math.Clamp(_minimap.Location.X, area.Left, Math.Max(area.Left, area.Right - popup.Width));
        int py = _minimap.Location.Y - popup.Height - 4;
        if (py < area.Top)
            py = Math.Min(area.Bottom - popup.Height, _minimap.Location.Y + _minimap.Height + 4);
        popup.Location = new Point(px, py);
        _minimapSettings = popup;
        popup.Show();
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
        ShowHud(_config.EnableCursorPan ? "Cursor pan: enabled" : "Cursor pan: disabled");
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
            case LauncherItemKind.Scene:
                if (item.SceneName is { } sceneName) _sceneService.Load(sceneName);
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
            case LauncherCommands.SuspendFront:
                {
                    // "Front" means the window that was in front when the
                    // launcher opened: Show()/Activate() made the overlay
                    // itself the foreground by the time a command runs, so
                    // re-reading it here would suspend nothing.
                    bool suspended = _suspend.SuspendFrontWindow(_search.ForegroundWindowAtOpen);
                    ShowHud(suspended
                        ? "Suspend Front: window suspended"
                        : "Suspend Front: nothing to suspend in front");
                    break;
                }
            case LauncherCommands.ToggleEdgePan: OnToggleCursorPan(); break;
            case LauncherCommands.PortalAdd: _portal.AddPortalAtCursor(); break;
            case LauncherCommands.ToggleEcoQos: OnToggleEcoQos(); break;
            case LauncherCommands.Exit: OnExit(null, EventArgs.Empty); break;
        }
    }

    /// <summary>
    /// Flip the EcoQoS flag (persisted through the config, hot reload re-applies
    /// the service) — the tray item, the launcher command and IPC eco.toggle
    /// all funnel here through EcoQosService.ToggleEnabled.
    /// </summary>
    private void OnToggleEcoQos()
    {
        bool next = _eco.ToggleEnabled();
        Log($"EcoQoS: {(next ? "enabled" : "disabled")} (user toggle)");
        ShowHud(next ? "EcoQoS: enabled" : "EcoQoS: disabled");
    }

    /// <summary>
    /// Toggle the step-17 audio highlight (pulsing overview frame + minimap
    /// dot for windows whose process sounds). Persisted to config.ini; the
    /// service re-applies itself through the config Changed event.
    /// </summary>
    private void OnToggleAudioHighlight(object? sender, EventArgs e)
    {
        bool enabled = !_config.EnableAudioHighlight;
        _config.SetEnableAudioHighlight(enabled);

        if (sender is ToolStripMenuItem item)
            item.Checked = enabled;

        ShowHud(enabled ? "Audio Highlight: enabled" : "Audio Highlight: disabled");
    }

    /// <summary>
    /// Toggle the step-13 tab stacks (Ctrl-drop onto a window groups them;
    /// Ctrl+Alt+PageDown cycles). Switching off tears every stack down via
    /// the config Changed event.
    /// </summary>
    private void OnToggleTabStacks()
    {
        bool next = !_config.EnableTabStacks;
        _config.SetEnableTabStacks(next);
        Log($"Tab Stacks: {(next ? "enabled" : "disabled")} (user toggle)");
        ShowHud(next ? "Tab Stacks: enabled" : "Tab Stacks: disabled");
    }

    /// <summary>
    /// Bottom-centre HUD notification for launcher commands and state toggles
    /// (user report: activating a command gave no feedback at all). An earlier
    /// toast is replaced; each one closes itself after its lifetime.
    /// </summary>
    private void ShowHud(string text)
    {
        _hud?.Close();
        _hud = new HudToast(text);
        _hud.Show();
    }

    // ==================== manual cluster groups (step 11) ====================

    /// <summary>
    /// Groups the windows sitting around the focused one (BFS neighbourhood,
    /// Pinned/Fixed/Minimized filtered out) into a manual group — members keep
    /// dragging, moving and transporting together even when they drift apart.
    /// </summary>
    private void OnGroupCluster(object? sender, EventArgs e)
    {
        IntPtr focus = PInvoke.GetForegroundWindow();
        if (focus == IntPtr.Zero) return;

        if (_clusterGroups.PruneDead(_canvas.HasWindow))
            _clusterGroups.Save();

        var windows = SnapCluster.FromCanvas(_canvas, _windowMetadata);
        var group = _clusterGroups.CreateGroup(SnapCluster.FindCluster(windows, focus));
        if (group is null)
        {
            Log("clusters: the focused window has no groupable neighbours");
            return;
        }
        _clusterGroups.Save();
        Log($"clusters: group {group.Id} holds {group.Members.Count} windows");
    }

    private void OnUngroupFocused(object? sender, EventArgs e)
    {
        IntPtr focus = PInvoke.GetForegroundWindow();
        if (focus == IntPtr.Zero) return;
        if (!_clusterGroups.RemoveMember(focus)) return;
        _clusterGroups.Save();
        Log("clusters: focused window removed from its group");
    }

    // ==================== canvas anchors ====================

    private void OnSaveAnchor(object? sender, EventArgs e)
    {
        string? name = PromptText("Save Anchor", "Anchor name:");
        if (string.IsNullOrWhiteSpace(name)) return;

        // The anchor stores the camera origin — the same coordinate the
        // launcher jump (JumpToPoint) and the directional navigation consume.
        string id = "anchor-" + Guid.NewGuid().ToString("N")[..8];
        var anchors = _positions.Anchors.ToList();
        anchors.Add(new CanvasAnchor(id, name.Trim(), _canvas.CamX, _canvas.CamY));
        _positions.SetAnchors(anchors);
        Log($"anchors: saved '{name.Trim()}' at camera ({_canvas.CamX:F0}, {_canvas.CamY:F0})");
    }

    private void RebuildAnchorItems(ToolStripMenuItem anchorsItem)
    {
        // The first two rows (save + separator) are static; everything below
        // is rebuilt from the store on every menu opening.
        while (anchorsItem.DropDownItems.Count > 2)
            anchorsItem.DropDownItems.RemoveAt(2);

        foreach (var anchor in _positions.Anchors)
        {
            string anchorId = anchor.Id;
            string anchorName = string.IsNullOrWhiteSpace(anchor.Name) ? anchorId : anchor.Name;
            double anchorX = anchor.X;
            double anchorY = anchor.Y;

            anchorsItem.DropDownItems.Add(new ToolStripMenuItem(anchorName, null,
                (_, _) => _workspaces.JumpToPoint(anchorName, anchorX, anchorY)));
            anchorsItem.DropDownItems.Add(new ToolStripMenuItem("Remove " + anchorName, null,
                (_, _) =>
                {
                    _positions.SetAnchors(_positions.Anchors.Where(a => a.Id != anchorId).ToList());
                    Log($"anchors: removed '{anchorName}'");
                }));
        }
    }

    // ==================== workspace scenes (step 22) ====================

    private void OnSaveScene(object? sender, EventArgs e)
    {
        string? name = PromptText("Save Scene", "Scene name:");
        if (string.IsNullOrWhiteSpace(name)) return;
        _sceneService.Capture(name!);
        Log($"scene '{name}' saved");
    }

    private void RebuildSceneItems(ToolStripMenuItem scenesItem)
    {
        // The first two rows (save + separator) are static; everything below
        // is scene rows rebuilt from the store on every menu opening.
        while (scenesItem.DropDownItems.Count > 2)
            scenesItem.DropDownItems.RemoveAt(2);

        foreach (var scene in _sceneService.Scenes)
        {
            string sceneName = scene.Name;
            scenesItem.DropDownItems.Add(new ToolStripMenuItem(
                sceneName, null, (_, _) => _sceneService.Load(sceneName)));
        }
    }

    /// <summary>
    /// Small modal text prompt (scene name, anchor name) — WinForms glue,
    /// kept out of the tests like the rest of the menu construction.
    /// </summary>
    private static string? PromptText(string title, string labelText)
    {
        using var dialog = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(300, 100),
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
        };
        var label = new Label { Text = labelText, AutoSize = true, Location = new Point(10, 12) };
        var box = new TextBox { Location = new Point(10, 32), Width = 280 };
        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Location = new Point(120, 62) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(210, 62) };
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        dialog.Controls.Add(label);
        dialog.Controls.Add(box);
        dialog.Controls.Add(ok);
        dialog.Controls.Add(cancel);

        return dialog.ShowDialog() == DialogResult.OK ? box.Text.Trim() : null;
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
        SafeShutdown("timer", () => _bgTimer.Dispose());
        SafeShutdown("ipc", () => _ipc?.Dispose());
        // Automation first among the services: no rule may fire an action
        // into the services disposed below, and Dispose hands back a dim
        // override still held by a game-mode episode.
        SafeShutdown("automation", () => _automation.Dispose());
        SafeShutdown("focusPulse", () => _focusPulse.Dispose());
        SafeShutdown("topology", () => _topology.Dispose());
        SafeShutdown("autoSuspend", () => _autoSuspend.Dispose());
        SafeShutdown("companion", () => _companion.Dispose());
        _input.ToggleCursorPanHotkey -= OnToggleCursorPan;
        _input.PortalHotkey -= OnPortalHotkey;
        _input.PeekHotkey -= OnPeekHotkey;
        _input.InputPauseHotkey -= OnToggleInputPause;
        _input.ShadeHotkey -= OnToggleShadeHotkey;
        _config.Changed -= OnConfigChanged;
        SafeShutdown("edgePan", () => _edgePan.Dispose());
        SafeShutdown("focusFollow", () => _focusFollow.Dispose());
        // EcoQoS restore must happen while the Win32 api is untouched: every
        // throttled process leaves EcoQoS on shutdown, no exclusions.
        SafeShutdown("eco", () => _eco.Dispose());
        // Portals close their DWM thumbnails before the navigator they fly
        // through is disposed.
        SafeShutdown("portal", () => _portal.Dispose());
        SafeShutdown("tabStack", () => _tabStack.Dispose());
        SafeShutdown("tabStrip", () => _tabStrip.Dispose());
        // Shade dies next: its guaranteed ExpandAll restores every window size.
        SafeShutdown("shade", () => _shade.Dispose());
        SafeShutdown("gestures", () => _gestures.Dispose());
        SafeShutdown("foreground", () => _foreground.Dispose());
        SafeShutdown("input", () => _input.Dispose());
        // Workspaces dispose first: a peek still in flight restores its camera
        // through WindowManager, which Reset/Dispose below would tear down.
        SafeShutdown("workspaces", () => _workspaces.Dispose());
        // SuspendOnClose: record (and politely close) the tracked windows
        // BEFORE Reset hands them back to the monitors.
        SafeShutdown("suspend", () =>
        {
            if (_config.SuspendOnClose)
                _suspend.SuspendTrackedWindows();
        });
        SafeShutdown("savePositions", () => _wm.SavePositions());
        SafeShutdown("reset", () => _wm.Reset());
        SafeShutdown("windowManager", () => _wm.Dispose());
        SafeShutdown("navigator", () => _navigator.Dispose());
        SafeShutdown("overview", () => _overview.Dispose());
        SafeShutdown("desktops", () => _desktops.Dispose());
        SafeShutdown("search", () => _search.Dispose());
        SafeShutdown("hud", () => _hud?.Dispose());
        SafeShutdown("minimapSettings", () => _minimapSettings?.Dispose());
        SafeShutdown("minimap", () => _minimap.Dispose());
        // Audio highlight dies with its consumers (overview grid, minimap):
        // the service stops its timer first, then the COM enumerator releases.
        SafeShutdown("audio", () => _audio.Dispose());
        SafeShutdown("audioMonitor", () => _audioMonitor.Dispose());
        SafeShutdown("wallpaper", () => _wallpaper?.Dispose());
        SafeShutdown("rulesWatcher", () => _rulesWatcher.Dispose());
        SafeShutdown("vds", () => _vds.Dispose());
        SafeShutdown("config", () => _config.Dispose());
        _trayIcon.Visible = false;
        SafeShutdown("trayIcon", () =>
        {
            // NotifyIcon.Dispose disposes its ContextMenuStrip.
            _trayIcon.Dispose();
        });
        Application.Exit();
    }

    /// <summary>
    /// Shutdown steps are isolated: a failing teardown must not skip the
    /// remaining ones — above all the state-restoring steps (eco restore,
    /// shade expand, position save) and the final Application.Exit.
    /// </summary>
    private static void SafeShutdown(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"TrayApp shutdown step '{what}' failed: {ex}");
        }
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

    /// <summary>
    /// The 5s heartbeat alone grows the log past this in a couple of weeks,
    /// so rotation keeps one rolled copy (.1) instead of unbounded growth.
    /// </summary>
    internal const long LogMaxBytes = 8 * 1024 * 1024;

    internal static void Log(string msg)
    {
        try
        {
            RotateLogIfNeeded(LogPath, LogMaxBytes);
            File.AppendAllText(LogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}\n");
        }
        catch { }
    }

    /// <summary>Rolls <paramref name="path"/> over to .1 once it reaches the cap.</summary>
    internal static void RotateLogIfNeeded(string path, long maxBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < maxBytes) return;

        string rolled = path + ".1";
        File.Delete(rolled);
        File.Move(path, rolled);
    }
}
