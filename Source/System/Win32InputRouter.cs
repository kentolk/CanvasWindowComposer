using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace CanvasDesktop;

/// <summary>
/// Production <see cref="IInputRouter"/> wiring the raw-mouse polling thread,
/// hidden message window (hotkeys), and Win32 event hooks into one composed
/// source. Owns lifetime of each underlying component.
///
/// Mouse path: <see cref="RawMouseInput"/> drains WM_INPUT on a dedicated
/// vsync-paced thread, parses to <see cref="MouseEvent"/>s in a ring buffer,
/// and posts a per-frame callback to the UI sync context. The UI-thread
/// callback drains the ring, fires <see cref="DragStarted"/> / <see cref="ButtonDown"/>
/// directly, accumulates pan deltas + drag-end + zoom flags, then fires
/// <see cref="InputAvailable"/> so subscribers can drain via TryDrain*.
/// </summary>
internal sealed class Win32InputRouter : IInputRouter, IInputPauseTarget, IDisposable
{
    private readonly IAppConfig _config;
    private readonly RawMouseInput _mouse;
    private readonly MessageWindow _msgWindow;
    private readonly Win32EventRouter _winEvents;

    // Drainable mouse state, populated on the UI thread by DrainRing.
    private int _pendingPanDx;
    private int _pendingPanDy;
    private bool _hasPendingPan;
    private bool _dragJustEnded;
    private bool _zoomPending;
    private bool _disposed;

    // WH_MOUSE_LL hook state (EnableMiddleButtonBlock). The delegate is held
    // in a field so it stays GC-rooted while the native hook references it.
    private HOOKPROC? _middleBlockProc;
    private UnhookWindowsHookExSafeHandle? _middleBlockHandle;
    // Last Enable/Disable wish from the consumer (overview); the suspension
    // overrides the live hook without touching the wish.
    private bool _middleBlockWanted;

    // Window-rule pass-through hooks (WH_MOUSE_LL + WH_KEYBOARD_LL). The
    // delegates are held in fields so they stay GC-rooted while the native
    // hooks reference them.
    private readonly WindowRulesStore _rulesStore = new();
    private HOOKPROC? _ruleMouseProc;
    private UnhookWindowsHookExSafeHandle? _ruleMouseHandle;
    private HOOKPROC? _ruleKeyProc;
    private UnhookWindowsHookExSafeHandle? _ruleKeyHandle;

    public event Action? InputAvailable;
    public event Action? DragStarted;
    public event Action? ButtonDown;
    public event Action<int, int>? CenterRequested;

    public event Action? SearchHotkey;
    public event Action? OverviewHotkey;
    public event Action? CloseWindowHotkey;
    public event Action<NavDirection>? NavigateHotkey;
    public event Action<NavDirection>? NavigateToWindowHotkey;
    public event Action? ArrangeGridHotkey;
    public event Action? FitWindowHotkey;
    public event Action<int, int>? FillFreeSpaceRequested;
    public event Action? ToggleCursorPanHotkey;
    public event Action<NavDirection>? NudgeRequested;
    public event Action? PortalHotkey;
    public event Action? PeekHotkey;
    public event Action? TabCycleHotkey;

    public event Action<int>? WorkspaceTeleport;
    public event Action<int>? WorkspaceMoveWindow;
    public event Action<int>? WorkspaceReassign;
    public event Action<int>? BookmarkJump;
    public event Action<int>? BookmarkSave;
    public event Action? HomeToggle;
    public event Action? MruSwitcherHotkey;
    public event Action<NavDirection>? SnapStopRequested;

    public event Action? EscPressed;

    // Ctrl+Alt+I: the manual half of the game-mode input pause. Rides
    // WM_HOTKEY, which does not go through the LL hooks, so it keeps working
    // while the input is suspended.
    public event Action? InputPauseHotkey;

