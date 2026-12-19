using System;
using System.Collections.Generic;
using System.IO;

namespace CanvasDesktop;

/// <summary>
/// User-toggleable feature flags. Implementations may be backed by a config
/// file (<see cref="AppConfig"/>) or a fake (tests).
/// </summary>
internal interface IAppConfig
{
    bool DisableSearch { get; }
    bool DisableAltPan { get; }
    bool DisableGreedyDraw { get; }
    bool ShowScreenFixedWindowsDuringPan { get; }

    /// <summary>
    /// When true, Alt+Q is not registered as a global hotkey, leaving it
    /// available to other apps. The overview can still be opened via the
    /// middle-click drag pan flow.
    /// </summary>
    bool DisableZoomHotkey { get; }

    /// <summary>
    /// When false (default), raw mouse deltas are passed through Windows'
    /// pointer acceleration curve before being applied to the canvas, so pan
    /// speed matches cursor speed and the cursor stays anchored to the same
    /// pixel of any window thumbnail under it. When true, raw HID deltas go
    /// to the canvas directly (1 mouse count = 1 canvas pixel) — useful if
    /// you've turned off "Enhance pointer precision" and want truly linear pan.
    /// </summary>
    bool DisableMouseCurve { get; }

    /// <summary>
    /// Column count for "Arrange in Grid" (Ctrl+Alt+G). Read at each arrange, so
    /// editing config.ini takes effect on the next invocation with no restart.
    /// Clamped to <see cref="GridArranger.MinColumns"/>..<see cref="GridArranger.MaxColumns"/>.
    /// </summary>
    int GridColumns { get; }

    /// <summary>
    /// Opt-in: holding the left button against a screen edge advances the canvas
    /// to the next window, for dragging a file into a window that isn't on
    /// screen. Off by default because it cannot be made precise — an OLE drag is
    /// invisible from outside the source process, so "button held at the edge"
    /// is the only available signal and it also describes selecting text to the
    /// edge of the screen.
    /// </summary>
    bool EnableDragEdgeNavigation { get; }

    /// <summary>
    /// When true, a window opened while the canvas is already a grid drops into
    /// the first free cell. When false the grid is on-demand only — Ctrl+Alt+G
    /// and the tray item still work, but nothing rearranges by itself.
    /// </summary>
    bool AutoGridNewWindows { get; }

    /// <summary>
    /// World position (top-left) of a Working Space slot, when the user has
    /// reassigned it at runtime (Shift+Ctrl+Alt+1-5). Returns false while the
    /// slot still sits at its default X-layout position.
    /// </summary>
    bool TryGetWorkspacePosition(int slot, out double x, out double y);

    /// <summary>Persist a reassigned Working Space position (config.ini).</summary>
    void SetWorkspacePosition(int slot, double x, double y);

    /// <summary>
    /// Whether focusing a window with no pixels on any monitor (outside the
    /// camera's view) brings the camera to it. On by default - the Alt+Tab
    /// teleport the user asked back. A window with anything at all on screen
    /// is left alone, and the vanish-suppression window keeps transient shell
    /// focus changes (for example Win+Space) from moving the camera.
    ///
    /// Does not gate Ctrl+Alt+middle-click, which is the user asking outright.
    /// </summary>
    bool FollowFocusedWindows { get; }

    /// <summary>
    /// Edge pan: when on, holding the cursor against a screen edge pans the
    /// canvas continuously. When off, dragging a window still scrolls the
    /// canvas once it passes an edge (drag-past-edge scrolling). Toggled by
    /// Ctrl+Alt+E; persisted as EnableCursorPan= in config.ini.
    /// </summary>
    bool EnableCursorPan { get; }

    /// <summary>
    /// Unified fuzzy launcher (step 14): when on, Alt+S opens the extended
    /// search that also ranks suspended apps, bookmarks, working spaces,
    /// anchors, Start Menu shortcuts and quick commands. Default true;
    /// persisted as EnableFuzzyLauncher= in config.ini.
    /// </summary>
    bool EnableFuzzyLauncher { get; }

    /// <summary>
    /// Hold-and-dive (step 15): when on, holding the Alt+Q overview hotkey
    /// past 180ms arms a dive — on release the camera dives into the target
    /// under the cursor (live window, ghost card, bookmark, working space, or
    /// the empty spot at zoom 1.0); a short tap stays the plain overview
    /// toggle. Esc restores the pre-hold camera. Default false; persisted as
    /// EnableHoldAndDive= in config.ini. Requires the Alt+Q hotkey itself
    /// (DisableZoomHotkey=false).
    /// </summary>
    bool EnableHoldAndDive { get; }

    /// <summary>
    /// Hold-to-peek (step 16): when on, holding a space-move key (Shift+Alt+1-5)
    /// past PeekHoldDelayMs previews that zone with a smooth camera flight and
    /// auto-returns on release; a short tap stays the plain teleport. The same
    /// hold on a window selected in the search overlay peeks at it without
    /// closing the search. Wheel / pan / click during a peek makes it
    /// permanent. Esc restores the pre-hold camera. Default true; persisted as
    /// EnableHoldToPeek= in config.ini.
    /// </summary>
    bool EnableHoldToPeek { get; }

    /// <summary>
    /// How long a space-move / search-overlay key must stay down before the
    /// press becomes a peek (milliseconds, clamped to 50..2000). Only read
    /// while EnableHoldToPeek is on. Default 220; persisted as
    /// PeekHoldDelayMs= in config.ini.
    /// </summary>
    int PeekHoldDelayMs { get; }

    /// <summary>
    /// EcoQoS (step 20): when on, a process whose EVERY tracked window has
    /// been off-screen for EcoQosDelaySec is throttled to EcoQoS execution
    /// speed. Protected: foreground, on-screen, pinned/Fixed-widget and
    /// rule-excluded windows, processes with audio (step 17), system
    /// processes (explorer, dwm, csrss), the app itself and
    /// EcoQosExcludeProcesses. Persisted as EnableEcoQos= in config.ini.
    /// </summary>
    bool EnableEcoQos { get; }

