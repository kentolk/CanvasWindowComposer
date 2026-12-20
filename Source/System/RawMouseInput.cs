using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Windows.Win32.UI.Input;

namespace CanvasDesktop;

/// <summary>
/// Dedicated polling thread for raw mouse input.
/// </summary>
internal sealed class RawMouseInput : IDisposable
{
    private const int KeyStateDownBit = 0x8000;

    // Initial buffer size — grown on demand if a wake brings more events than fit.
    // Without growth, GetRawInputBuffer returns ERROR_INSUFFICIENT_BUFFER and we
    // can't drain. The OS then coalesces queued WM_INPUT messages, summing per-
    // report lLastX into a single coarse delta — which makes our per-event curve
    // amplification land in a higher band than Windows applied to the cursor,
    // producing a perceived 2x pan after any drag that left the UI thread busy.
    private const int RawInputBufferInitialBytes = 16 * 1024;
    private const int ERROR_INSUFFICIENT_BUFFER = 0x7A;
    private const uint INFINITE = 0xFFFFFFFF;
    private const uint WAIT_OBJECT_0 = 0;
    private const uint WAIT_FAILED = 0xFFFFFFFF;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private readonly IAppConfig _config;
    // Optional diagnostics sink (TrayApp.Log in the app, null in tests):
    // one line per middle-button press so a dead pan gesture can be told
    // apart from a predicate miss in canvas_debug.log.
    private readonly Action<string>? _log;

    // Swapped (not mutated) when DisableMouseCurve changes or Windows pointer
    // settings change. The polling thread only ever reads it, and a reference
    // assignment is atomic, so a swap needs no lock — but readers must snapshot
    // it into a local rather than testing and then dereferencing the field.
    private volatile MouseCurveScaler? _curve;

    private volatile HashSet<IntPtr> _extraPanSurfaces = new();
    public void SetExtraPanSurfaces(IEnumerable<IntPtr> handles)
    {
        _extraPanSurfaces = new HashSet<IntPtr>(handles);
    }
    public void ClearExtraPanSurfaces()
    {
        _extraPanSurfaces = new HashSet<IntPtr>();
    }

    // Set by the router on the UI thread, read on the polling thread — a
    // reference swap needs no lock. True when the screen point is over the
    // visible minimap; a middle-button down there starts a camera pan.
    private volatile Func<int, int, bool>? _minimapHitTest;
    public Func<int, int, bool>? MinimapHitTest
    {
        get => _minimapHitTest;
        set => _minimapHitTest = value;
    }

    // Flipped by the tray "Enabled" item on the UI thread, read on the polling
    // thread — volatile so the toggle is picked up on the next event rather than
    // whenever the JIT decides to re-read it.
    private volatile bool _enabled = true;

    public bool Enabled
    {
        get { return _enabled; }
        set { _enabled = value; }
    }

    // Game-mode pause (InputSuspensionCoordinator via Win32InputRouter):
    // same drain semantics as Enabled but an independent flag, so the tray
    // "Enabled" state and the suspension never clobber each other.
    private volatile bool _suspended;

    public bool Suspended
    {
        get { return _suspended; }
        set { _suspended = value; }
    }


    /// <summary>Ring buffer of parsed mouse events. Drained by the UI thread.</summary>
    public MouseEventRingBuffer Events { get; } = new(256);

    private readonly SynchronizationContext _uiContext;
    private readonly SendOrPostCallback _uiPost;
    private readonly Action _onFrame;
    private int _uiPostPending;

    // Drag state — polling thread only
    private bool _dragging;