    // Ctrl+Alt+H: toggles the focused window's shade strip (step 21). The
    // tray menu steals focus when opened, so the hotkey is the practical
    // entry to a focus-dependent feature.
    public event Action? ShadeHotkey;

    // ==================== Alt+LMB / Alt+RMB window gestures ====================

    private const byte GestureNone = 0;
    private const byte GestureLeft = 1;
    private const byte GestureRight = 2;
    private const byte GestureMinimapLeft = 3;

    // Set by the gesture coordinator; invoked on the UI thread from the hook.
    public Func<int, int, bool>? AltLeftDownFilter { get; set; }
    public Func<int, int, bool>? AltRightDownFilter { get; set; }

    public event Action<int, int>? WindowGestureMoved;
    public event Action? WindowGestureEnded;

    // ==================== Ctrl+Alt minimap gestures ====================

    public event Action<int, int>? MinimapLeftPressed;
    public event Action<int, int>? MinimapSettingsRequested;
    public event Action<int, int>? MinimapDragMoved;
    public event Action? MinimapDragEnded;

    /// <summary>
    /// Ctrl+Alt hold state: true once both keys are down, false as soon as
    /// either is released. The minimap goes interactive only while held.
    /// </summary>
    public event Action<bool>? CtrlAltHoldChanged;

    private bool _ctrlAltHeld;

    private Func<int, int, bool>? _minimapHitTest;

    /// <summary>
    /// Geometry hit test for the minimap (set by TrayApp). Used here for
    /// Ctrl+Alt routing and the middle-button block, and forwarded to
    /// <see cref="RawMouseInput"/>, which turns a middle-button down over
    /// the map into a camera-pan drag.
    /// </summary>
    public Func<int, int, bool>? MinimapHitTest
    {
        get => _minimapHitTest;
        set { _minimapHitTest = value; _mouse.MinimapHitTest = value; }
    }

    // Which gesture button is held; only ever touched on the UI thread (the
    // hook callback runs in the context of the thread that installed it).
    private byte _gestureButton;

    public void EnableEscHotkey()
    {
        _msgWindow.EnableEscHotkey(() => EscPressed?.Invoke());
    }

    public void DisableEscHotkey()
    {
        _msgWindow.DisableEscHotkey();
    }
    public event Action<IntPtr>? WindowMinimized;
    public event Action<IntPtr>? WindowDestroyed;
    public event Action<IntPtr>? WindowShown;
    public event Action<IntPtr>? WindowRestored;
    public event Action<IntPtr>? WindowFocused;
    public event Action<IntPtr>? WindowMoved;
    public event Action? AltTabStarted;
    public event Action? AltTabEnded;

