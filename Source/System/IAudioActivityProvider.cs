using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Step 17's audio-activity source: the process ids that currently play
/// audio above a peak threshold. The production implementation is
/// <see cref="AudioSessionMonitor"/>; tests feed fakes.
/// </summary>
internal interface IAudioActivityProvider
{
    /// <summary>
    /// Pids of active render sessions whose meter peak exceeds
    /// <paramref name="peakThreshold"/>, without duplicates. Empty when the
    /// audio stack is unavailable or nothing sounds.
    /// </summary>
    IReadOnlyList<uint> GetActiveAudioPids(double peakThreshold);
}