using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Suspend &amp; restore for closed windows (step 7.2). Suspending captures a
/// best-effort PNG snapshot, records a <see cref="SuspendedWindowEntry"/> in
/// the <see cref="SessionStore"/>, and politely WM_CLOSEs the window. When a
/// window matching a suspended entry is later discovered — a relaunch, or the
/// user reopening it by hand — <see cref="ConsumeMatch"/> lands it back on
/// its saved rect and consumes the entry (PNG included). Every process and
/// window effect goes through injectable abstractions, so tests never spawn
/// real processes or touch real windows.
/// </summary>
internal sealed class SuspendService
{
    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly WindowRulesStore? _rules;
    private readonly SessionStore _store;
    private readonly ISnapshotCapture _capture;
    private readonly IProcessLauncher _launcher;
    private readonly IAppConfig _config;
    private readonly string _snapshotsDir;

    public SuspendService(Canvas canvas, IWindowApi api, TrackedWindowMetadata? metadata,
        WindowRulesStore? rules, SessionStore store, ISnapshotCapture capture,
        IProcessLauncher launcher, IAppConfig config)
    {
        _canvas = canvas;
        _api = api;
        _metadata = metadata;
        _rules = rules;
        _store = store;
        _capture = capture;
        _launcher = launcher;
        _config = config;
        string dir = Path.GetDirectoryName(store.FilePath) ?? ".";
        _snapshotsDir = Path.Combine(dir, "snapshots");
    }

    public IReadOnlyList<SuspendedWindowEntry> Entries => _store.Entries;

    /// <summary>Directory snapshot PNGs land in; created on demand.</summary>
    public string SnapshotsDir => _snapshotsDir;

    // ==================== suspend ====================

    /// <summary>
    /// Suspends one window: snapshot while it is still fully alive, then the
    /// polite WM_CLOSE, then the store entry. When the close is denied — an
    /// elevated target behind UIPI — nothing is recorded and false comes back:
    /// a ghost for a window that never closed would only mislead.
    /// </summary>
    public bool SuspendWindow(IntPtr hWnd)
    {
        var (x, y, w, h) = _api.GetWindowRect(hWnd);
        if (w <= 0 || h <= 0) return false;

        uint pid = _api.GetWindowProcessId(hWnd);
        string title = _api.GetWindowTitle(hWnd);
        string exe = ResolveExePath(pid);

        byte[]? png = TryCapture(hWnd);

        try
        {
            _api.CloseWindow(hWnd);
        }
        catch (Exception)
        {
            // UIPI / elevated target: the polite close never lands, so there is
            // nothing to suspend — and no orphaned snapshot either.
            return false;
        }

        string? snapshotPath = png is null ? null : SavePng((int)pid, png);
        _store.Add(new SuspendedWindowEntry((int)pid, exe, title,
            new WindowRect(x, y, w, h), snapshotPath));
        return true;
    }