    public Win32InputRouter(IAppConfig config, Action<string>? log = null)
    {
        _config = config;
        _mouse = new RawMouseInput(config, OnInputFrame, log);

        _msgWindow = new MessageWindow();
        _msgWindow.RegisterNavigationHandlers(
            onNavigate:          d => NavigateHotkey?.Invoke(d),
            onArrangeGrid:       () => ArrangeGridHotkey?.Invoke(),
            onNavigateToWindow:  d => NavigateToWindowHotkey?.Invoke(d));
        _msgWindow.RegisterWorkspaceHandlers(
            onTeleport:    slot => WorkspaceTeleport?.Invoke(slot),
            onMoveWindow:  slot => WorkspaceMoveWindow?.Invoke(slot),
            onReassign:    slot => WorkspaceReassign?.Invoke(slot));
        _msgWindow.RegisterBookmarkHandlers(
            onJump: slot => BookmarkJump?.Invoke(slot),
            onSave: slot => BookmarkSave?.Invoke(slot),
            onHome: () => HomeToggle?.Invoke());
        _msgWindow.RegisterMruSwitcherHandler(
            _config.EnableMruSwitcher ? () => MruSwitcherHotkey?.Invoke() : null);
        _msgWindow.RegisterSnapStopHandler(direction => SnapStopRequested?.Invoke(direction));
        _msgWindow.RegisterCloseWindowHandler(() => CloseWindowHotkey?.Invoke());
        // Edge-pan toggle is registered unconditionally, like F15 close: the
        // hotkey must exist even while the feature is off so it can be turned on.
        _msgWindow.RegisterCursorPanHandler(() => ToggleCursorPanHotkey?.Invoke());
        // Portal hotkey is unconditional too: the feature has no config flag.
        _msgWindow.RegisterPortalHandler(() => PortalHotkey?.Invoke());
        _msgWindow.RegisterNudgeHandlers(direction => NudgeRequested?.Invoke(direction));
        _msgWindow.RegisterInputPauseHandler(() => InputPauseHotkey?.Invoke());
        _msgWindow.RegisterShadeHandler(() => ShadeHotkey?.Invoke());
        ApplyHotkeyConfig();

        config.Changed += OnConfigChanged;


        _winEvents = new Win32EventRouter();
        _winEvents.WindowMinimized += h => WindowMinimized?.Invoke(h);
        _winEvents.WindowDestroyed += h => WindowDestroyed?.Invoke(h);
        _winEvents.WindowShown     += h => WindowShown?.Invoke(h);
        _winEvents.WindowRestored  += h => WindowRestored?.Invoke(h);
        _winEvents.WindowFocused   += h => WindowFocused?.Invoke(h);
        _winEvents.WindowMoved     += h => WindowMoved?.Invoke(h);
        _winEvents.AltTabStarted   += () => AltTabStarted?.Invoke();
        _winEvents.AltTabEnded     += () => AltTabEnded?.Invoke();

        _rulesStore.Load();
        InstallRuleHooks();

        _mouse.Install();
    }

    /// <summary>
    /// Re-read window_rules.json so pass_mouse/pass_keys rules take effect
    /// without a restart. The next hook callback consults the fresh rules.
    /// </summary>
    public void ReloadWindowRules() => _rulesStore.Load();

    private void OnConfigChanged()
    {
        ApplyHotkeyConfig();
    }

    /// <summary>
    /// Register or release the global hotkeys to match current config. Called at
    /// construction and again whenever config.ini changes, so DisableSearch and
    /// DisableZoomHotkey take effect without a restart.
    /// </summary>
    private void ApplyHotkeyConfig()
    {
        _msgWindow.RegisterHandlers(
            onSearchHotkey:   _config.DisableSearch     ? null : () => SearchHotkey?.Invoke(),
            onOverviewHotkey: _config.DisableZoomHotkey ? null : () => OverviewHotkey?.Invoke());
        _msgWindow.RegisterFitWindowHandler(
            _config.DisableFitHotkey ? null : () => FitWindowHotkey?.Invoke());
        _msgWindow.RegisterMruSwitcherHandler(
            _config.EnableMruSwitcher ? () => MruSwitcherHotkey?.Invoke() : null);
        // Peek hotkey is config-gated the same way: Ctrl+Alt+O stays free
        // while EnableHoldToPeek is off.
        _msgWindow.RegisterPeekHandler(
            _config.EnableHoldToPeek ? () => PeekHotkey?.Invoke() : null);
        // Tab-cycle hotkey is gated the same way: Ctrl+Alt+PageDown stays free
        // while EnableTabStacks is off.
        _msgWindow.RegisterTabCycleHandler(
            _config.EnableTabStacks ? () => TabCycleHotkey?.Invoke() : null);
    }

