using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>
/// Step 17's pure hysteresis layer over the raw sounding-pid set: a pid
/// lights up only after sounding continuously for <see cref="OnDelayMs"/> and
/// stays lit through silences shorter than <see cref="OffDelayMs"/>, so track
/// gaps (browser pre-load, song transitions, muted-then-unmuted) never
/// flicker the highlight. Pure logic — the caller feeds one poll result and
/// a monotonic clock value per update.
/// </summary>
internal sealed class AudioHighlightTracker
{
    /// <summary>Continuous sound required before a pid lights up (ms).</summary>
    public const long OnDelayMs = 800;

    /// <summary>Silence required before a lit pid extinguishes (ms).</summary>
    public const long OffDelayMs = 1200;

    // pid -> when the current continuous sounding streak started. Absent
    // while the pid is silent (that breaks continuity on purpose).
    private readonly Dictionary<uint, long> _soundingSince = new();
    // pid -> when the current silence streak started. Only meaningful for
    // pids that are (or were recently) lit; removed once they are not.
    private readonly Dictionary<uint, long> _silenceSince = new();
    private readonly HashSet<uint> _highlighted = new();

    public IReadOnlySet<uint> HighlightedPids => _highlighted;

    /// <summary>
    /// One poll result: <paramref name="sounding"/> is the full set of pids
    /// above the peak threshold right now; <paramref name="nowMs"/> is the
    /// caller's monotonic clock. Pids absent from the set count as silent.
    /// </summary>
    public void Update(IReadOnlySet<uint> sounding, long nowMs)
    {
        // Silence first: every streaking pid that is not sounding now loses
        // its continuity marker and starts (or extends) a silence streak.
        foreach (uint pid in _soundingSince.Keys.ToArray())
        {
            if (sounding.Contains(pid)) continue;
            _soundingSince.Remove(pid);
            if (!_silenceSince.ContainsKey(pid))
                _silenceSince[pid] = nowMs;
        }

        foreach (uint pid in sounding)
        {
            _silenceSince.Remove(pid);
            if (!_soundingSince.ContainsKey(pid))
                _soundingSince[pid] = nowMs;
        }

        // Light up: a streak that has run at least OnDelayMs.
        foreach (KeyValuePair<uint, long> entry in _soundingSince)
        {
            if (_highlighted.Contains(entry.Key)) continue;
            if (nowMs - entry.Value >= OnDelayMs)
                _highlighted.Add(entry.Key);
        }

        // Extinguish: silence held at least OffDelayMs.
        foreach (uint pid in _highlighted.ToArray())
        {
            if (sounding.Contains(pid)) continue;
            if (!_silenceSince.TryGetValue(pid, out long silenceStart)) continue;
            if (nowMs - silenceStart >= OffDelayMs)
            {
                _highlighted.Remove(pid);
                _silenceSince.Remove(pid);
            }
        }
    }

    public void Reset()
    {
        _soundingSince.Clear();
        _silenceSince.Clear();
        _highlighted.Clear();
    }
}