    /// <summary>
    /// How long every window of a process must stay off-screen before its
    /// EcoQoS throttle kicks in (seconds, clamped to 1..3600). Only read
    /// while EnableEcoQos is on. Default 15; persisted as EcoQosDelaySec=.
    /// </summary>
    int EcoQosDelaySec { get; }

    /// <summary>
    /// EcoQoS (step 20): when on, a throttled process also drops to the
    /// Below-normal priority class; the original class is saved and restored
    /// with the throttle. Default false; persisted as EcoQosLowerPriority=.
    /// </summary>
    bool EcoQosLowerPriority { get; }

    /// <summary>
    /// Comma-separated process names EcoQoS never throttles (e.g.
    /// "Photoshop, blender, ffmpeg, msbuild"). Case-insensitive, '.exe'
    /// suffix optional. Default empty; persisted as EcoQosExcludeProcesses=.
    /// </summary>
    string EcoQosExcludeProcesses { get; }

    /// <summary>
    /// Audio highlight (step 17): when on, windows whose process currently
    /// plays audio get a soft pulsing frame in the overview grid and a
    /// pulsing dot in the minimap. A pid must sound continuously for 800ms
    /// to light up and stays lit through pauses shorter than 1200ms.
    /// Default true; persisted as EnableAudioHighlight= in config.ini.
    /// </summary>
    bool EnableAudioHighlight { get; }

    /// <summary>
    /// How often the audio session monitor is polled while
    /// EnableAudioHighlight is on (milliseconds, clamped to 50..2000).
    /// Default 250; persisted as AudioPollIntervalMs= in config.ini.
    /// </summary>
    int AudioPollIntervalMs { get; }

    /// <summary>
    /// Meter peak level (0..1) above which a session counts as sounding
    /// (clamped to 0..1). Default 0.02; persisted as AudioPeakThreshold= in
    /// config.ini.
    /// </summary>
    double AudioPeakThreshold { get; }

    /// <summary>
    /// How long the minimap stays fully opaque after the last canvas change,
    /// in seconds, before the fade-out starts (clamped to 0..60). Default 2;
    /// persisted as MinimapHoldSeconds= in config.ini. A pinned minimap
    /// (Ctrl+Alt+RMB settings) ignores the fade entirely.
    /// </summary>
    int MinimapHoldSeconds { get; }

    /// <summary>
    /// Auto-suspend (step 26): minutes a window must stay unfocused, fully
    /// off every monitor, silent, unpinned, not a fixed widget and not
    /// rule-excluded before it is politely suspended (WM_CLOSE + snapshot);
    /// it comes back through its ghost card or the fuzzy launcher. The check
    /// runs once a minute. 0 (the default) disables the sweep; clamped to
    /// 0..10080 (a week). Persisted as AutoSuspendIdleMinutes= in config.ini.
    /// </summary>
    int AutoSuspendIdleMinutes { get; }

    /// <summary>
    /// Soft focus pulse (step 19): when on, a gentle 2px frame fades in and
    /// out around every newly focused tracked window (minimized, pinned and
    /// fullscreen windows are skipped). Default true; persisted as
    /// EnableFocusPulse= in config.ini. Hot reload applies.
    /// </summary>
    bool EnableFocusPulse { get; }

    /// <summary>
    /// Focus pulse (step 19): total pulse length in milliseconds — a 160ms
    /// sine ease-in rise plus the remaining fall. Clamped to 200..5000;
    /// default 500. Persisted as FocusPulseDurationMs= in config.ini.
    /// </summary>
    int FocusPulseDurationMs { get; }

    /// <summary>
    /// Focus pulse (step 19): the frame's peak opacity, clamped to
    /// 0.05..1.0; default 0.25. Persisted as FocusPulseMaxAlpha= in
    /// config.ini.
    /// </summary>
    double FocusPulseMaxAlpha { get; }

    /// <summary>
    /// Focus pulse (step 19): the frame color as #RRGGBB (any case);
    /// unparseable values fall back to #8AB4F8. Persisted as
    /// FocusPulseColor= in config.ini.
    /// </summary>
    string FocusPulseColor { get; }

    /// <summary>
    /// Anti-overlap (step 12): while on, a window that lands on top of
    /// others (drag/resize release, Alt+M fit or a newly discovered window)
    /// softly pushes the overlapping neighbours aside along the shortest
    /// axis, and Shift pressed mid-drag of a taken window plows the
    /// neighbours aside live while the drag runs. On by default; persisted
    /// as EnableAntiOverlap= in config.ini.
    /// </summary>
    bool EnableAntiOverlap { get; }

    /// <summary>
    /// Tab stacks (step 13): while on, Ctrl-dropping one window onto another
    /// groups them into a stack — a strip above the active tab switches
    /// members (wheel / Ctrl+Alt+PageDown / detach button) and every member
    /// shares one rect. On by default. Persisted as EnableTabStacks= in
    /// config.ini.
    /// </summary>
    bool EnableTabStacks { get; }

    /// <summary>
    /// Window Shade (step 21, experimental): while on, a window can be
    /// clipped to a thin top strip (ShadeStripHeightPx) WITHOUT resizing,
    /// with a compact plate floating over the strip. On by default; the tray
    /// "Window Shade" submenu shades/expands. Persisted as
    /// EnableWindowShade= in config.ini.
    /// </summary>
    bool EnableWindowShade { get; }

    /// <summary>
    /// Window Shade (step 21): the height of the shaded top strip, in screen
    /// pixels; clamped to 0-200. 0 makes every shade request refuse, so a
    /// strip never renders with a broken height. Default 34.
    /// Persisted as ShadeStripHeightPx= in config.ini.
    /// </summary>
    int ShadeStripHeightPx { get; }

    /// <summary>
    /// Anti-overlap (step 12): the clearance kept between the pushed window
    /// and its neighbour, in screen pixels; clamped to 0-50. Default 5.
    /// Persisted as AntiOverlapGapPx= in config.ini.
    /// </summary>
    int AntiOverlapGapPx { get; }

    void SetEnableEcoQos(bool value);