    /// <summary>
    /// Called on the UI thread once per vsync (when <see cref="RawMouseInput"/>
    /// has new events). Drains the ring buffer: button-down / drag-start fire
    /// events synchronously; pan / drag-end / zoom go into drainable state and
    /// callers consume via TryDrain* after <see cref="InputAvailable"/>.
    /// </summary>
    private void OnInputFrame()
    {
        if (_disposed) return;

        bool any = false;
        while (_mouse.Events.TryDequeue(out var evt))
        {
            any = true;
            switch (evt.Type)
            {
                case MouseEventType.DragStarted:
                    DragStarted?.Invoke();
                    break;
                case MouseEventType.ButtonDown:
                    ButtonDown?.Invoke();
                    break;
                case MouseEventType.CenterRequest:
                    CenterRequested?.Invoke(evt.Dx, evt.Dy);
                    break;
                case MouseEventType.FillFreeSpaceRequest:
                    FillFreeSpaceRequested?.Invoke(evt.Dx, evt.Dy);
                    break;
                case MouseEventType.Pan:
                    _pendingPanDx += evt.Dx;
                    _pendingPanDy += evt.Dy;
                    _hasPendingPan = true;
                    break;
                case MouseEventType.DragEnded:
                    _dragJustEnded = true;
                    break;
                case MouseEventType.Zoom:
                    _zoomPending = true;
                    break;
            }
        }

        if (any)
            InputAvailable?.Invoke();
    }

    public bool TryDrainPanDelta(out int dx, out int dy)
    {
        if (!_hasPendingPan)
        {
            dx = dy = 0;
            return false;
        }
        dx = _pendingPanDx;
        dy = _pendingPanDy;
        _pendingPanDx = 0;
        _pendingPanDy = 0;
        _hasPendingPan = false;
        return dx != 0 || dy != 0;
    }

    public bool TryDrainDragEnded()
    {
        if (!_dragJustEnded) return false;
        _dragJustEnded = false;
        return true;
    }

    public bool TryDrainZoom()
    {
        if (!_zoomPending) return false;
        _zoomPending = false;
        return true;
    }

    public bool Enabled
    {
        get { return _mouse.Enabled; }
        set { _mouse.Enabled = value; }
    }

    // ==================== game-mode input pause (IInputPauseTarget) ====================

    private volatile bool _suspended;

    public bool InputSuspended => _suspended;

    /// <summary>
    /// Suspend or resume every global input intervention: the rule/gesture/
    /// minimap LL hooks, the middle-button block and the raw mouse drain.
    /// UI thread only (the hooks live on it). An in-flight gesture or a
    /// Ctrl+Alt hold is closed / resynced at the boundary so no state is
    /// left latched across the pause.
    /// </summary>
    public void SetInputSuspended(bool suspended)
    {
        if (_suspended == suspended) return;
        _suspended = suspended;

        if (suspended)
        {
            if (_gestureButton != GestureNone)
            {
                byte was = _gestureButton;
                _gestureButton = GestureNone;
                if (was == GestureMinimapLeft) MinimapDragEnded?.Invoke();
                else WindowGestureEnded?.Invoke();
            }
            if (_ctrlAltHeld)
            {
                _ctrlAltHeld = false;
                CtrlAltHoldChanged?.Invoke(false);
            }
            UninstallRuleHooks();
            ApplyMiddleBlock();
            _mouse.Suspended = true;
        }
        else
        {
            _mouse.Suspended = false;
            InstallRuleHooks();
            ApplyMiddleBlock();
            bool held = IsModifierDown(VK_CONTROL) && IsModifierDown(VK_MENU);
            if (held != _ctrlAltHeld)
            {
                _ctrlAltHeld = held;
                CtrlAltHoldChanged?.Invoke(held);
            }
        }
    }

    public void SetExtraPanSurfaces(IEnumerable<IntPtr> handles)
    {
        _mouse.SetExtraPanSurfaces(handles);
    }

    public void ClearExtraPanSurfaces()
    {
        _mouse.ClearExtraPanSurfaces();
    }

    /// <summary>
    /// Install WH_MOUSE_LL on the calling (UI) thread. Blocks WM_MBUTTONDOWN
    /// system-wide; matching WM_MBUTTONUP must pass through so any window
    /// that received the down before Install can complete its release.
    /// Idempotent.
    /// </summary>
    public void EnableMiddleButtonBlock()
    {
        _middleBlockWanted = true;
        ApplyMiddleBlock();
    }

