using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Everything the step-26 auto-suspend policy needs to know about one
/// tracked window at evaluation time. Pure facts — the service computes
/// them from the canvas, the Win32 api and the audio monitor, the policy
/// only decides.
/// </summary>
/// <param name="HWnd">The window under evaluation.</param>
/// <param name="Focused">True when the window is the system foreground window.</param>
/// <param name="OffScreen">True when the window's screen projection misses every monitor.</param>
/// <param name="Audible">True when the window's process sounds right now (step 17).</param>
/// <param name="PinnedOrWidget">True for PinnedToScreen windows and Fixed widgets.</param>
/// <param name="RuleExcluded">True when a window_rules.json rule excludes the window from automation sweeps (EcoQosExclude).</param>
internal readonly record struct AutoSuspendWindowFact(
    IntPtr HWnd, bool Focused, bool OffScreen, bool Audible, bool PinnedOrWidget, bool RuleExcluded);

/// <summary>
/// Step 26's decision core: a window is politely suspended (WM_CLOSE +
/// snapshot through SuspendService) only when EVERY protection is off —
/// not focused, fully off every monitor, silent, unpinned, not a fixed
/// widget and not rule-excluded — and it has stayed in that state for the
/// whole idle threshold. The threshold is the config flag
/// AutoSuspendIdleMinutes; zero (the default) disables the sweep.
///
/// Pure model: no Win32, no timers. The service feeds it facts plus a
/// monotonic clock and applies the returned handles through
/// SuspendService.SuspendWindow, so a suspended window always comes back
/// through its ghost card or the fuzzy launcher.
/// </summary>
internal sealed class AutoSuspendPolicy
{
    private readonly Dictionary<IntPtr, long> _idleSince = new();
    private readonly HashSet<IntPtr> _fired = new();

    /// <summary>
    /// Fold one evaluation in: advances the per-window idle timers and
    /// returns the handles to suspend now. <paramref name="thresholdMs"/>
    /// is the idle threshold in milliseconds; anything non-positive means
    /// "feature off" and never fires.
    /// </summary>
    public List<IntPtr> Evaluate(IReadOnlyList<AutoSuspendWindowFact> facts,
        long nowMs, long thresholdMs)
    {
        var suspend = new List<IntPtr>();
        if (thresholdMs <= 0) return suspend;

        var present = new HashSet<IntPtr>();
        foreach (AutoSuspendWindowFact fact in facts)
        {
            IntPtr hWnd = fact.HWnd;
            present.Add(hWnd);

            bool protectedNow = fact.Focused || !fact.OffScreen || fact.Audible ||
                fact.PinnedOrWidget || fact.RuleExcluded;

            if (protectedNow)
            {
                // Any protection re-arms the window from scratch: the idle
                // episode is broken and a previous firing must not silence
                // the next one.
                _idleSince.Remove(hWnd);
                _fired.Remove(hWnd);
                continue;
            }

            if (!_idleSince.TryGetValue(hWnd, out long since))
            {
                _idleSince[hWnd] = nowMs;
                continue;
            }

            if (nowMs - since < thresholdMs) continue;

            // Fire once per idle episode: a denied polite close must not
            // spam the log every minute.
            if (_fired.Add(hWnd)) suspend.Add(hWnd);
        }

        // Windows gone from the canvas: drop their bookkeeping so the maps
        // cannot grow without bound over a long session.
        foreach (IntPtr hWnd in _idleSince.Keys.ToArray())
            if (!present.Contains(hWnd))
            {
                _idleSince.Remove(hWnd);
                _fired.Remove(hWnd);
            }
        foreach (IntPtr hWnd in _fired.ToArray())
            if (!present.Contains(hWnd))
                _fired.Remove(hWnd);

        return suspend;
    }

    /// <summary>Forget every idle timer and firing mark.</summary>
    public void Reset()
    {
        _idleSince.Clear();
        _fired.Clear();
    }
}