    /// <summary>
    /// Sets the minimap fade-hold time (clamped to 0..60 seconds), persists
    /// it and fires <see cref="Changed"/> — the Ctrl+Alt+RMB settings popup
    /// funnels through here.
    /// </summary>
    void SetMinimapHoldSeconds(int value);

    /// <summary>
    /// Sets the unfocused dim live (clamped to [0.1, 1.0]), persists it and
    /// fires <see cref="Changed"/> so the opacity sweep re-runs — the step-23
    /// automation "unfocused-opacity" action funnels through here.
    /// </summary>
    void SetUnfocusedOpacity(double value);

    /// <summary>
    /// Named-pipe IPC server: when on, the app listens for one-line JSON
    /// commands from external tools (the --msg CLI). Read at startup only —
    /// flipping it in config.ini needs an app restart. Default true;
    /// persisted as EnableIpc= in config.ini.
    /// </summary>
    bool EnableIpc { get; }

    /// <summary>
    /// Window placement mode for newly opened windows: 'default' or 'auto'.
    /// Read from config.ini (WindowPlacement=); anything unrecognised falls
    /// back to 'default'.
    /// </summary>
    string WindowPlacement { get; }

    /// <summary>
    /// When true, Alt+M (FitWindow: snap the front-most window to its
    /// monitor's working area) is not registered as a global hotkey, leaving
    /// it available to other apps.
    /// </summary>
    bool DisableFitHotkey { get; }

    /// <summary>
    /// When true, Shift+Alt+middle-click (FillFreeSpace: grow the window
    /// under the cursor into the largest free rectangle on its monitor) is
    /// ignored by the raw-mouse parser.
    /// </summary>
    bool DisableFillFreeSpace { get; }

    /// <summary>
    /// Enables the separate Ctrl+Alt+Space MRU cycle. The Windows Alt+Tab
    /// switcher remains owned by the operating system.
    /// </summary>
    bool EnableMruSwitcher { get; }

    /// <summary>
    /// What happens to windows suspended into the session (session.json)
    /// when the app exits: 'off' (do nothing), 'placeholders' (ghost cards
    /// on the overlay), or 'relaunch' (start the exe again at launch).
    /// Read from config.ini (RestoreWindowsMode=); anything unrecognised
    /// falls back to 'off'. Default 'off'.
    /// </summary>
    string RestoreWindowsMode { get; }

    /// <summary>
    /// When true, exiting suspends the app's tracked windows into the
    /// session store instead of only saving their positions. Persisted as
    /// SuspendOnClose= in config.ini; default false.
    /// </summary>
    bool SuspendOnClose { get; }

    /// <summary>
    /// Opt-in: an infinite-canvas wallpaper behind the desktop icons, hosted
    /// in the shell's WorkerW window (0x052C to Progman). Read at startup
    /// only — flipping it in config.ini needs an app restart, same as
    /// EnableIpc. Persisted as EnableInfiniteWallpaper=; default false.
    /// </summary>
    bool EnableInfiniteWallpaper { get; }

    /// <summary>
    /// Wallpaper content: 'dot_grid' (default — the canvas dot grid), 'tile'
    /// (WallpaperImagePath tiled across the canvas), or 'shader'
    /// (WallpaperShaderPath — a user HLSL pixel shader). Anything
    /// unrecognised falls back to 'dot_grid'. Persisted as WallpaperMode=.
    /// </summary>
    string WallpaperMode { get; }

    /// <summary>
    /// Image for 'tile' mode: an absolute path, or one relative to the config
    /// directory. A missing/unreadable file disables tiling (logged, with a
    /// dot-grid fallback). Persisted as WallpaperImagePath=.
    /// </summary>
    string WallpaperImagePath { get; }

    /// <summary>
    /// When true, 'tile' mode mirrors alternate tiles (mirror-wrap sampling)
    /// instead of plain wrapping. Persisted as WallpaperMirrorTile=.
    /// </summary>
    bool WallpaperMirrorTile { get; }

    /// <summary>
    /// HLSL source for 'shader' mode, compiled as the wallpaper pixel shader
    /// (entry point PSMain, ps_5_0). Absolute or config-directory-relative
    /// path; a compile failure falls back to 'dot_grid' (logged). Persisted
    /// as WallpaperShaderPath=.
    /// </summary>
    string WallpaperShaderPath { get; }

    /// <summary>
    /// Overview zoom level below which a stationary left-click on a window
    /// zooms the camera to 1.0 centred on it (drags are unaffected at any
    /// zoom). Persisted as ZoomClickThreshold=; default 0.5.
    /// </summary>
    double ZoomClickThreshold { get; }

    /// <summary>
    /// Layered alpha for non-foreground windows (step 9.1). 1.0 (default) =
    /// off; values are clamped to [0.1, 1.0] like a window rule's Opacity.
    /// Pinned/screen-fixed, maximized and rule-opacity windows are always
    /// skipped, and every window is handed back opaque on refocus, removal,
    /// Reset or Dispose. Persisted as UnfocusedOpacity=.
    /// </summary>
    double UnfocusedOpacity { get; }

    /// <summary>
    /// Opt-in: focus the window under the cursor after a 100ms dwell. Skipped
    /// while the overview is open, for Fixed widgets and for windows a rule
    /// explicitly passes the mouse to; rechecked after pan/zoom finishes.
    /// Persisted as FocusFollowsMouse=; default false.
    /// </summary>
    bool FocusFollowsMouse { get; }

    /// <summary>
    /// Raised after the backing config has been re-read, on the thread that owns
    /// the app (the UI thread for <see cref="AppConfig"/>). Flags that are only
    /// consulted once — hotkey registration, whether the mouse curve exists —
    /// must subscribe to this or they silently ignore edits to config.ini.
    /// </summary>
    event Action? Changed;
}


