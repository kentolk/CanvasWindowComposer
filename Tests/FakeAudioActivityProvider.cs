using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop.Tests;

/// <summary>
/// Test double for <see cref="IAudioActivityProvider"/>: a configurable set
/// of sounding pids plus the threshold and call count of the last polls.
/// </summary>
internal sealed class FakeAudioActivityProvider : IAudioActivityProvider
{
    private readonly List<uint> _pids = new();

    /// <summary>The peak threshold the most recent poll was given.</summary>
    public double LastThreshold { get; private set; } = double.NaN;

    /// <summary>How many polls happened since construction.</summary>
    public int CallCount { get; private set; }

    public void SetSounding(params uint[] pids)
    {
        _pids.Clear();
        _pids.AddRange(pids);
    }

    public IReadOnlyList<uint> GetActiveAudioPids(double peakThreshold)
    {
        LastThreshold = peakThreshold;
        CallCount++;
        return _pids.ToArray();
    }
}