    public void DisableMiddleButtonBlock()
    {
        _middleBlockWanted = false;
        ApplyMiddleBlock();
    }

    private void ApplyMiddleBlock()
    {
        // The suspension releases the hook even while a consumer (overview)
        // still wants it; resume re-applies from the remembered wish.
        bool want = _middleBlockWanted && !_suspended;
        if (want)
        {
            if (_middleBlockHandle is { IsInvalid: false }) return;
            _middleBlockProc = MiddleButtonHookCallback;
            _middleBlockHandle = PInvoke.SetWindowsHookEx(
                WINDOWS_HOOK_ID.WH_MOUSE_LL,
                _middleBlockProc,
                PInvoke.GetModuleHandle((string?)null),
                0);
            if (_middleBlockHandle.IsInvalid)
            {
                _middleBlockHandle.Dispose();
                _middleBlockHandle = null;
                _middleBlockProc = null;
            }
        }
        else
        {
            if (_middleBlockHandle == null) return;
            _middleBlockHandle.Dispose();
            _middleBlockHandle = null;
            _middleBlockProc = null;
        }
    }

    private LRESULT MiddleButtonHookCallback(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode >= 0 && (uint)wParam.Value == PInvoke.WM_MBUTTONDOWN)
            return (LRESULT)1;
        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    // ==================== Window-rule pass-through hooks ====================

    private const uint VK_CONTROL = 0x11;
    private const uint VK_MENU = 0x12;
    private const uint VK_SHIFT = 0x10;

    private void InstallRuleHooks()
    {
        // Idempotent: resume after a suspension re-installs without leaking
        // a second hook chain on top of the live one.
        if (_ruleMouseHandle is { IsInvalid: false } || _ruleKeyHandle is { IsInvalid: false }) return;

        // Sync the hold tracker with whatever is already pressed at install,
        // so the first edge event after startup compares against reality.
        _ctrlAltHeld = IsModifierDown(VK_CONTROL) && IsModifierDown(VK_MENU);

        _ruleMouseProc = RuleMouseHookCallback;
        _ruleMouseHandle = PInvoke.SetWindowsHookEx(
            WINDOWS_HOOK_ID.WH_MOUSE_LL,
            _ruleMouseProc,
            PInvoke.GetModuleHandle((string?)null),
            0);
        if (_ruleMouseHandle.IsInvalid)
        {
            _ruleMouseHandle.Dispose();
            _ruleMouseHandle = null;
            _ruleMouseProc = null;
        }

        _ruleKeyProc = RuleKeyHookCallback;
        _ruleKeyHandle = PInvoke.SetWindowsHookEx(
            WINDOWS_HOOK_ID.WH_KEYBOARD_LL,
            _ruleKeyProc,
            PInvoke.GetModuleHandle((string?)null),
            0);
        if (_ruleKeyHandle.IsInvalid)
        {
            _ruleKeyHandle.Dispose();
            _ruleKeyHandle = null;
            _ruleKeyProc = null;
        }
    }

    private void UninstallRuleHooks()
    {
        if (_ruleMouseHandle != null)
        {
            _ruleMouseHandle.Dispose();
            _ruleMouseHandle = null;
            _ruleMouseProc = null;
        }
        if (_ruleKeyHandle != null)
        {
            _ruleKeyHandle.Dispose();
            _ruleKeyHandle = null;
            _ruleKeyProc = null;
        }
    }

