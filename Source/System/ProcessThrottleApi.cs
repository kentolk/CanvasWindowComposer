using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32.System.Threading;

namespace CanvasDesktop;

/// <summary>
/// Process-level throttling primitives (step 20): the EcoQoS execution-speed
/// throttle and the priority class. Wrapped in an interface so
/// <see cref="EcoQosService"/> is testable without touching real processes.
/// </summary>
internal interface IProcessThrottleApi
{
    /// <summary>
    /// Turns the EcoQoS execution-speed throttle on or off for a process.
    /// False means the call failed (dead pid, access denied on an elevated
    /// process) — callers should log once and skip that pid, not spin.
    /// </summary>
    bool TrySetEcoQos(uint pid, bool enabled);

    /// <summary>Current priority class, 0 when the process cannot be queried.</summary>
    uint GetPriorityClass(uint pid);

    /// <summary>Applies a priority class; false on failure.</summary>
    bool SetPriorityClass(uint pid, uint priority);
}

/// <summary>
/// Win32 implementation: OpenProcess + SetProcessInformation with the
/// PROCESS_POWER_THROTTLING state (execution-speed flag only — the other
/// throttling categories are out of scope) and Get/SetPriorityClass.
/// </summary>
internal sealed class Win32ProcessThrottleApi : IProcessThrottleApi
{
    /// <summary>
    /// PROCESS_POWER_THROTTLING_EXECUTION_SPEED (0x2000) — a winnt.h macro,
    /// so the generator does not emit it.
    /// </summary>
    private const uint ExecutionSpeedFlag = 0x2000;
    private const uint ThrottlingStateVersion = 1;

    /// <summary>Below-normal priority class — the optional downgrade target.</summary>
    public const uint BelowNormalPriority = 0x00004000;

    private static readonly PROCESS_ACCESS_RIGHTS FullAccess =
        PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA |
        PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint State;
    }

    // SetProcessInformation needs Windows 8+; the app itself is Windows 10-only,
    // but the project declares no minimum platform, so CA1416 needs the guard here.
    [SupportedOSPlatform("windows8.0")]
    public bool TrySetEcoQos(uint pid, bool enabled)
    {
        HANDLE handle = PInvoke.OpenProcess(FullAccess, true, pid);
        if (handle == HANDLE.Null) return false;
        try
        {
            var state = new PowerThrottlingState
            {
                Version = ThrottlingStateVersion,
                ControlMask = ExecutionSpeedFlag,
                State = enabled ? 1u : 0u,
            };
            unsafe
            {
                return PInvoke.SetProcessInformation(handle,
                    PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                    &state, (uint)sizeof(PowerThrottlingState));
            }
        }
        finally
        {
            PInvoke.CloseHandle(handle);
        }
    }

    public uint GetPriorityClass(uint pid)
    {
        HANDLE handle = PInvoke.OpenProcess(
            PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, true, pid);
        if (handle == HANDLE.Null) return 0;
        try { return PInvoke.GetPriorityClass(handle); }
        finally { PInvoke.CloseHandle(handle); }
    }

    public bool SetPriorityClass(uint pid, uint priority)
    {
        HANDLE handle = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_SET_QUOTA, true, pid);
        if (handle == HANDLE.Null) return false;
        try { return PInvoke.SetPriorityClass(handle, (PROCESS_CREATION_FLAGS)priority); }
        finally { PInvoke.CloseHandle(handle); }
    }
}