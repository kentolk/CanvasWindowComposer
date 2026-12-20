using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace CanvasDesktop;

// ==================== COM declarations ====================
// Every vtable slot is declared in order even when never called: the
// positions are positional, and a skipped entry would shift everything
// after it. Interfaces whose parameters reference types not declared here
// (notification clients, property stores, simple volumes) use IntPtr slots —
// pointer-sized either way, and those methods are never invoked.
//
// Every derived interface is declared FLAT (base methods repeated inline,
// no ComImport inheritance): composing the vtable through interface
// inheritance produced misaligned slots on .NET 8 — GetSessionEnumerator
// called the wrong function and failed with E_INVALIDARG on every device,
// and GetProcessId returned garbage. Verified against a live sounding
// session: the flat declarations enumerate sessions and report the correct
// pid and peak.

[ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig]
    int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);

    [PreserveSig]
    int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);

    [PreserveSig]
    int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);

    [PreserveSig]
    int RegisterEndpointNotificationCallback(IntPtr client);

    [PreserveSig]
    int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport, Guid("bcde0395-e52f-467c-8e3d-c4579291692e")]
internal class CMMDeviceEnumerator { }

[ComImport, Guid("0bd7a1be-7a1a-44db-8397-cc5392387b5e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig]
    int GetCount(out uint count);

    [PreserveSig]
    int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    // NULL activation params are accepted; the PROPVARIANT* slot stays IntPtr.
    [PreserveSig]
    int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams,
        [MarshalAs(UnmanagedType.IUnknown)] out object service);

    [PreserveSig]
    int OpenPropertyStore(uint access, IntPtr properties);

    [PreserveSig]
    int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);

    [PreserveSig]
    int GetState(out uint state);
}

// Flat: the two IAudioSessionManager base slots come first, then the
// IAudioSessionManager2 slots. Never called, declared for position honesty.
[ComImport, Guid("77aa99a0-1bd6-484f-8bc7-2c654c9a9b6f")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig]
    int GetAudioSessionControl(IntPtr guid, uint flags, IntPtr sessionControl);

    [PreserveSig]
    int GetSimpleAudioVolume(IntPtr guid, uint flags, IntPtr volume);

    [PreserveSig]
    int GetSessionEnumerator(out IAudioSessionEnumerator sessions);

    [PreserveSig]
    int RegisterSessionNotification(IntPtr notifier);

    [PreserveSig]
    int UnregisterSessionNotification(IntPtr notifier);

    [PreserveSig]
    int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notifier);

    [PreserveSig]
    int UnregisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId);
}

[ComImport, Guid("e2f5bb11-0570-40ca-acdd-3aa01277dee8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig]
    int GetCount(out int count);

    [PreserveSig]
    int GetSession(int index, out IAudioSessionControl session);
}

internal enum AudioSessionState
{
    Inactive = 0,
    Active = 1,
    Expired = 2
}

[ComImport, Guid("f4b1a599-7266-4319-a8ca-e70acb11e8cd")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl
{
    [PreserveSig]
    int GetState(out AudioSessionState state);

    [PreserveSig]
    int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);

    [PreserveSig]
    int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name);

    [PreserveSig]
    int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);

    [PreserveSig]
    int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path);

    [PreserveSig]
    int GetGroupingParam(out Guid groupingId);

    [PreserveSig]
    int SetGroupingParam(ref Guid groupingId);

    [PreserveSig]
    int RegisterAudioSessionNotification(IntPtr notifier);

    [PreserveSig]
    int UnregisterAudioSessionNotification(IntPtr notifier);
}

