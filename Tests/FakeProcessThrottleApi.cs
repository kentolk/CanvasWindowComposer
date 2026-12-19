using System.Collections.Generic;

namespace CanvasDesktop.Tests;

/// <summary>
/// Records every EcoQoS/priority call. <see cref="DenyThrottle"/> simulates an
/// elevated target refusing the request; <see cref="PriorityClasses"/> models
/// the per-pid priority class so save/restore cycles are observable.
/// </summary>
internal sealed class FakeProcessThrottleApi : IProcessThrottleApi
{
    public readonly List<(uint Pid, bool Enabled)> ThrottleCalls = new();
    public readonly List<(uint Pid, uint Priority)> PriorityCalls = new();

    /// <summary>When true, <see cref="TrySetEcoQos"/> fails (access denied).</summary>
    public bool DenyThrottle;

    /// <summary>Priority class per pid; absent pid means "query failed" (0).</summary>
    public readonly Dictionary<uint, uint> PriorityClasses = new();

    public bool TrySetEcoQos(uint pid, bool enabled)
    {
        ThrottleCalls.Add((pid, enabled));
        return !DenyThrottle;
    }

    public uint GetPriorityClass(uint pid) =>
        PriorityClasses.TryGetValue(pid, out uint priority) ? priority : 0;

    public bool SetPriorityClass(uint pid, uint priority)
    {
        PriorityCalls.Add((pid, priority));
        PriorityClasses[pid] = priority;
        return true;
    }
}