    // Timestamp of the previous raw motion event in this drag, used to estimate
    // how many native HID polls a coalesced event represents.
    private long _lastMotionTicks;
    // Cap on chunks per event so a long idle-then-burst doesn't flood the curve
    // with hundreds of sub-events that all land in band 0 anyway.
    private const int MaxCurveChunks = 50;
    // Default poll interval if a device reports dwSampleRate=0 (HID drivers
    // sometimes do this). 1ms matches the typical 1000Hz USB mouse.
    private const double DefaultPollIntervalMs = 1.0;
    private static readonly double TicksPerMs = Stopwatch.Frequency / 1000.0;
    // Per-device cached poll interval (ms-per-HID-report) read from
    // RID_DEVICE_INFO_MOUSE.dwSampleRate. Only ever read/written on the
    // polling thread.
    private readonly Dictionary<IntPtr, double> _pollIntervalByDevice = new();

    private Thread? _thread;
    private NativeWindow? _sink;
    private readonly ManualResetEvent _shutdown = new(false);
    private readonly ManualResetEventSlim _started = new(false);
    // Set by the polling thread when RegisterRawInputDevices fails, so
    // Install reports the failure instead of pretending startup succeeded.
    private int _registrationFailed;

    /// <param name="config">App config (DisableAltPan, DisableMouseCurve).</param>
    /// <param name="onFrame">Invoked on the UI thread once per drain burst.</param>
    /// <remarks>
    /// Must be constructed on the UI thread — captures
    /// <see cref="SynchronizationContext.Current"/> at ctor time so the polling
    /// thread can marshal the per-frame callback back.
    /// </remarks>
    public RawMouseInput(IAppConfig config, Action onFrame, Action<string>? log = null)
    {
        _config = config;
        _log = log;
        _uiContext = SynchronizationContext.Current
            ?? throw new InvalidOperationException("RawMouseInput must be constructed on the UI thread.");
        _onFrame = onFrame;
        _uiPost = _ =>
        {
            Interlocked.Exchange(ref _uiPostPending, 0);
            _onFrame();
        };
        _curve = config.DisableMouseCurve ? null : new MouseCurveScaler();
        config.Changed += OnConfigChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    private void OnConfigChanged()
    {
        bool wantCurve = !_config.DisableMouseCurve;
        if (wantCurve == (_curve != null)) return;
        _curve = wantCurve ? new MouseCurveScaler() : null;
    }

    /// <summary>
    /// Windows pointer speed / "Enhance pointer precision" changed. Build a new
    /// scaler rather than calling Refresh() on the live one: the polling thread
    /// may be inside Apply(), and MouseCurveScaler is explicitly single-threaded.
    /// </summary>
    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (e.Category != Microsoft.Win32.UserPreferenceCategory.Mouse) return;
        if (_curve == null) return;
        _curve = new MouseCurveScaler();
    }


    public void Install()
    {
        EnsureNotWow64();

        _thread = new Thread(ThreadProc)
        {
            IsBackground = true,
            Name = "RawMouseInput",
            // High priority keeps the polling thread scheduled even when the UI
            // thread is busy (inertia + thumbnail updates), reducing the chance
            // that the OS coalesces queued WM_INPUT into coarse summed events.
            Priority = ThreadPriority.Highest,
        };
        _thread.Start();
        if (!_started.Wait(TimeSpan.FromSeconds(2)))
            throw new InvalidOperationException("Raw input thread failed to start.");
        if (Volatile.Read(ref _registrationFailed) != 0)
            throw new InvalidOperationException("Raw input device registration failed.");
    }

    public void Dispose()
    {
        _config.Changed -= OnConfigChanged;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _shutdown.Set();

        // The polling thread waits on _shutdown's raw handle (via
        // DangerousGetHandle), so disposing it while that thread is still parked
        // in MsgWaitForMultipleObjects hands the OS a recycled handle. Only
        // reclaim once the thread has actually exited; on timeout, leak the two
        // events and let process teardown deal with them.
        if (_thread != null && !_thread.Join(TimeSpan.FromSeconds(1)))
            return;

        _shutdown.Dispose();
        _started.Dispose();
    }

