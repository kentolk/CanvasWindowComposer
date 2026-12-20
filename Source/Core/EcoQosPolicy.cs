using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Everything the policy needs to know about one tracked window at evaluation
/// time. Pure facts — the service computes them from the canvas and the Win32
/// api, the policy only decides.
/// </summary>
/// <param name="Pid">Owning process.</param>
/// <param name="OffScreen">True when the window's screen projection misses every monitor.</param>
/// <param name="Foreground">True when the window is the system foreground window.</param>
/// <param name="PinnedOrWidget">True for PinnedToScreen windows and Fixed widgets.</param>
/// <param name="RuleExcluded">True when a window_rules.json rule excludes the window from EcoQoS.</param>
/// <param name="ProcessName">Process name as reported by the api ('.exe' suffix tolerated).</param>
/// <param name="Hidden">True when the window is hidden by design — shade-parked or minimized. A pid whose windows are ALL hidden throttles on the first evaluation: the off-screen grace period only delays the cleanup.</param>
internal readonly record struct EcoQosWindowFact(
    uint Pid, bool OffScreen, bool Foreground, bool PinnedOrWidget, bool RuleExcluded, string ProcessName,
    bool Hidden = false);

/// <summary>
/// What <see cref="EcoQosPolicy.Evaluate"/> decided: process ids to throttle
/// now and process ids to restore now. Both lists contain each id at most
/// once per call.
/// </summary>
internal readonly record struct EcoQosDecision(List<uint> Throttle, List<uint> Restore);

/// <summary>
/// Step 20's decision core: a process goes to EcoQoS only when EVERY one of
/// its tracked windows has been outside every monitor for at least the delay,
/// and it comes straight back when any window returns on-screen, the process
/// gains foreground focus, audio, a pin/Fixed-widget/excluded window, or
/// disappears entirely. Grouping is strictly per PID — a multi-window browser
/// with one visible tab is never throttled.
///
/// Hidden-by-design windows (shade-parked, minimized) are the exception to
/// the grace period: when every window of a pid is hidden, it throttles on
/// the first evaluation — nobody is bringing it back on screen soon.
///
/// Pure model: no Win32, no timers. The service feeds it facts plus a
/// monotonic clock and applies the returned actions.
/// </summary>
internal sealed class EcoQosPolicy
{
    /// <summary>
    /// Critical system processes that are never throttled, on top of the
    /// app's own process (always protected via the pid).
    /// </summary>
    public static readonly string[] DefaultSystemProcesses = { "explorer", "dwm", "csrss" };

    private readonly uint _ownPid;
    private readonly HashSet<string> _systemProcesses;
    private readonly HashSet<string> _whitelist;

    private readonly Dictionary<uint, long> _offScreenSince = new();
    private readonly HashSet<uint> _throttled = new();

    public EcoQosPolicy(uint ownPid, IEnumerable<string>? systemProcesses = null,
        IEnumerable<string>? whitelist = null)
    {
        _ownPid = ownPid;
        _systemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in systemProcesses ?? DefaultSystemProcesses)
            _systemProcesses.Add(Normalize(name));
        _whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in whitelist ?? Array.Empty<string>())
            _whitelist.Add(Normalize(name));
    }

    /// <summary>Processes currently marked throttled (the restore source of truth).</summary>
    public IReadOnlyCollection<uint> ThrottledPids => _throttled;

    public bool IsThrottled(uint pid) => _throttled.Contains(pid);

    /// <summary>
    /// Replace the user whitelist (config hot reload). Names are normalized
    /// the same way as at construction.
    /// </summary>
    public void SetWhitelist(IEnumerable<string>? names)
    {
        _whitelist.Clear();
        foreach (string name in names ?? Array.Empty<string>())
            _whitelist.Add(Normalize(name));
    }

    /// <summary>
    /// Fold one evaluation in: advances the per-pid grace timers and returns
    /// the throttle/restore actions to apply. <paramref name="delayMs"/> is
    /// the off-screen grace period; <paramref name="audioPids"/> (null until
    /// step 17's audio monitor lands) protects sounding processes.
    /// </summary>
    public EcoQosDecision Evaluate(IReadOnlyList<EcoQosWindowFact> facts,
        IReadOnlySet<uint>? audioPids, long nowMs, long delayMs)
    {
        var throttle = new List<uint>();
        var restore = new List<uint>();

        var grouped = new Dictionary<uint, List<EcoQosWindowFact>>();
        foreach (EcoQosWindowFact fact in facts)
        {
            if (!grouped.TryGetValue(fact.Pid, out List<EcoQosWindowFact>? list))
                grouped[fact.Pid] = list = new List<EcoQosWindowFact>();
            list.Add(fact);
        }

        // A throttled process whose windows are all gone is restored, not
        // left to rot: nothing on the canvas can ever bring it back.
        foreach (uint pid in _throttled.ToArray())
        {
            if (!grouped.ContainsKey(pid) && _throttled.Remove(pid))
                restore.Add(pid);
        }

        foreach (KeyValuePair<uint, List<EcoQosWindowFact>> group in grouped)
        {
            uint pid = group.Key;
            bool allOffScreen = true;
            bool allHidden = true;
            bool protect = false;

            foreach (EcoQosWindowFact fact in group.Value)
            {
                if (!fact.OffScreen) allOffScreen = false;
                if (!fact.Hidden) allHidden = false;
                if (fact.Foreground || fact.PinnedOrWidget || fact.RuleExcluded ||
                    !IsAllowedProcess(pid, fact.ProcessName) ||
                    (audioPids is not null && audioPids.Contains(pid)))
                {
                    protect = true;
                }
            }

            if (protect || (!allOffScreen && !allHidden))
            {
                _offScreenSince.Remove(pid);
                if (_throttled.Remove(pid)) restore.Add(pid);
                continue;
            }

            if (allHidden)
            {
                _offScreenSince.Remove(pid);
                if (_throttled.Add(pid)) throttle.Add(pid);
                continue;
            }

            if (!_offScreenSince.TryGetValue(pid, out long since))
            {
                _offScreenSince[pid] = nowMs;
                continue;
            }

            if (nowMs - since < delayMs) continue;
            if (_throttled.Add(pid)) throttle.Add(pid);
        }

        return new EcoQosDecision(throttle, restore);
    }

    /// <summary>Forget every timer and throttle mark (full-restore paths).</summary>
    public void Reset()
    {
        _offScreenSince.Clear();
        _throttled.Clear();
    }

    private bool IsAllowedProcess(uint pid, string processName) =>
        pid != _ownPid &&
        !_systemProcesses.Contains(Normalize(processName)) &&
        !_whitelist.Contains(Normalize(processName));

    private static string Normalize(string name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed.Substring(0, trimmed.Length - 4);
        return trimmed;
    }
}