using System;
using System.Collections.Generic;

namespace CanvasDesktop.Tests;

/// <summary>
/// Fake snapshot capture: scripted PNG bytes per window (absent window or
/// null bytes = capture failure), with the call order recorded.
/// </summary>
internal sealed class FakeSnapshotCapture : ISnapshotCapture
{
    public readonly Dictionary<IntPtr, byte[]> Results = new();
    public readonly List<IntPtr> CapturedWindows = new();

    /// <summary>Test hook: when set, Capture throws it.</summary>
    public Exception? Throw { get; set; }

    public byte[]? Capture(IntPtr hWnd)
    {
        if (Throw is not null) throw Throw;
        CapturedWindows.Add(hWnd);
        return Results.TryGetValue(hWnd, out byte[]? bytes) ? bytes : null;
    }
}

/// <summary>
/// Fake process launcher: records launches and hands out scripted pids —
/// tests never spawn real processes.
/// </summary>
internal sealed class FakeProcessLauncher : IProcessLauncher
{
    public readonly List<string> Launched = new();
    public readonly Queue<uint?> Pids = new();

    /// <summary>Test hook: paths listed here "fail" — Launch returns null.</summary>
    public readonly HashSet<string> Fail = new();

    public uint? Launch(string exePath)
    {
        Launched.Add(exePath);
        if (Fail.Contains(exePath)) return null;
        return Pids.Count > 0 ? Pids.Dequeue() : (uint)(1000 + Launched.Count);
    }
}