    /// <summary>
    /// We trust the CsWin32-generated RAWINPUT layout for the process bitness.
    /// Under WOW64 (32-bit on 64-bit Windows), the kernel returns RAWINPUT in
    /// 64-bit layout — header is 8 bytes larger than what our struct expects,
    /// shifting the RAWMOUSE union and producing garbage deltas. We ship x64
    /// only, so just refuse to start under WOW64 rather than carry an offset
    /// fixup we can't realistically test.
    /// </summary>
    private static unsafe void EnsureNotWow64()
    {
        BOOL isWow64 = false;
        if (PInvoke.IsWow64Process(PInvoke.GetCurrentProcess(), &isWow64) && isWow64)
        {
            throw new PlatformNotSupportedException(
                "RawMouseInput does not support 32-bit process on 64-bit Windows (WOW64).");
        }
    }

    // ==================== POLLING THREAD ====================

    private unsafe void ThreadProc()
    {
        bool registered = CreateSinkAndRegister();
        if (!registered)
            Volatile.Write(ref _registrationFailed, 1);
        _started.Set();
        if (!registered) return;

        // Heap-allocated, grown on ERROR_INSUFFICIENT_BUFFER. SDL does the same.
        // A stack buffer can't grow, so a momentary backlog (UI thread busy with
        // inertia + thumbnail updates) would leave events undrained -> coalesced.
        int bufferBytes = RawInputBufferInitialBytes;
        IntPtr buffer = Marshal.AllocHGlobal(bufferBytes);
        HANDLE shutdown = (HANDLE)_shutdown.SafeWaitHandle.DangerousGetHandle();

        try
        {
            while (WaitForInput(shutdown))
            {
                if (DrainInput(ref buffer, ref bufferBytes)
                    && Interlocked.Exchange(ref _uiPostPending, 1) == 0)
                {
                    _uiContext.Post(_uiPost, null);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            _sink!.DestroyHandle();
        }
    }

    /// <summary>
    /// Create the message-only sink HWND and register for raw mouse input.
    /// The sink exists only to host the device registration — we never dispatch
    /// from its WndProc; <see cref="PInvoke.GetRawInputBuffer"/> drains the
    /// WM_INPUT messages directly.
    /// </summary>
    private unsafe bool CreateSinkAndRegister()
    {
        _sink = new NativeWindow();
        _sink.CreateHandle(new CreateParams { Parent = HWND_MESSAGE });

        RAWINPUTDEVICE rid = new()
        {
            usUsagePage = 0x01, // Generic desktop
            usUsage = 0x02,     // Mouse
            dwFlags = RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK,
            hwndTarget = (HWND)_sink.Handle
        };
        if (PInvoke.RegisterRawInputDevices(&rid, 1, (uint)sizeof(RAWINPUTDEVICE)))
            return true;

        _sink.DestroyHandle();
        return false;
    }

    /// <summary>
    /// Block until raw input arrives or shutdown is signaled. Returns true if
    /// the wake was triggered by raw input (caller should drain), false on
    /// shutdown / wait failure (caller should exit the loop).
    /// </summary>
    private unsafe bool WaitForInput(HANDLE shutdown)
    {
        uint queueStatus = PInvoke.GetQueueStatus(QUEUE_STATUS_FLAGS.QS_RAWINPUT);
        // GetQueueStatus returns current queue state in the high word and
        // changed-since-last-call flags in the low word. Using the low word
        // made the idle poller return immediately and spin at full CPU.
        if (HasQueuedRawInput(queueStatus))
            return true;

        HANDLE* handles = stackalloc HANDLE[1];
        handles[0] = shutdown;
        uint result = (uint)PInvoke.MsgWaitForMultipleObjects(
            1, handles, false, INFINITE, QUEUE_STATUS_FLAGS.QS_RAWINPUT);
        return result != WAIT_OBJECT_0 && result != WAIT_FAILED;
    }

    internal static bool HasQueuedRawInput(uint queueStatus)
    {
        uint rawInputMask = (uint)QUEUE_STATUS_FLAGS.QS_RAWINPUT;
        return ((queueStatus >> 16) & rawInputMask) != 0;
    }

    /// <summary>
    /// Drain everything in the raw input queue into <see cref="OnRawMouse"/>.
    /// Grows the buffer on <c>ERROR_INSUFFICIENT_BUFFER</c> instead of
    /// dropping events — see the field-level comment for why that matters.
    /// Returns true if at least one mouse event was processed.
    /// </summary>
    private unsafe bool DrainInput(ref IntPtr buffer, ref int bufferBytes)
    {
        uint headerSize = (uint)sizeof(RAWINPUTHEADER);
        bool hadInput = false;
        while (true)
        {
            uint size = (uint)bufferBytes;
            uint count = PInvoke.GetRawInputBuffer((RAWINPUT*)buffer, ref size, headerSize);
            if (count == 0) break;
            if (count == unchecked((uint)-1))
            {
                if (Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER) break;
                // size now holds the required size for at least one event;
                // double it so we don't grow on every burst.
                int needed = Math.Max((int)size * 2, bufferBytes * 2);
                buffer = Marshal.ReAllocHGlobal(buffer, (IntPtr)needed);
                bufferBytes = needed;
                continue;
            }

            long ts = Stopwatch.GetTimestamp();
            RAWINPUT* raw = (RAWINPUT*)buffer;
            for (uint i = 0; i < count; i++)
            {
                if (raw->header.dwType == (uint)RID_DEVICE_INFO_TYPE.RIM_TYPEMOUSE)
                {
                    OnRawMouse(ref raw->data.mouse, raw->header.hDevice, ts);
                    hadInput = true;
                }
                raw = NextBlock(raw);
            }
        }
        return hadInput;
    }

    /// <summary>NEXTRAWINPUTBLOCK: advance by header.dwSize, aligned to IntPtr.Size.</summary>
    private static unsafe RAWINPUT* NextBlock(RAWINPUT* ptr)
    {
        nuint next = (nuint)((byte*)ptr + ptr->header.dwSize);
        nuint alignMask = (nuint)IntPtr.Size - 1;
        return (RAWINPUT*)((next + alignMask) & ~alignMask);
    }

    private void OnRawMouse(ref RAWMOUSE mouse, IntPtr hDevice, long ts)
    {
        if (!_enabled || _suspended)
        {
            // A "pan does nothing" report during a pause must stay decidable:
            // the press reached raw input but the suspended drain drops it.
            if (_suspended &&
                (mouse.Anonymous.Anonymous.usButtonFlags & PInvoke.RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0)
                _log?.Invoke("mmb dropped: input suspended (game pause or Ctrl+Alt+I)");

            // Disabled mid-drag (tray toggle, or a desktop switch). Close the
            // gesture out here on the polling thread rather than leaving
            // _dragging latched: re-enabling would otherwise resume panning with
            // no button held, and the consumer would never see a DragEnded to
            // release inertia against.
            if (_dragging)
            {
                _dragging = false;
                _curve?.ResetGestureState();
                Events.TryEnqueue(new MouseEvent(MouseEventType.DragEnded, timestamp: ts));
            }

            return;
        }

        ushort btn = mouse.Anonymous.Anonymous.usButtonFlags;

        if ((btn & PInvoke.RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0)
            OnMiddleDown(ts);
        if ((btn & PInvoke.RI_MOUSE_MIDDLE_BUTTON_UP) != 0)
            OnMiddleUp(ts);
        if ((btn & (PInvoke.RI_MOUSE_LEFT_BUTTON_DOWN | PInvoke.RI_MOUSE_RIGHT_BUTTON_DOWN)) != 0)
            Events.TryEnqueue(new MouseEvent(MouseEventType.ButtonDown, timestamp: ts));

        if ((btn & PInvoke.RI_MOUSE_WHEEL) != 0)
            OnWheel(ts);

        if (_dragging && (mouse.lLastX != 0 || mouse.lLastY != 0))
        {
            int dx = mouse.lLastX;
            int dy = mouse.lLastY;

            MouseCurveScaler? curve = _curve;
            if (curve != null)
            {

                // Estimate native HID polls represented: gap_ms / poll_interval.
                // Per-device interval is queried lazily from the HID driver
                // (RID_DEVICE_INFO_MOUSE.dwSampleRate). A bigger ratio means
                // the OS coalesced multiple per-tick reports into one event
                // with a summed lLastX; passing the chunk count lets the curve
                // amplify per-tick the way Windows did to the cursor.
                double gapMs = (ts - _lastMotionTicks) / TicksPerMs;
                double pollMs = GetPollIntervalMs(hDevice);
                int chunks = Math.Clamp((int)Math.Round(gapMs / pollMs), 1, MaxCurveChunks);
                curve.Apply(dx, dy, chunks, out dx, out dy);
            }
            _lastMotionTicks = ts;
            if (dx != 0 || dy != 0)
                Events.TryEnqueue(new MouseEvent(MouseEventType.Pan, dx, dy, ts));
        }
    }

    private void OnMiddleDown(long ts)
    {
        Point pt = GetCursor();
        bool onMap = _minimapHitTest?.Invoke(pt.X, pt.Y) == true;

        // Diagnostic line per press: with the inputs of every branch decision
        // in canvas_debug.log, a "pan does nothing" report becomes
        // decidable (predicate miss vs dead raw stream vs consumption bug).
        _log?.Invoke($"mmb@{pt.X},{pt.Y} map={onMap} alt={IsAltDown()} ctrl={IsCtrlDown()} shift={IsShiftDown()}");

        // Middle-button over the minimap pans the camera — bare and under
        // Ctrl+Alt alike: on the map the deliberate pan wins over the centre
        // request that Ctrl+Alt+MMB means everywhere else. The router's hook
        // blocks the normal-queue delivery, so the app under the map never
        // sees this click either.
        if (onMap)
        {
            _dragging = true;
            Events.TryEnqueue(new MouseEvent(MouseEventType.DragStarted, timestamp: ts));
            _lastMotionTicks = ts;
            return;
        }

        // Ctrl+Alt+middle asks to centre the window under the cursor. Checked
        // before the pan test and returns without setting _dragging, so it never
        // starts a drag and never announces one.
        if (IsAltDown() && IsCtrlDown() && !IsShiftDown())
        {
            Events.TryEnqueue(new MouseEvent(MouseEventType.CenterRequest, pt.X, pt.Y, ts));
            return;
        }

        // Shift+Alt+middle fills the free space around the window under the
        // cursor. Shift is what separates it from the Alt+middle pan below,
        // and it is opt-out via config, so the branch never sets _dragging.
        if (IsAltDown() && IsShiftDown() && !IsCtrlDown() && !_config.DisableFillFreeSpace)
        {
            Events.TryEnqueue(new MouseEvent(MouseEventType.FillFreeSpaceRequest, pt.X, pt.Y, ts));
            return;
        }

        bool alt = !_config.DisableAltPan
                && IsAltDown()
                && !IsCtrlDown()
                && !IsShiftDown();
        if (alt || IsDesktopOrTaskbarAt(pt))
        {
            _dragging = true;
            Events.TryEnqueue(new MouseEvent(MouseEventType.DragStarted, timestamp: ts));
            // Seed gap so the first motion event computes chunks=1, not a huge
            // value derived from the time since the previous drag.
            _lastMotionTicks = ts;
        }
        else
        {
            Events.TryEnqueue(new MouseEvent(MouseEventType.ButtonDown, timestamp: ts));
        }
    }


    private void OnMiddleUp(long ts)
    {
        if (!_dragging) return;
        _dragging = false;

        // Curve scaler accumulates last-band + sub-pixel state across events.
        // Carrying that into the next drag gives it a different scale than the
        // first drag started with — pan diverges from cursor on drag 2+.
        _curve?.ResetGestureState();
        Events.TryEnqueue(new MouseEvent(MouseEventType.DragEnded, timestamp: ts));
    }

    private void OnWheel(long ts)
    {
        bool alt = IsAltDown() && !IsCtrlDown() && !IsShiftDown();
        if (alt && IsDesktopOrTaskbarAt(GetCursor()))
            Events.TryEnqueue(new MouseEvent(MouseEventType.Zoom, timestamp: ts));
    }

    // ==================== HELPERS ====================

    private static Point GetCursor()
    {
        PInvoke.GetCursorPos(out var pt);
        return new Point(pt.X, pt.Y);
    }

    private static bool IsAltDown()
    {
        return (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_MENU) & KeyStateDownBit) != 0;
    }

    private static bool IsCtrlDown()
    {
        return (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_CONTROL) & KeyStateDownBit) != 0;
    }

    private static bool IsShiftDown()
    {
        return (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_SHIFT) & KeyStateDownBit) != 0;
    }

    private unsafe bool IsDesktopOrTaskbarAt(Point pt)
    {
        var pp = new System.Drawing.Point(pt.X, pt.Y);
        HWND hwnd = PInvoke.WindowFromPoint(pp);
        if (hwnd == HWND.Null)
            return true;

        HWND root = PInvoke.GetAncestor(hwnd, GET_ANCESTOR_FLAGS.GA_ROOT);
        if (root == HWND.Null)
            root = hwnd;

        if (_extraPanSurfaces.Contains(root))
            return true;

        HWND desktop = PInvoke.GetDesktopWindow();
        HWND shell = PInvoke.GetShellWindow();
        if (root == desktop || root == shell)
            return true;

        Span<char> classBuf = stackalloc char[256];
        int classLen;
        fixed (char* p = classBuf)
        {
            classLen = PInvoke.GetClassName(root, new PWSTR(p), classBuf.Length);
        }
        if (classLen == 0)
            return false;
        string cls = new string(classBuf[..classLen]);
        return cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    // ==================== HID DEVICE INFO ====================
    //
    // CsWin32 doesn't surface GetRawInputDeviceInfo / RID_DEVICE_INFO_MOUSE in
    // the metadata it generates from, so declare them by hand. We only need
    // dwSampleRate to convert "ms gap between events" into "native HID polls
    // since last event" for the curve chunking.

    private const uint RIDI_DEVICEINFO = 0x2000000b;

    [StructLayout(LayoutKind.Sequential)]
    private struct RidDeviceInfoMouse
    {
        public uint dwId;
        public uint dwNumberOfButtons;
        public uint dwSampleRate;
        public BOOL fHasHorizontalWheel;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct RidDeviceInfo
    {
        [FieldOffset(0)] public uint cbSize;
        [FieldOffset(4)] public uint dwType;
        // Union starts at offset 8; only the mouse variant matters for us.
        [FieldOffset(8)] public RidDeviceInfoMouse mouse;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
    private static extern unsafe uint GetRawInputDeviceInfo(IntPtr hDevice, uint command, void* data, ref uint size);

    /// <summary>
    /// Returns the polling interval in milliseconds for the given HID device,
    /// queried (and cached) from <c>RID_DEVICE_INFO_MOUSE.dwSampleRate</c>.
    /// Falls back to <see cref="DefaultPollIntervalMs"/> if the driver reports
    /// no rate (some HID stacks return 0).
    /// </summary>
    private double GetPollIntervalMs(IntPtr hDevice)
    {
        if (_pollIntervalByDevice.TryGetValue(hDevice, out double cached))
            return cached;

        double intervalMs = DefaultPollIntervalMs;
        unsafe
        {
            RidDeviceInfo info = default;
            info.cbSize = (uint)sizeof(RidDeviceInfo);
            uint size = info.cbSize;
            uint result = GetRawInputDeviceInfo(hDevice, RIDI_DEVICEINFO, &info, ref size);
            if (result != unchecked((uint)-1) && result != 0
                && info.dwType == (uint)RID_DEVICE_INFO_TYPE.RIM_TYPEMOUSE
                && info.mouse.dwSampleRate > 0)
            {
                intervalMs = 1000.0 / info.mouse.dwSampleRate;
            }
        }

        _pollIntervalByDevice[hDevice] = intervalMs;
        return intervalMs;
    }
}