/// <summary>
/// Reads configuration from %APPDATA%/CanvasWindowComposer/config.ini and
/// reloads on file change. Creates a default config file if it doesn't exist.
/// </summary>
internal sealed class AppConfig : IAppConfig, IDisposable
{
    public static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "CanvasWindowComposer");

    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.ini");
    private const int ReloadDebounceMs = 200;

    private readonly System.Threading.SynchronizationContext? _uiContext;
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _reloadTimer;

    public bool DisableSearch { get; private set; }
    public bool DisableAltPan { get; private set; }
    public bool DisableGreedyDraw { get; private set; } = true;
    public bool ShowScreenFixedWindowsDuringPan { get; private set; } = true;
    public bool DisableMouseCurve { get; private set; }
    public bool DisableZoomHotkey { get; private set; }
    public int GridColumns { get; private set; } = GridArranger.DefaultColumns;
    public bool EnableDragEdgeNavigation { get; private set; }
    public bool AutoGridNewWindows { get; private set; } = true;
    public bool FollowFocusedWindows { get; private set; } = true;
    public bool EnableCursorPan { get; private set; }
    public bool EnableFuzzyLauncher { get; private set; } = true;
    public bool EnableHoldAndDive { get; private set; }
    public bool EnableHoldToPeek { get; private set; }
    public int PeekHoldDelayMs { get; private set; } = PeekController.DefaultHoldDelayMs;
    public bool EnableEcoQos { get; private set; }
    public int EcoQosDelaySec { get; private set; } = 15;
    public bool EcoQosLowerPriority { get; private set; }
    public string EcoQosExcludeProcesses { get; private set; } = "";
    public bool EnableAudioHighlight { get; private set; }
    public int AudioPollIntervalMs { get; private set; } = 250;
    public double AudioPeakThreshold { get; private set; } = 0.02;
    public int MinimapHoldSeconds { get; private set; } = 2;
    public int AutoSuspendIdleMinutes { get; private set; } = 0;
    public bool EnableFocusPulse { get; private set; } = true;
    public int FocusPulseDurationMs { get; private set; } = 500;
    public double FocusPulseMaxAlpha { get; private set; } = 0.25;
    public string FocusPulseColor { get; private set; } = "#8AB4F8";
    public bool EnableAntiOverlap { get; private set; } = true;
    public int AntiOverlapGapPx { get; private set; } = 5;
    public bool EnableTabStacks { get; private set; } = true;
    public bool EnableWindowShade { get; private set; }
    public int ShadeStripHeightPx { get; private set; } = 34;
    public bool EnableIpc { get; private set; } = true;
    public string WindowPlacement { get; private set; } = "default";
    public bool DisableFitHotkey { get; private set; }
    public bool DisableFillFreeSpace { get; private set; }
    public bool EnableMruSwitcher { get; private set; }
    public string RestoreWindowsMode { get; private set; } = "off";
    public bool SuspendOnClose { get; private set; }
    public bool EnableInfiniteWallpaper { get; private set; }
    public string WallpaperMode { get; private set; } = "dot_grid";
    public string WallpaperImagePath { get; private set; } = "";
    public bool WallpaperMirrorTile { get; private set; }
    public string WallpaperShaderPath { get; private set; } = "";
    public double ZoomClickThreshold { get; private set; } = 0.5;
    public double UnfocusedOpacity { get; private set; } = 1.0;
    public bool FocusFollowsMouse { get; private set; }

    // Reassigned Working Space positions, indexed by slot-1; null = default layout.
    private readonly (double X, double Y)?[] _workspacePositions =
        new (double, double)?[WorkingSpaces.SlotCount];

    public event Action? Changed;

    /// <remarks>
    /// Construct on the UI thread: the current <see cref="System.Threading.SynchronizationContext"/>
    /// is captured here so file-watcher reloads can apply and notify there
    /// rather than on a thread-pool thread.
    /// </remarks>
    public AppConfig()
    {
        _uiContext = System.Threading.SynchronizationContext.Current;
    }


    public void Load()
    {
        if (!File.Exists(ConfigPath))
        {
            WriteDefault();
            return;
        }

        ApplyValues(ParseIni(ConfigPath));
    }

    internal void ApplyValues(Dictionary<string, string> values)
    {
        DisableSearch = GetBool(values, "DisableSearch", defaultValue: false);
        DisableAltPan = GetBool(values, "DisableAltPan", defaultValue: false);
        DisableGreedyDraw = GetBool(values, "DisableGreedyDraw", defaultValue: true);
        ShowScreenFixedWindowsDuringPan = GetBool(values, "ShowScreenFixedWindowsDuringPan", defaultValue: true);
        DisableMouseCurve = GetBool(values, "DisableMouseCurve", defaultValue: false);
        DisableZoomHotkey = GetBool(values, "DisableZoomHotkey", defaultValue: false);
        GridColumns = GetInt(values, "GridColumns", GridArranger.DefaultColumns,
            GridArranger.MinColumns, GridArranger.MaxColumns);
        EnableDragEdgeNavigation = GetBool(values, "EnableDragEdgeNavigation", defaultValue: false);
        AutoGridNewWindows = GetBool(values, "AutoGridNewWindows", defaultValue: true);
        FollowFocusedWindows = GetBool(values, "FollowFocusedWindows", defaultValue: true);
        EnableCursorPan = GetBool(values, "EnableCursorPan", defaultValue: false);
        EnableFuzzyLauncher = GetBool(values, "EnableFuzzyLauncher", defaultValue: true);
        EnableHoldAndDive = GetBool(values, "EnableHoldAndDive", defaultValue: false);
        // Default on since the step-16 rework: the gesture now rides the
        // space-move binding and needs no saved bookmark, so "off by default"
        // only meant the feature never worked for anyone.
        EnableHoldToPeek = GetBool(values, "EnableHoldToPeek", defaultValue: true);
        PeekHoldDelayMs = GetInt(values, "PeekHoldDelayMs",
            defaultValue: PeekController.DefaultHoldDelayMs, min: 50, max: 2000);
        EnableEcoQos = GetBool(values, "EnableEcoQos", defaultValue: false);
        EcoQosDelaySec = GetInt(values, "EcoQosDelaySec",
            defaultValue: 15, min: 1, max: 3600);
        EcoQosLowerPriority = GetBool(values, "EcoQosLowerPriority", defaultValue: false);
        EcoQosExcludeProcesses = values.TryGetValue("EcoQosExcludeProcesses", out string? ecoExclude)
            ? ecoExclude.Trim() : "";
        EnableAudioHighlight = GetBool(values, "EnableAudioHighlight", defaultValue: true);
        AudioPollIntervalMs = GetInt(values, "AudioPollIntervalMs",
            defaultValue: 250, min: 50, max: 2000);
        AudioPeakThreshold = Math.Clamp(GetDouble(values, "AudioPeakThreshold", defaultValue: 0.02), 0.0, 1.0);
        MinimapHoldSeconds = GetInt(values, "MinimapHoldSeconds",
            defaultValue: 2, min: 0, max: 60);
        AutoSuspendIdleMinutes = GetInt(values, "AutoSuspendIdleMinutes",
            defaultValue: 0, min: 0, max: 10080);
        EnableFocusPulse = GetBool(values, "EnableFocusPulse", defaultValue: true);
        FocusPulseDurationMs = GetInt(values, "FocusPulseDurationMs",
            defaultValue: 500, min: 200, max: 5000);
        FocusPulseMaxAlpha = Math.Clamp(GetDouble(values, "FocusPulseMaxAlpha", defaultValue: 0.25), 0.05, 1.0);
        FocusPulseColor = values.TryGetValue("FocusPulseColor", out string? pulseColor)
            ? pulseColor.Trim() : "#8AB4F8";
        EnableAntiOverlap = GetBool(values, "EnableAntiOverlap", defaultValue: true);
        AntiOverlapGapPx = GetInt(values, "AntiOverlapGapPx",
            defaultValue: 5, min: 0, max: 50);
        EnableTabStacks = GetBool(values, "EnableTabStacks", defaultValue: true);
        EnableWindowShade = GetBool(values, "EnableWindowShade", defaultValue: true);
        ShadeStripHeightPx = GetInt(values, "ShadeStripHeightPx",
            defaultValue: 34, min: 0, max: 200);
        EnableIpc = GetBool(values, "EnableIpc", defaultValue: true);
        WindowPlacement = ParseWindowPlacement(values);
        DisableFitHotkey = GetBool(values, "DisableFitHotkey", defaultValue: false);
        DisableFillFreeSpace = GetBool(values, "DisableFillFreeSpace", defaultValue: false);
        EnableMruSwitcher = GetBool(values, "EnableMruSwitcher", defaultValue: false);
        RestoreWindowsMode = ParseRestoreWindowsMode(values);
        SuspendOnClose = GetBool(values, "SuspendOnClose", defaultValue: false);
        EnableInfiniteWallpaper = GetBool(values, "EnableInfiniteWallpaper", defaultValue: false);
        WallpaperMode = ParseWallpaperMode(values);
        WallpaperImagePath = values.TryGetValue("WallpaperImagePath", out string? imgPath) ? imgPath.Trim() : "";
        WallpaperMirrorTile = GetBool(values, "WallpaperMirrorTile", defaultValue: false);
        WallpaperShaderPath = values.TryGetValue("WallpaperShaderPath", out string? shaderPath) ? shaderPath.Trim() : "";
        ZoomClickThreshold = GetDouble(values, "ZoomClickThreshold", defaultValue: 0.5);
        UnfocusedOpacity = Math.Clamp(GetDouble(values, "UnfocusedOpacity", defaultValue: 1.0), 0.1, 1.0);
        FocusFollowsMouse = GetBool(values, "FocusFollowsMouse", defaultValue: false);

        for (int slot = 1; slot <= WorkingSpaces.SlotCount; slot++)
            _workspacePositions[slot - 1] = ParseWorkspacePosition(values, slot);
    }

    /// <summary>
    /// 'auto' when config.ini says so (case-insensitive); anything else,
    /// including a missing or misspelled value, is 'default'.
    /// </summary>
    private static string ParseWindowPlacement(Dictionary<string, string> values)
    {
        if (values.TryGetValue("WindowPlacement", out string? raw) &&
            raw.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "auto";
        return "default";
    }

    /// <summary>
    /// 'placeholders' or 'relaunch' when config.ini says so
    /// (case-insensitive); anything else, including a missing or misspelled
    /// value, is 'off'.
    /// </summary>
    private static string ParseRestoreWindowsMode(Dictionary<string, string> values)
    {
        if (values.TryGetValue("RestoreWindowsMode", out string? raw))
        {
            if (raw.Equals("placeholders", StringComparison.OrdinalIgnoreCase))
                return "placeholders";
            if (raw.Equals("relaunch", StringComparison.OrdinalIgnoreCase))
                return "relaunch";
        }
        return "off";
    }

    /// <summary>
    /// 'tile' or 'shader' when config.ini says so (case-insensitive);
    /// anything else, including a missing or misspelled value, is 'dot_grid'.
    /// </summary>
    private static string ParseWallpaperMode(Dictionary<string, string> values)
    {
        if (values.TryGetValue("WallpaperMode", out string? raw))
        {
            if (raw.Equals("tile", StringComparison.OrdinalIgnoreCase))
                return "tile";
            if (raw.Equals("shader", StringComparison.OrdinalIgnoreCase))
                return "shader";
        }
        return "dot_grid";
    }

    private static (double X, double Y)? ParseWorkspacePosition(Dictionary<string, string> values, int slot)
    {
        if (!values.TryGetValue($"Workspace{slot}", out string? raw))
            return null;

        string[] parts = raw.Split(',', 2);
        if (parts.Length != 2)
            return null;

        if (!double.TryParse(parts[0].Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double x))
            return null;
        if (!double.TryParse(parts[1].Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double y))
            return null;

        return (x, y);
    }

    public bool TryGetWorkspacePosition(int slot, out double x, out double y)
    {
        x = 0;
        y = 0;
        if (slot < 1 || slot > WorkingSpaces.SlotCount)
            return false;

        var pos = _workspacePositions[slot - 1];
        if (pos is null)
            return false;

        x = pos.Value.X;
        y = pos.Value.Y;
        return true;
    }

    public void SetWorkspacePosition(int slot, double x, double y)
    {
        if (slot < 1 || slot > WorkingSpaces.SlotCount)
            return;

        _workspacePositions[slot - 1] = (x, y);
        WriteValue($"Workspace{slot}",
            $"{x.ToString(System.Globalization.CultureInfo.InvariantCulture)},{y.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
    }

    public void SetShowScreenFixedWindowsDuringPan(bool value)
    {
        ShowScreenFixedWindowsDuringPan = value;
        WriteBool("ShowScreenFixedWindowsDuringPan", value);
    }

    public void SetAutoGridNewWindows(bool value)
    {
        AutoGridNewWindows = value;
        WriteBool("AutoGridNewWindows", value);
    }

    public void SetFollowFocusedWindows(bool value)
    {
        FollowFocusedWindows = value;
        WriteBool("FollowFocusedWindows", value);
    }

    public void SetEnableCursorPan(bool value)
    {
        EnableCursorPan = value;
        WriteBool("EnableCursorPan", value);
    }

    public void SetEnableEcoQos(bool value)
    {
        EnableEcoQos = value;
        WriteBool("EnableEcoQos", value);
    }

    public void SetEnableAudioHighlight(bool value)
    {
        EnableAudioHighlight = value;
        WriteBool("EnableAudioHighlight", value);
    }

    public void SetEnableTabStacks(bool value)
    {
        EnableTabStacks = value;
        WriteBool("EnableTabStacks", value);
    }

    public void SetMinimapHoldSeconds(int value)
    {
        MinimapHoldSeconds = Math.Clamp(value, 0, 60);
        WriteValue("MinimapHoldSeconds",
            MinimapHoldSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // Explicit Changed like SetUnfocusedOpacity: the overlay's fade timer
        // reads the new hold immediately, not via the file-watcher round trip.
        Changed?.Invoke();
    }

    public void SetUnfocusedOpacity(double value)
    {
        UnfocusedOpacity = Math.Clamp(value, 0.1, 1.0);
        WriteValue("UnfocusedOpacity",
            UnfocusedOpacity.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // The opacity sweep (WindowManager) is Changed-driven, unlike the
        // EcoQoS flag whose service re-applies itself.
        Changed?.Invoke();
    }


    /// <summary>Watch config.ini for changes and reload automatically.</summary>
    public void StartObservingChanges()
    {
        Directory.CreateDirectory(ConfigDir);

        _reloadTimer = new System.Threading.Timer(
            _ => ReloadFromDisk(), null,
            System.Threading.Timeout.Infinite, System.Threading.Timeout.Infinite);

        _watcher = new FileSystemWatcher(ConfigDir, "config.ini")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            EnableRaisingEvents = true
        };

        _watcher.Changed += OnConfigFileChanged;
        _watcher.Created += OnConfigFileChanged;
    }

    private void OnConfigFileChanged(object sender, FileSystemEventArgs e)
    {
        // Trailing edge: every event pushes the reload further out, so we read
        // once after the writer has finished. A leading-edge debounce reads the
        // first event — often a truncated or still-locked file — and then drops
        // the follow-up event that actually carries the new contents, which is
        // why edits sometimes appeared to be ignored entirely.
        _reloadTimer?.Change(ReloadDebounceMs, System.Threading.Timeout.Infinite);
    }

    /// <summary>
    /// Timer-thread callback: parse off-thread, then apply and notify on the UI
    /// thread so subscribers (hotkey registration, mouse-curve swap) run where
    /// they can touch window state.
    /// </summary>
    private void ReloadFromDisk()
    {
        Dictionary<string, string> values;
        try
        {
            values = ParseIni(ConfigPath);
        }
        catch (IOException)
        {
            // Still locked by the writer — come back rather than dropping it.
            _reloadTimer?.Change(ReloadDebounceMs, System.Threading.Timeout.Infinite);
            return;
        }
        catch
        {
            return;
        }

        if (_uiContext != null)
            _uiContext.Post(_ => ApplyAndNotify(values), null);
        else
            ApplyAndNotify(values);
    }

    private void ApplyAndNotify(Dictionary<string, string> values)
    {
        ApplyValues(values);
        Changed?.Invoke();
    }


    public void Dispose()
    {
        _reloadTimer?.Dispose();
        _reloadTimer = null;
        if (_watcher == null) return;
        _watcher.EnableRaisingEvents = false;
        _watcher.Changed -= OnConfigFileChanged;
        _watcher.Created -= OnConfigFileChanged;
        _watcher.Dispose();
        _watcher = null;
    }

    private static void WriteDefault()
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ConfigPath,
@"[CanvasWindowComposer]
; All parameters below are listed with their default value, commented out.
; Uncomment a line and change the value to override the default; the value
; shown after '=' is exactly what the app uses when the line is commented.

; Disable Alt+S window search
;DisableSearch=false

; Disable Alt+middle-click pan over windows
;DisableAltPan=false

; Disable SetWindowRgn clipping for off-screen windows
; Retains Alt-Tab and taskbar thumbnails at expense of performance
; Default on - with clipping enabled, you might see gray windows,
; if this app terminates unexpectedly
;DisableGreedyDraw=true

; Show pinned, maximized/fullscreen, and supported screen-fixed panels while panning
;ShowScreenFixedWindowsDuringPan=true

; Disable Windows pointer acceleration curve on pan deltas
; (default off = curve on, pan tracks cursor; on = raw HID deltas)
;DisableMouseCurve=false

; Disable the Alt+Q overview/zoom global hotkey
; (frees Alt+Q for other apps; the overview is still reachable via pan)
;DisableZoomHotkey=false

; Columns used by Arrange in Grid (Ctrl+Alt+G). Each cell is one monitor
; work area, so windows fill the screen without being maximized.
; Clamped to 1-32.
;GridColumns=3

; Hold the left mouse button against a screen edge to advance to the next
; window - for dragging a file into a window that is off screen. Opt-in:
; a drag in another app is not observable from here, so this also triggers
; if you hold the button at the edge for other reasons.
;EnableDragEdgeNavigation=false

; Drop newly opened windows into the next free grid cell, but only while the
; canvas is already a grid. Set false for on-demand only (Ctrl+Alt+G).
; Dialogs and fixed-size windows are never auto-placed either way.
;AutoGridNewWindows=true

; Bring the camera to a focused window that is entirely off screen (outside
; the camera's view) after a taskbar click or Alt-Tab. On by default; a
; window with anything at all on screen is never chased, and transient shell
; focus changes (such as Win+Space) do not move the camera.
;FollowFocusedWindows=true

; Edge pan: while on, holding the cursor against a screen edge pans the canvas
; continuously (~120 Hz). Off by default; toggle with Ctrl+Alt+E. While off,
; dragging a window past a screen edge still scrolls the canvas.
;EnableCursorPan=false

; Unified fuzzy launcher (step 14): while on, Alt+S ranks open windows,
; suspended apps, bookmarks, working spaces, anchors, Start Menu shortcuts
; and quick commands. On by default.
;EnableFuzzyLauncher=true

; Hold-and-dive (step 15): while on, holding Alt+Q past 180ms dives the
; camera into the target under the cursor on release (window, ghost card,
; bookmark, working space, or empty spot); a short tap stays the plain
; overview toggle. Needs the Alt+Q hotkey (DisableZoomHotkey=false).
;EnableHoldAndDive=false

; Hold-to-peek (step 16): while on, holding a space-move key (Shift+Alt+1-5)
; past PeekHoldDelayMs previews that working zone with a smooth camera flight
; and auto-returns on release (a short tap stays the plain teleport); the same
; hold peeks at the selected window in the search overlay. Wheel/pan/click
; during a peek makes it permanent; Esc restores the pre-hold camera.
; Bookmarks: Alt+1..5 jumps to a saved bookmark, Alt+Shift+F1..F5 saves one.
;EnableHoldToPeek=true
;PeekHoldDelayMs=220

; EcoQoS (step 20): while on, a process whose every tracked window stays
; off-screen for EcoQosDelaySec is throttled to EcoQoS execution speed.
; Protected: foreground/on-screen/pinned/Fixed-widget windows, rule-excluded
; windows (ecoQosExclude in window_rules.json), processes with audio (step
; 17), system processes (explorer, dwm, csrss), the app itself and
; EcoQosExcludeProcesses (comma-separated, e.g. Photoshop, Blender, ffmpeg,
; build tools). EcoQosLowerPriority additionally drops throttled processes
; to Below-normal priority; the original class returns with the throttle.
; Hot reload applies — no restart needed.
;EnableEcoQos=false
;EcoQosDelaySec=15
;EcoQosLowerPriority=false
;EcoQosExcludeProcesses=

; Audio highlight (step 17): while on, windows whose process currently plays
; audio get a soft pulsing frame in the overview grid and a pulsing dot in
; the minimap. A pid must sound continuously for 800ms to light up and stays
; lit through pauses shorter than 1200ms, so track gaps never flicker.
; AudioPeakThreshold is the meter peak level (0..1) above which a session
; counts as sounding. Hot reload applies — no restart needed.
;EnableAudioHighlight=true
;AudioPollIntervalMs=250
;AudioPeakThreshold=0.02

; Minimap fade: seconds the minimap stays fully opaque after the last canvas
; change before it fades out (0-60). A pinned minimap (Ctrl+Alt+RMB settings
; popup) ignores the fade entirely; Ctrl+Alt+left-click toggles its
; visibility, Ctrl+Alt+right-click opens the settings popup.
;MinimapHoldSeconds=2

; Auto-suspend (step 26): when > 0, once a minute every window that stays
; unfocused, fully off all monitors, silent, unpinned, not a fixed widget
; and not rule-excluded (ecoQosExclude in window_rules.json) for this many
; minutes is politely suspended (WM_CLOSE + PNG snapshot) — it always comes
; back through its ghost card or the fuzzy launcher. 0 disables (default);
; the commented value below is one suggested setting, not the default.
; Hot reload applies — no restart needed.
;AutoSuspendIdleMinutes=30

; Soft focus pulse (step 19): while on, a gentle 2px frame fades in/out around
; every newly focused window (minimized/pinned/fullscreen skipped). On by
; default. Duration is the whole pulse (160ms rise + the rest fall, clamped
; 200-5000); MaxAlpha the frame's peak opacity (0.05-1.0); Color is #RRGGBB
; (anything unparseable falls back to #8AB4F8). Hot reload applies.
;EnableFocusPulse=true
;FocusPulseDurationMs=500
;FocusPulseMaxAlpha=0.25
;FocusPulseColor=#8AB4F8

; Anti-overlap (step 12): while on, a window that lands on top of others
; (drag/resize release, Alt+M fit, or a newly discovered window) softly
; pushes the overlapping neighbours aside along the shortest axis. Gap is
; the clearance kept, in screen pixels (0-50, default 5). Shift pressed
; mid-drag of an already-taken window plows the neighbours aside live.
; On by default. Hot reload applies.
;EnableAntiOverlap=true
;AntiOverlapGapPx=5

; Tab stacks (step 13): while on, Ctrl-dropping one window onto another
; groups them into a stack. A strip above the active tab switches members
; (wheel over it, Ctrl+Alt+PageDown, or the detach button) and every member
; shares one rect — moving or resizing the active tab moves them all.
; On by default. Hot reload applies.
;EnableTabStacks=true

; Window Shade (step 21, experimental): while on, a window can be clipped
; to a thin top strip of ShadeStripHeightPx pixels without being resized,
; with a compact title/icon plate floating over the strip. Some apps
; (Electron, WinUI3, browsers) refuse to paint below their own minimum.
; On by default. Hot reload applies.
;EnableWindowShade=true
;ShadeStripHeightPx=34

; IPC server: while on, the app listens on the CanvasDesktop named pipe for
; one-line JSON commands from external tools (--msg CLI). On by default;
; changing it needs an app restart.
;EnableIpc=true

; Window placement mode for newly opened windows: 'default' or 'auto'.
;WindowPlacement=default

; Disable the Alt+M FitWindow hotkey (snap the front-most window to its
; monitor's working area; press again to restore)
;DisableFitHotkey=false

; Disable the Shift+Alt+middle-click FillFreeSpace gesture (grow the window
; under the cursor into the largest free rectangle on its monitor; press
; again to restore). Alt+middle-click alone stays bound to pan.
;DisableFillFreeSpace=false

; Optional hold-to-commit MRU switcher: hold Ctrl+Alt+Space to cycle,
; release Space to activate. Windows Alt+Tab remains unchanged.
;EnableMruSwitcher=false

; Session restore: what happens to windows suspended when the app exits —
; 'off' (default, do nothing), 'placeholders' (ghost cards on the overlay),
; or 'relaunch' (start the exe again at launch). SuspendOnClose records the
; tracked windows into session.json on exit.
;RestoreWindowsMode=off
;SuspendOnClose=false

; Opt-in infinite-canvas wallpaper behind the desktop icons: the app hosts
; its D3D11 grid renderer in the shell's WorkerW window (0x052C sent to
; Progman). Off by default; changing it needs an app restart. If the shell
; layout is not found, the wallpaper is logged and skipped safely.
;EnableInfiniteWallpaper=false

; Wallpaper content: 'dot_grid' (default - the canvas dot grid), 'tile'
; (WallpaperImagePath tiled across the canvas), or 'shader'
; (WallpaperShaderPath - a user HLSL pixel shader, entry point PSMain).
; Anything unrecognised falls back to 'dot_grid'.
;WallpaperMode=dot_grid

; Overview click-to-zoom threshold: a stationary left-click on an overview
; window while the camera zoom is below this value zooms to 1.0 centred on
; the window (drags are unaffected at any zoom). Unparseable falls back 0.5.
;ZoomClickThreshold=0.5

; Non-foreground window alpha: 1.0 (default) = off, e.g. 0.85 dims every
; unfocused window. Clamped to [0.1, 1.0]. Pinned/screen-fixed, maximized
; and rule-opacity windows are always skipped; windows are handed back
; opaque on refocus/removal/exit.
;UnfocusedOpacity=1.0

; Opt-in focus-follows-mouse: after 100ms of cursor dwell a window is
; focused. Skipped while the overview is open, for Fixed widgets and for
; windows a rule passes the mouse to; rechecked after pan/zoom finishes.
;FocusFollowsMouse=false

; Image for 'tile' mode - absolute, or relative to this config directory.
; A missing/unreadable file disables tiling (logged, dot-grid fallback).
;WallpaperImagePath=

; Mirror alternate tiles instead of plain wrapping ('tile' mode only).
;WallpaperMirrorTile=false

; HLSL source for 'shader' mode - absolute, or relative to this config
; directory. Compile failure falls back to 'dot_grid' (logged).
;WallpaperShaderPath=

; Working Spaces: five 5760x1080 zones (a three-monitor span) the camera
; teleports to with Shift+Alt+1-5. Shift+Ctrl+Alt+1-5 reassigns a zone to
; the current camera position and writes it here; Ctrl+Alt+1-5 moves the
; focused window into a zone. Slots 1-5, format Workspace{slot}=x,y in
; canvas world coordinates.
; Default layout is an X: 1=center, 2=top-left, 3=top-right,
; 4=bottom-left, 5=bottom-right.
; Unset slots use the default layout, so these lines are written only after
; a reassignment. The values shown are the default X-layout positions.
;Workspace1=0,0
;Workspace2=-5960,-1280
;Workspace3=5960,-1280
;Workspace4=-5960,1280
;Workspace5=5960,1280
");
    }

    private static Dictionary<string, string> ParseIni(string path)
    {
        return ParseIniLines(File.ReadAllLines(path));
    }

    /// <summary>
    /// Parse key=value lines, skipping blanks, ';'/'#' comments and '[section]'
    /// headers. Later duplicates win. Keys are case-insensitive.
    /// </summary>
    internal static Dictionary<string, string> ParseIniLines(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[')
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string key = line[..eq].Trim();
            string val = line[(eq + 1)..].Trim();
            result[key] = val;
        }

        return result;
    }

    internal static bool GetBool(Dictionary<string, string> values, string key, bool defaultValue)
    {
        if (!values.TryGetValue(key, out string? val))
            return defaultValue;
        return val.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Read an integer setting, clamped to [<paramref name="min"/>, <paramref name="max"/>].
    /// Anything unparseable falls back to the default rather than throwing — a
    /// typo in config.ini should not take the app down on a reload.
    /// </summary>
    internal static int GetInt(Dictionary<string, string> values, string key, int defaultValue, int min, int max)
    {
        if (!values.TryGetValue(key, out string? raw))
            return defaultValue;
        if (!int.TryParse(raw.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int parsed))
            return defaultValue;
        return Math.Clamp(parsed, min, max);
    }

    /// <summary>
    /// Read a floating-point setting; anything unparseable falls back to the
    /// default rather than throwing — same contract as <see cref="GetInt"/>.
    /// </summary>
    internal static double GetDouble(Dictionary<string, string> values, string key, double defaultValue)
    {
        if (!values.TryGetValue(key, out string? raw))
            return defaultValue;
        if (!double.TryParse(raw.Trim(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double parsed))
            return defaultValue;
        return parsed;
    }

    private static void WriteBool(string key, bool value) =>
        WriteValue(key, value.ToString().ToLowerInvariant());

    private static void WriteValue(string key, string value)
    {
        Directory.CreateDirectory(ConfigDir);
        if (!File.Exists(ConfigPath))
            WriteDefault();

        string[] lines = File.ReadAllLines(ConfigPath);
        string replacement = $"{key}={value}";
        bool replaced = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimStart();
            if (line.StartsWith(';') || line.StartsWith('#'))
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            string existingKey = line[..eq].Trim();
            if (!existingKey.Equals(key, StringComparison.OrdinalIgnoreCase))
                continue;

            lines[i] = replacement;
            replaced = true;
            break;
        }

        if (!replaced)
        {
            var updated = new List<string>(lines.Length + 2);
            updated.AddRange(lines);
            updated.Add("");
            updated.Add(replacement);
            lines = updated.ToArray();
        }

        File.WriteAllLines(ConfigPath, lines);
    }
}
