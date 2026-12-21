using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Step 17: polls <see cref="IAudioActivityProvider"/> on a UI timer, feeds
/// the hysteresis tracker and maps sounding pids to canvas windows — a
/// multi-window browser lights every window of the pid. The timer only runs
/// while EnableAudioHighlight is on, so an idle desktop pays nothing.
/// <see cref="HighlightChanged"/> fires when the lit window set changes, so
/// consumers (overview grid, minimap) refresh on demand instead of polling.
/// </summary>
internal sealed class AudioHighlightService : IDisposable
{
    private readonly Canvas _canvas;
    private readonly IWindowApi _win32;
    private readonly IAudioActivityProvider _provider;
    private readonly IAppConfig _config;
    private readonly IClock _clock;
    private readonly AudioHighlightTracker _tracker = new();
    private readonly Timer _timer;
    private readonly Action<string>? _log;

    // Scratch + published set, both UI-thread only.
    private readonly HashSet<uint> _sounding = new();
    private readonly HashSet<IntPtr> _highlighted = new();
    private readonly HashSet<IntPtr> _next = new();

    private bool _disposed;

    public event Action? HighlightChanged;

    public AudioHighlightService(Canvas canvas, IWindowApi win32,
        IAudioActivityProvider provider, IAppConfig config, IClock? clock = null,
        Action<string>? log = null)
    {
        _canvas = canvas;
        _win32 = win32;
        _provider = provider;
        _config = config;
        _clock = clock ?? SystemClock.Instance;
        _log = log;

        _timer = new Timer { Interval = ClampInterval(config.AudioPollIntervalMs) };
        _timer.Tick += OnTimerTick;

        config.Changed += OnConfigChanged;
        ApplyConfig();
    }

    /// <summary>Canvas windows whose process currently sounds, after hysteresis.</summary>
    public IReadOnlySet<IntPtr> HighlightedWindows => _highlighted;

    public bool IsTimerRunning => _timer.Enabled;

    /// <summary>Re-read the flags and start or stop the timer accordingly.</summary>
    public void ApplyConfig()
    {
        if (_disposed) return;

        _timer.Interval = ClampInterval(_config.AudioPollIntervalMs);

        if (_config.EnableAudioHighlight)
        {
            if (!_timer.Enabled) _timer.Start();
        }
        else
        {
            if (_timer.Enabled) _timer.Stop();
            ClearHighlights();
        }
    }

    /// <summary>One poll pass. Driven by the timer and directly by tests.</summary>
    public void Tick()
    {
        if (_disposed || !_config.EnableAudioHighlight) return;

        _sounding.Clear();
        foreach (uint pid in _provider.GetActiveAudioPids(_config.AudioPeakThreshold))
            _sounding.Add(pid);
        _tracker.Update(_sounding, _clock.TickCount64);

        // Detached snapshot — the live enumeration died once with "Collection
        // was modified" when a canvas mutation landed mid-loop.
        KeyValuePair<IntPtr, WorldRect>[]? snapshot = _canvas.SnapshotWindows();
        if (snapshot == null) return;

        _next.Clear();
        foreach (KeyValuePair<IntPtr, WorldRect> entry in snapshot)
        {
            uint pid = _win32.GetWindowProcessId(entry.Key);
            if (pid != 0 && _tracker.HighlightedPids.Contains(pid))
                _next.Add(entry.Key);
        }

        if (_next.SetEquals(_highlighted)) return;

        // One line per transition while something sounds: sounding pids are
        // listed even when no window lights, so "the pid has no canvas
        // window" tells apart from "the hysteresis is still waiting" in the
        // log — the chain has no other observable failure point.
        if (_log != null && _sounding.Count > 0)
            _log.Invoke($"audio-highlight: lit {_highlighted.Count}->{_next.Count} windows; " +
                $"sounding=[{string.Join(",", _sounding)}] after-hysteresis=[{string.Join(",", _tracker.HighlightedPids)}]");

        _highlighted.Clear();
        foreach (IntPtr hWnd in _next)
            _highlighted.Add(hWnd);
        HighlightChanged?.Invoke();
    }

    private void ClearHighlights()
    {
        _tracker.Reset();
        _sounding.Clear();
        _next.Clear();
        if (_highlighted.Count == 0) return;
        _highlighted.Clear();
        HighlightChanged?.Invoke();
    }

    // The config value is already clamped on load; the clamp here keeps a
    // hand-edited FakeAppConfig (or a future flag wiring) from producing a
    // 0 ms timer, which WinForms would turn into a busy loop.
    private static int ClampInterval(int intervalMs) => Math.Clamp(intervalMs, 50, 2000);

    private void OnTimerTick(object? sender, EventArgs e) => Tick();

    private void OnConfigChanged() => ApplyConfig();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _config.Changed -= OnConfigChanged;
        _timer.Stop();
        _timer.Dispose();
        // No HighlightChanged here: the consumers are torn down around the
        // same time and a late refresh event would only rebuild snapshots
        // for forms that are on their way out.
        _highlighted.Clear();
    }
}