// Flat: the nine IAudioSessionControl base slots come first, then the
// IAudioSessionControl2 slots (see the header note — inheritance
// composition misaligned this vtable on .NET 8).
[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    [PreserveSig]
    int GetState(out AudioSessionState state);

    [PreserveSig]
    int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);

    [PreserveSig]
    int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name);

    [PreserveSig]
    int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);

    [PreserveSig]
    int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path);

    [PreserveSig]
    int GetGroupingParam(out Guid groupingId);

    [PreserveSig]
    int SetGroupingParam(ref Guid groupingId);

    [PreserveSig]
    int RegisterAudioSessionNotification(IntPtr notifier);

    [PreserveSig]
    int UnregisterAudioSessionNotification(IntPtr notifier);

    [PreserveSig]
    int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);

    [PreserveSig]
    int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);

    [PreserveSig]
    int GetProcessId(out uint pid);

    [PreserveSig]
    int IsSystemSoundsSession();

    [PreserveSig]
    int SetDuckingPreference(bool optOut);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    [PreserveSig]
    int GetPeakValue(out float peak);

    [PreserveSig]
    int GetMeteringChannelCount(out uint channelCount);

    [PreserveSig]
    int GetChannelsPeakValues(uint channelCount, IntPtr peaks);

    [PreserveSig]
    int QueryHardwareSupport(out uint supportMask);
}

/// <summary>
/// Step 17's COM adapter over the Windows Core Audio session API: per call,
/// enumerates active render devices, their session enumerators and every
/// active session's meter peak, and returns the pids sounding above the
/// threshold. No NuGet — the interfaces above are declared by hand against
/// the official SDK headers. Every COM object is released with
/// <see cref="Marshal.ReleaseComObject"/> on the way out (per-call objects in
/// finally blocks, the enumerator in <see cref="Dispose"/>).
///
/// Threading: all callers drive it from UI-thread timers, and the enumerator
/// is apartment-bound, so no locking — same single-apartment assumption the
/// WinForms message loop gives everything else here.
/// </summary>
internal sealed class AudioSessionMonitor : IAudioActivityProvider, IDisposable
{
    private const int DataFlowRender = 0;
    private const int DeviceStateActive = 0x1;
    private const uint ClsCtxAll = 0x17;

    private static readonly Guid IID_IAudioSessionManager2 =
        new("77aa99a0-1bd6-484f-8bc7-2c654c9a9b6f");

    private IMMDeviceEnumerator? _enumerator;
    private bool _disposed;

    // Optional diagnostics sink (TrayApp.Log in the app, null in tests).
    // Heartbeat + failure lines go to canvas_debug.log so an intermittent
    // highlight can be told apart from a silent enumerator on the user's
    // machine (SteelSeries Sonar churns virtual endpoints at runtime).
    private readonly Action<string>? _log;
    private long _lastHeartbeatTick;
    private long _lastRecreateTick;
    private const long HeartbeatIntervalMs = 5000;
    private const long RecreateCooldownMs = 2000;

    public AudioSessionMonitor(Action<string>? log = null)
    {
        _log = log;
        _enumerator = TryCreateEnumerator("startup");
    }

    private IMMDeviceEnumerator? TryCreateEnumerator(string when)
    {
        try
        {
            return (IMMDeviceEnumerator)new CMMDeviceEnumerator();
        }
        catch
        {
            // COM unavailable (server SKU, hostile environment): the feature
            // degrades to "nothing sounds", same as a silent machine.
            _log?.Invoke($"audio: enumerator creation failed ({when}) — highlight disabled");
            return null;
        }
    }

    /// <summary>
    /// Rebuilds the enumerator after a call failure: one created at startup
    /// goes stale when virtual endpoints churn (Sonar), and a stale object
    /// fails every enumeration instead of recovering on its own. Cooldown-
    /// capped so a permanently failing environment cannot thrash COM.
    /// </summary>
    private void RecreateEnumerator(string reason)
    {
        long now = Environment.TickCount64;
        if (now - _lastRecreateTick < RecreateCooldownMs) return;
        _lastRecreateTick = now;

        if (_enumerator != null) Release(_enumerator);
        _enumerator = TryCreateEnumerator(reason);
        _log?.Invoke($"audio: enumerator recreated ({reason})");
    }

