using System;
using System.Diagnostics;
using System.Windows.Forms;
using Windows.Win32.Foundation;

namespace CanvasDesktop;

/// <summary>
/// Optional hold-to-commit MRU control using Ctrl+Alt+Space. A UI timer advances
/// while Space remains down; release commits the selected foreground window.
/// </summary>
internal sealed class MruSwitcher : IDisposable
{
    private const int PollIntervalMs = 140;
    private const int KeyStateDownBit = 0x8000;
    private const int VkSpace = 0x20;

    private readonly MruTracker _tracker;
    private readonly IAppConfig _config;
    private readonly IInputRouter _input;
    private readonly Action<IntPtr> _preview;
    private readonly Timer _timer;
    private IntPtr? _lastPreviewed;
    private bool _cycling;

    public MruSwitcher(
        Canvas canvas, TrackedWindowMetadata? metadata, IAppConfig config,
        IInputRouter input, Action<IntPtr> preview)
    {
        _tracker = new MruTracker(canvas, metadata);
        _config = config;
        _input = input;
        _preview = preview;
        _timer = new Timer { Interval = PollIntervalMs };
        _timer.Tick += OnTimerTick;

        input.MruSwitcherHotkey += OnStart;
        config.Changed += OnConfigChanged;
    }

    private void OnStart()
    {
        if (!_config.EnableMruSwitcher || _cycling)
            return;

        _tracker.BeginCycle();
        _cycling = true;
        Advance();
        _timer.Start();
    }

    private void Advance()
    {
        IntPtr? selection = _tracker.Step(forward: true);
        if (selection is not IntPtr hWnd || _lastPreviewed == hWnd)
            return;

        _lastPreviewed = hWnd;
        _preview(hWnd);
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (!_cycling)
            return;

        if ((PInvoke.GetAsyncKeyState(VkSpace) & KeyStateDownBit) == 0)
        {
            Commit();
            return;
        }

        Advance();
    }

    private void Commit()
    {
        _timer.Stop();
        _cycling = false;
        _lastPreviewed = null;
        if (_tracker.Commit() is not IntPtr target)
            return;

        if (!PInvoke.SetForegroundWindow((HWND)target))
            Trace.TraceError($"MRU switcher could not activate window 0x{target.ToInt64():X}.");
    }

    private void Cancel()
    {
        _timer.Stop();
        _cycling = false;
        _lastPreviewed = null;
        _tracker.Cancel();
    }

    private void OnConfigChanged()
    {
        if (!_config.EnableMruSwitcher)
            Cancel();
    }

    public void Dispose()
    {
        _input.MruSwitcherHotkey -= OnStart;
        _config.Changed -= OnConfigChanged;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        _timer.Dispose();
        _tracker.Dispose();
    }
}