    /// <summary>
    /// SuspendOnClose at exit: every tracked window the canvas manages is
    /// suspended. Pinned windows and fixed widgets stay — they are screen
    /// furniture, not session material.
    /// </summary>
    public void SuspendTrackedWindows()
    {
        foreach (var (hWnd, world) in _canvas.Windows.ToArray())
        {
            if (world.PinnedToScreen) continue;
            if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) continue;
            SuspendWindow(hWnd);
        }
    }

    /// <summary>
    /// Suspends every tracked window whose process name sits on
    /// <paramref name="processNames"/> (".exe" stripped, case-insensitive —
    /// the same normalization scenes and EcoQoS use). Pinned windows and
    /// fixed widgets stay, the screen-furniture rule
    /// <see cref="SuspendTrackedWindows"/> applies. The list is explicit:
    /// a window that is not named here is never closed. Returns how many
    /// windows were suspended. Step 23 automation and scene suspend lists
    /// funnel through here.
    /// </summary>
    public int SuspendByProcessNames(IEnumerable<string> processNames)
    {
        ArgumentNullException.ThrowIfNull(processNames);

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in processNames)
        {
            string normalized = SceneStore.NormalizeProcessName(name);
            if (normalized.Length > 0) wanted.Add(normalized);
        }
        if (wanted.Count == 0) return 0;

        int suspended = 0;
        foreach (var (hWnd, world) in _canvas.Windows.ToArray())
        {
            if (world.PinnedToScreen) continue;
            if (_metadata?.GetWidgetMode(hWnd) == WidgetMode.Fixed) continue;

            var (procName, _) = _api.GetProcessInfo(_api.GetWindowProcessId(hWnd));
            if (!wanted.Contains(SceneStore.NormalizeProcessName(procName))) continue;

            if (SuspendWindow(hWnd)) suspended++;
        }
        return suspended;
    }

    // ==================== discovery-side restore ====================

    /// <summary>
    /// Session hook for <see cref="WindowManager.DiscoverNewWindows"/>: when a
    /// freshly discovered window matches a suspended entry, the entry (and its
    /// PNG) is consumed and the rect it should land on comes back. Null = not
    /// a session window (or restore is switched off).
    /// </summary>
    public WindowRect? ConsumeMatch(IntPtr hWnd)
    {
        if (_config.RestoreWindowsMode == "off") return null;

        uint pid = _api.GetWindowProcessId(hWnd);
        string title = _api.GetWindowTitle(hWnd);
        string? exePath = _api.GetProcessExePath(pid);
        var (_, exeFile) = _api.GetProcessInfo(pid);

        // The full path is the canonical ExePath, but a suspended entry may
        // have been recorded when only the bare filename was readable.
        if (!_store.TryMatchDiscovered((int)pid, exePath, title, out SuspendedWindowEntry? entry) &&
            !string.IsNullOrEmpty(exeFile) &&
            !_store.TryMatchDiscovered((int)pid, exeFile, title, out entry))
            return null;

        if (entry is null) return null;

        DeleteSnapshot(entry);
        _store.Remove(entry.Pid);
        return entry.Rect;
    }

    // ==================== relaunch / explicit restore ====================

    /// <summary>
    /// Startup pass for RestoreWindowsMode='relaunch': every suspended exe
    /// that still exists and is not a fixed widget per the rules is launched
    /// again, and its entry re-keyed to the new process id so the window the
    /// OS opens matches through the PID tier and lands back on its saved
    /// rect. Entries that cannot launch are left in place — dropping them at
    /// startup would destroy session data on a transient failure.
    /// </summary>
    public void RestoreStartup()
    {
        if (_config.RestoreWindowsMode != "relaunch") return;

        foreach (SuspendedWindowEntry entry in _store.Entries.ToArray())
        {
            if (!File.Exists(entry.ExePath)) continue;
            if (IsFixedWidget(entry)) continue;

            uint? newPid = _launcher.Launch(entry.ExePath);
            if (newPid is > 0)
                _store.ReplacePid(entry.Pid, (int)newPid.Value);
        }
    }

    /// <summary>
    /// Explicit restore (IPC 'restore', later the 7.3 overlay click): relaunch
    /// the entry's exe and re-key it so the discovered window lands on the
    /// saved rect; entries whose exe is gone are dropped (PNG included) —
    /// they can never come back. Returns how many processes actually launched.
    /// </summary>
    public int Restore(int pid)
    {
        SuspendedWindowEntry? entry = Find(pid);
        return entry is not null && LaunchOrDrop(entry) ? 1 : 0;
    }

    public int RestoreAll()
    {
        int launched = 0;
        foreach (SuspendedWindowEntry entry in _store.Entries.ToArray())
            if (LaunchOrDrop(entry)) launched++;
        return launched;
    }

    /// <summary>True when an entry carries this pid (the IPC not-found check).</summary>
    public bool Exists(int pid) => Find(pid) is not null;

    /// <summary>Drops an entry and its PNG for good (explicit delete).</summary>
    public bool Delete(int pid)
    {
        SuspendedWindowEntry? entry = Find(pid);
        if (entry is null) return false;
        DeleteSnapshot(entry);
        return _store.Remove(pid);
    }

    // ==================== IPC front window ====================

    /// <summary>
    /// The front-most window, when the canvas tracks it. IPC 'suspend' calls
    /// this without an argument. The launcher passes
    /// <see cref="SearchOverlay.ForegroundWindowAtOpen"/> instead: the overlay
    /// is itself the foreground by the time a command runs, so re-reading
    /// GetForegroundWindow() there would find no tracked window and fail
    /// silently.
    /// </summary>
    public bool SuspendFrontWindow(IntPtr? frontWindow = null)
    {
        IntPtr hWnd = frontWindow ?? _api.GetForegroundWindow();
        if (hWnd == IntPtr.Zero || !_canvas.HasWindow(hWnd)) return false;
        return SuspendWindow(hWnd);
    }

    // ==================== helpers ====================

    private bool LaunchOrDrop(SuspendedWindowEntry entry)
    {
        uint? newPid = File.Exists(entry.ExePath) ? _launcher.Launch(entry.ExePath) : null;
        if (newPid is > 0)
        {
            _store.ReplacePid(entry.Pid, (int)newPid.Value);
            return true;
        }

        // Unlaunchable: the entry is stale — drop it and its snapshot.
        DeleteSnapshot(entry);
        _store.Remove(entry.Pid);
        return false;
    }

    private SuspendedWindowEntry? Find(int pid) =>
        _store.Entries.FirstOrDefault(e => e.Pid == pid);

    private string ResolveExePath(uint pid)
    {
        string? full = _api.GetProcessExePath(pid);
        if (!string.IsNullOrEmpty(full)) return full;
        var (_, exeFile) = _api.GetProcessInfo(pid);
        return exeFile;
    }

    private byte[]? TryCapture(IntPtr hWnd)
    {
        try { return _capture.Capture(hWnd); }
        catch (Exception) { return null; }
    }

    private string? SavePng(int pid, byte[] png)
    {
        try
        {
            Directory.CreateDirectory(_snapshotsDir);
            string path = Path.Combine(_snapshotsDir,
                $"{pid}_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.png");
            File.WriteAllBytes(path, png);
            return path;
        }
        catch (IOException)
        {
            // Disk full / locked: the entry survives without its image.
            return null;
        }
    }

    private void DeleteSnapshot(SuspendedWindowEntry entry)
    {
        if (entry.SnapshotPath is null) return;
        try
        {
            if (File.Exists(entry.SnapshotPath)) File.Delete(entry.SnapshotPath);
        }
        catch (IOException) { /* best effort */ }
    }

    private bool IsFixedWidget(SuspendedWindowEntry entry)
    {
        if (_rules is null || _rules.Rules.Count == 0) return false;
        string processName = Path.GetFileNameWithoutExtension(entry.ExePath);
        WindowRule? effective = WindowRuleMatcher.ResolveEffective(
            _rules.Rules, processName, entry.ExePath, entry.Title);
        return WidgetModeParser.Parse(effective?.Widget) == WidgetMode.Fixed;
    }
}