    public IReadOnlyList<uint> GetActiveAudioPids(double peakThreshold)
    {
        var pids = new List<uint>();
        if (_disposed || _enumerator == null) return pids;

        uint deviceCount = 0;
        IMMDeviceCollection? devices = null;
        // Loudest session peak seen in THIS poll, below or above the
        // threshold — the heartbeat prints it so "too quiet to detect"
        // is a number in the log, not a guess.
        float maxPeak = 0f;
        try
        {
            int hr = _enumerator.EnumAudioEndpoints(DataFlowRender, DeviceStateActive, out devices);
            if (hr != 0 || devices == null)
            {
                // Stale-endpoint symptom: rebuild the enumerator and let the
                // next poll run on the fresh object.
                RecreateEnumerator($"EnumAudioEndpoints hr=0x{hr:X8}");
                return pids;
            }

            if (devices.GetCount(out deviceCount) != 0)
            {
                RecreateEnumerator("GetCount failed");
                return pids;
            }

            for (uint i = 0; i < deviceCount; i++)
            {
                IMMDevice? device = null;
                object? managerObj = null;
                IAudioSessionManager2? manager = null;
                IAudioSessionEnumerator? sessions = null;
                try
                {
                    if (devices.Item(i, out device) != 0 || device == null) continue;

                    // The IUnknown RCW plus the interface cast each hold a
                    // reference; both are released below. Activate takes its
                    // IID by ref, so the static field needs a local copy.
                    Guid managerIid = IID_IAudioSessionManager2;
                    if (device.Activate(ref managerIid, ClsCtxAll, IntPtr.Zero,
                            out managerObj) != 0 || managerObj == null)
                        continue;
                    manager = (IAudioSessionManager2)managerObj;

                    if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null)
                        continue;

                    if (sessions.GetCount(out int sessionCount) != 0) continue;

                    for (int s = 0; s < sessionCount; s++)
                        TryCollectSoundingPid(sessions, s, peakThreshold, pids, ref maxPeak);
                }
                catch
                {
                    // A dead device mid-enumeration: keep what was collected.
                }
                finally
                {
                    Release(sessions);
                    Release(manager);
                    Release(managerObj);
                    Release(device);
                }
            }
        }
        catch
        {
            // Enumerator-level failure (device change race): no audio info.
            RecreateEnumerator("enumeration threw");
        }
        finally
        {
            Release(devices);
        }

        if (_log != null)
        {
            long now = Environment.TickCount64;
            if (now - _lastHeartbeatTick >= HeartbeatIntervalMs)
            {
                _lastHeartbeatTick = now;
                _log.Invoke($"audio poll: dev={deviceCount} sounding={pids.Count} pids=[{string.Join(",", pids)}] thr={peakThreshold:F3} maxPeak={maxPeak:F4}");
            }
        }

        return pids;
    }

    private static void TryCollectSoundingPid(
        IAudioSessionEnumerator sessions, int index, double peakThreshold, List<uint> pids,
        ref float maxPeak)
    {
        IAudioSessionControl? control = null;
        IAudioSessionControl2? control2 = null;
        IAudioMeterInformation? meter = null;
        try
        {
            if (sessions.GetSession(index, out control) != 0 || control == null) return;

            // `as` QIs without throwing: sessions from virtual/remote devices
            // may not expose the extensions, and one bad session must not
            // sink the whole poll.
            control2 = control as IAudioSessionControl2;
            if (control2 == null) return;

            if (control2.GetState(out AudioSessionState state) != 0) return;
            if (state != AudioSessionState.Active) return;

            meter = control as IAudioMeterInformation;
            if (meter == null) return;

            if (meter.GetPeakValue(out float peak) != 0) return;
            if (peak > maxPeak) maxPeak = peak;
            if (peak <= peakThreshold) return;

            if (control2.GetProcessId(out uint pid) != 0 || pid == 0) return;

            // System-sounds sessions report a real pid (often explorer); the
            // caller decides what to do with it, the monitor only reports.
            if (!pids.Contains(pid)) pids.Add(pid);
        }
        catch
        {
            // Session vanished between GetCount and GetSession.
        }
        finally
        {
            Release(meter);
            Release(control2);
            Release(control);
        }
    }

    private static void Release(object? com)
    {
        if (com == null) return;
        try { Marshal.ReleaseComObject(com); }
        catch { /* already released or hostile proxy */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_enumerator != null)
        {
            try { Marshal.ReleaseComObject(_enumerator); }
            catch { }
        }
    }
}