    /// <summary>
    /// WH_MOUSE_LL: block mouse button-downs whose combo the effective
    /// WindowRule for the window under the cursor does not pass through.
    /// Button-ups always pass so a window that saw the down can complete
    /// its release (same pattern as <see cref="MiddleButtonHookCallback"/>).
    /// Any failure to resolve window facts falls open (pass through).
    /// </summary>
    private LRESULT RuleMouseHookCallback(int nCode, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                uint msg = (uint)wParam.Value;
                if (HandleGestureMessage(msg))
                    return (LRESULT)1;

                // A middle-button down over the minimap is the camera-pan
                // gesture: RawMouseInput picks it up from the raw stream (raw
                // input is independent of this hook), so block the normal-
                // queue delivery — the app under the map must not see it.
                if (msg == PInvoke.WM_MBUTTONDOWN &&
                    MinimapHitTest?.Invoke(CursorX(), CursorY()) == true)
                    return (LRESULT)1;

                if (_rulesStore.Rules.Count > 0 && IsMouseButtonDown(msg))
                {
                    string combo = DescribeMouseCombo(msg, lParam);
                    WindowFacts facts = CursorWindowFacts();
                    if (!InputPassPolicy.ShouldPassMouse(
                            _rulesStore.Rules, facts.ProcessName, facts.ExePath, facts.Title, combo))
                        return (LRESULT)1;
                }
            }
        }
        catch
        {
            // Never let a hook callback throw: fall open and pass through.
        }
        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    /// <summary>
    /// Detects the global Alt+LMB drag / Alt+RMB resize gestures. The button
    /// down is consumed (hook blocks it) only when the coordinator's filter
    /// accepts the gesture; moves and ups pass through untouched. Shift and
    /// Ctrl may accompany Alt: the coordinator reads them at grab time
    /// (Shift = BFS cluster, Ctrl = single window), the gate only requires
    /// that Alt is down and no other gesture-taking key replaced it.
    /// </summary>
    private bool HandleGestureMessage(uint msg)
    {
        switch (msg)
        {
            case PInvoke.WM_LBUTTONDOWN:
                // Ctrl+Alt+LMB belongs to the minimap only while the cursor is
                // over the visible map; over a window it stays the ordinary
                // Alt gesture with Ctrl (single-window drag, Ctrl-drop stack),
                // and over neither it toggles the map's visibility.
                if (IsCtrlAltDown())
                {
                    if (MinimapHitTest?.Invoke(CursorX(), CursorY()) == true)
                    {
                        MinimapLeftPressed?.Invoke(CursorX(), CursorY());
                        _gestureButton = GestureMinimapLeft;
                        return true;
                    }
                    if (IsAltDown() && AltLeftDownFilter?.Invoke(CursorX(), CursorY()) == true)
                    {
                        _gestureButton = GestureLeft;
                        return true;
                    }
                    MinimapLeftPressed?.Invoke(CursorX(), CursorY());
                    _gestureButton = GestureMinimapLeft;
                    return true;
                }
                if (IsAltDown() && AltLeftDownFilter?.Invoke(CursorX(), CursorY()) == true)
                {
                    _gestureButton = GestureLeft;
                    return true;
                }
                return false;

            case PInvoke.WM_RBUTTONDOWN:
                if (IsCtrlAltDown())
                {
                    MinimapSettingsRequested?.Invoke(CursorX(), CursorY());
                    return true;
                }
                if (IsAltDown() && AltRightDownFilter?.Invoke(CursorX(), CursorY()) == true)
                {
                    _gestureButton = GestureRight;
                    return true;
                }
                return false;

            case PInvoke.WM_MOUSEMOVE:
                if (_gestureButton == GestureMinimapLeft)
                    MinimapDragMoved?.Invoke(CursorX(), CursorY());
                else if (_gestureButton != GestureNone)
                    WindowGestureMoved?.Invoke(CursorX(), CursorY());
                return false;

            case PInvoke.WM_LBUTTONUP:
                if (_gestureButton == GestureLeft)
                {
                    _gestureButton = GestureNone;
                    WindowGestureEnded?.Invoke();
                }
                else if (_gestureButton == GestureMinimapLeft)
                {
                    _gestureButton = GestureNone;
                    MinimapDragEnded?.Invoke();
                }
                return false;

            case PInvoke.WM_RBUTTONUP:
                if (_gestureButton == GestureRight)
                {
                    _gestureButton = GestureNone;
                    WindowGestureEnded?.Invoke();
                }
                return false;

            default:
                return false;
        }
    }

    private static bool IsAltDown() => IsModifierDown(VK_MENU);

    private static bool IsCtrlAltDown() =>
        IsModifierDown(VK_MENU) && IsModifierDown(VK_CONTROL);

    private static int CursorX()
    {
        PInvoke.GetCursorPos(out var pt);
        return pt.X;
    }

    private static int CursorY()
    {
        PInvoke.GetCursorPos(out var pt);
        return pt.Y;
    }

    /// <summary>
    /// WH_KEYBOARD_LL: block key down/up events whose combo the effective
    /// WindowRule for the foreground window does not pass through. Any
    /// failure to resolve window facts falls open (pass through).
    /// </summary>
    private LRESULT RuleKeyHookCallback(int nCode, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                TapCtrlAltHold((uint)wParam.Value, lParam);

                if (_rulesStore.Rules.Count > 0 &&
                    IsKeyMessage((uint)wParam.Value))
                {
                    string combo = ComboName(KeyName((uint)wParam.Value));
                    WindowFacts facts = ForegroundWindowFacts();
                    if (!InputPassPolicy.ShouldPassKeys(
                            _rulesStore.Rules, facts.ProcessName, facts.ExePath, facts.Title, combo))
                        return (LRESULT)1;
                }
            }
        }
        catch
        {
            // Never let a hook callback throw: fall open and pass through.
        }
        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    /// <summary>
    /// Passive tap on every Ctrl/Alt key edge: re-evaluate the hold state and
    /// announce changes only. Runs before the rule filtering so the combo is
    /// tracked even when no window rules are configured.
    /// </summary>
    private void TapCtrlAltHold(uint msg, IntPtr lParam)
    {
        if (!IsKeyMessage(msg)) return;
        // KBDLLHOOKSTRUCT's first field is the virtual key code.
        uint vkCode = (uint)Marshal.ReadInt32(lParam);
        if (vkCode != VK_CONTROL && vkCode != VK_MENU) return;

        bool held = IsModifierDown(VK_CONTROL) && IsModifierDown(VK_MENU);
        if (held == _ctrlAltHeld) return;
        _ctrlAltHeld = held;
        CtrlAltHoldChanged?.Invoke(held);
    }

    private static bool IsMouseButtonDown(uint msg) =>
        msg == PInvoke.WM_LBUTTONDOWN ||
        msg == PInvoke.WM_RBUTTONDOWN ||
        msg == PInvoke.WM_MBUTTONDOWN ||
        msg == PInvoke.WM_XBUTTONDOWN;

    private static bool IsKeyMessage(uint msg) =>
        msg == PInvoke.WM_KEYDOWN ||
        msg == PInvoke.WM_KEYUP ||
        msg == PInvoke.WM_SYSKEYDOWN ||
        msg == PInvoke.WM_SYSKEYUP;

    /// <summary>
    /// Combo name for a mouse button-down message: "left" / "middle" /
    /// "right" / "x1" / "x2", prefixed with held modifiers in the fixed
    /// order ctrl+alt+shift (e.g. "alt+left").
    /// </summary>
    private static string DescribeMouseCombo(uint msg, LPARAM lParam)
    {
        string button;
        if (msg == PInvoke.WM_LBUTTONDOWN) button = "left";
        else if (msg == PInvoke.WM_RBUTTONDOWN) button = "right";
        else if (msg == PInvoke.WM_MBUTTONDOWN) button = "middle";
        else
        {
            // WM_XBUTTONDOWN: MSLLHOOKSTRUCT.mouseData carries XBUTTON1 (1) / XBUTTON2 (2).
            MSLLHOOKSTRUCT info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            button = info.mouseData == 2 ? "x2" : "x1";
        }
        return ComboName(button);
    }

    /// <summary>
    /// Combo name for a virtual key: letters/digits as characters, F1-F24 as
    /// "f1".."f24", well-known navigation keys by name, anything else as
    /// "vk_0xNN". Prefixed with held modifiers (ctrl+alt+shift order).
    /// </summary>
    private static string KeyName(uint vk)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString().ToLowerInvariant();
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        // 0x60-0x69 are the numpad digits; 0x6A-0x6F are the operator keys
        // and fall through to the generic vk_ name instead.
        if (vk is >= 0x60 and <= 0x69) return "numpad" + (char)('0' + (vk - 0x60));
        if (vk is >= 0x70 and <= 0x87) return "f" + (vk - 0x6F);

        return vk switch
        {
            0x08 => "backspace",
            0x09 => "tab",
            0x0D => "enter",
            0x1B => "escape",
            0x20 => "space",
            0x21 => "pageup",
            0x22 => "pagedown",
            0x23 => "end",
            0x24 => "home",
            0x25 => "left",
            0x26 => "up",
            0x27 => "right",
            0x28 => "down",
            0x2D => "insert",
            0x2E => "delete",
            _ => "vk_0x" + vk.ToString("X2"),
        };
    }

    private static string ComboName(string key)
    {
        var parts = new List<string>(4);
        if (IsModifierDown(VK_CONTROL)) parts.Add("ctrl");
        if (IsModifierDown(VK_MENU)) parts.Add("alt");
        if (IsModifierDown(VK_SHIFT)) parts.Add("shift");
        parts.Add(key);
        return string.Join("+", parts);
    }

    private static bool IsModifierDown(uint vk) =>
        (PInvoke.GetAsyncKeyState((int)vk) & 0x8000) != 0;

    private readonly record struct WindowFacts(string? ProcessName, string? ExePath, string? Title);

    private WindowFacts CursorWindowFacts()
    {
        PInvoke.GetCursorPos(out var pt);
        HWND hit = PInvoke.WindowFromPoint(new System.Drawing.Point(pt.X, pt.Y));
        if (hit == HWND.Null) return default;

        // WindowFromPoint lands on whichever child control is under the cursor;
        // rules match top-level windows.
        HWND root = PInvoke.GetAncestor(hit, GET_ANCESTOR_FLAGS.GA_ROOT);
        return FactsForWindow(root == HWND.Null ? hit : root);
    }

    private WindowFacts ForegroundWindowFacts()
    {
        HWND fg = PInvoke.GetForegroundWindow();
        if (fg == HWND.Null) return default;
        return FactsForWindow(fg);
    }

    private unsafe WindowFacts FactsForWindow(IntPtr hWnd)
    {
        string? processName = null;
        string? exePath = null;
        try
        {
            uint pid = 0;
            _ = PInvoke.GetWindowThreadProcessId((HWND)hWnd, &pid);
            if (pid != 0)
            {
                using Process proc = Process.GetProcessById((int)pid);
                processName = proc.ProcessName;
                try { exePath = proc.MainModule?.FileName; }
                catch { /* access denied or bitness mismatch: leave null */ }
            }
        }
        catch { /* process gone: leave null */ }

        string title = string.Empty;
        try
        {
            HWND h = (HWND)hWnd;
            int len = PInvoke.GetWindowTextLength(h);
            if (len > 0)
            {
                char[] buffer = new char[len + 1];
                int written;
                fixed (char* p = buffer)
                    written = PInvoke.GetWindowText(h, new PWSTR(p), buffer.Length);
                if (written > 0) title = new string(buffer[..written]);
            }
        }
        catch { /* dead HWND: leave empty */ }

        return new WindowFacts(processName, exePath, title);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _config.Changed -= OnConfigChanged;
        DisableMiddleButtonBlock();
        UninstallRuleHooks();

        _winEvents.Dispose();
        _mouse.Dispose();
        _msgWindow.Dispose();
    }
}
