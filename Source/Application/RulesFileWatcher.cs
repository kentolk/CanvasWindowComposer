using System;
using System.IO;
using System.Threading;

namespace CanvasDesktop;

/// <summary>
/// Hot reload for window_rules.json: a FileSystemWatcher feeding the same
/// trailing-edge debounce the automation-rules and config.ini watchers use,
/// with the reload posted back to the thread that constructed it (the UI
/// thread in the app, inline in tests). Every rules consumer queries the
/// store live, so one re-read reaches the whole app; border modes on
/// already-tracked windows are the caller's follow-up (WindowManager
/// .RefreshBorderModes).
/// </summary>
internal sealed class RulesFileWatcher : IDisposable
{
    private const int DefaultDebounceMs = 200;

    private readonly FileSystemWatcher _watcher;
    private readonly System.Threading.Timer _reloadTimer;
    private readonly Action _onReload;
    private readonly int _debounceMs;
    private readonly SynchronizationContext? _syncContext;
    private bool _disposed;

    public RulesFileWatcher(string filePath, Action onReload, int debounceMs = DefaultDebounceMs)
    {
        ArgumentNullException.ThrowIfNull(onReload);
        _onReload = onReload;
        _debounceMs = debounceMs;
        _syncContext = SynchronizationContext.Current;

        string dir = Path.GetDirectoryName(filePath) ?? ".";
        Directory.CreateDirectory(dir);
        _reloadTimer = new System.Threading.Timer(
            _ => OnDebounceElapsed(), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(dir, Path.GetFileName(filePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += (_, _) => ArmReload();
        _watcher.Created += (_, _) => ArmReload();
    }

    // Test visibility: fires the debounce without touching the file.
    internal void SimulateFileEvent() => ArmReload();

    private void ArmReload()
    {
        if (_disposed) return;
        _reloadTimer.Change(_debounceMs, Timeout.Infinite);
    }

    private void OnDebounceElapsed()
    {
        if (_disposed) return;
        var handler = _onReload;
        if (_syncContext != null) _syncContext.Post(_ => handler(), null);
        else handler();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _watcher.Dispose();
        _reloadTimer.Dispose();
    }
}