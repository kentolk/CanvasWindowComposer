using System;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Single hidden NativeWindow that handles WM_HOTKEY (Alt+S search, Alt+Q overview).
/// </summary>
internal sealed class MessageWindow : NativeWindow, IDisposable
{
    private const int HOTKEY_SEARCH = 1;
    private const int HOTKEY_OVERVIEW = 2;
    private const int HOTKEY_ESCAPE = 3;
    private const int HOTKEY_NAV_LEFT = 4;
    private const int HOTKEY_NAV_RIGHT = 5;
    private const int HOTKEY_NAV_UP = 6;
    private const int HOTKEY_NAV_DOWN = 7;
    private const int HOTKEY_ARRANGE_GRID = 8;
    private const int HOTKEY_NAV_W = 55;
    private const int HOTKEY_NAV_A = 56;
    private const int HOTKEY_NAV_S = 57;
    private const int HOTKEY_NAV_D = 58;
    // Ctrl+Alt+E toggles edge pan (cursor-at-screen-edge canvas panning).
    // Id 59: every lower id is taken, and retired id 25 stays unassigned.
    private const int HOTKEY_TOGGLE_CURSOR_PAN = 59;
    // Id 60 is retired: it was Ctrl+Alt+L (unified launcher hotkey), removed
    // on user request - Alt+S is the single launcher entry point. Like
    // retired id 25, it stays unassigned.
    // Ctrl+Alt+P opens a live DWM portal for the window under the cursor
    // (step 18). Id 61: the roadmap range continues after the launcher.
    private const int HOTKEY_PORTAL = 61;
    // Ctrl+Alt+O hold-to-peek on the window selected in the search overlay
    // (step 16). Id 62: the roadmap range continues after the portal.
    private const int HOTKEY_PEEK = 62;
    // Ctrl+Alt+PageDown cycles the tab of the focused window's tab stack
    // (step 13). Id 63: the roadmap range continues after the peek.
    private const int HOTKEY_TAB_CYCLE = 63;
    // Ctrl+Alt+I toggles the game-mode input pause (manual half of the
    // mouse-lag-in-games fix): releases the global hooks and the raw drain.
    // Id 64: the roadmap range continues after the tab cycle.
    private const int HOTKEY_INPUT_PAUSE = 64;
    // Ctrl+Alt+H toggles the focused window's shade strip (step 21). The
    // tray menu steals focus from the window it is meant to shade, so the
    // hotkey is the practical entry. Id 65: continues after the input pause.
    private const int HOTKEY_SHADE = 65;

    // Working spaces, three families of five (slots 1-5), ids contiguous:
    // Shift+Alt+1-5 teleport the camera, Ctrl+Alt+1-5 moves the focused
    // window, Shift+Ctrl+Alt+1-5 reassigns the zone to the current view.
    private const int HOTKEY_WS_TELEPORT = 9;
    private const int HOTKEY_WS_MOVE = 14;
    private const int HOTKEY_WS_SAVE = 19;
    private const int HOTKEY_CLOSE_F15 = 54;

    // Alt+M FitWindow. Id 24: the working-space families occupy 9-23.
    private const int HOTKEY_FIT = 24;

    // Shift+Ctrl+Alt+Arrow nudge (ids 26-29). Shift+Ctrl+Alt because
    // Ctrl+Alt+Arrow already belongs to window navigation. Id 25 is retired
    // (was pseudo-fullscreen, removed as a duplicate of Alt+M).
    private const int HOTKEY_NUDGE_LEFT = 26;
    private const int HOTKEY_NUDGE_RIGHT = 27;
    private const int HOTKEY_NUDGE_UP = 28;
    private const int HOTKEY_NUDGE_DOWN = 29;
    private const int HOTKEY_BOOKMARK_JUMP = 30;
    private const int HOTKEY_BOOKMARK_SAVE = 39;
    private const int HOTKEY_HOME = 48;
    private const int HOTKEY_MRU_SWITCHER = 49;
    private const int HOTKEY_SNAP_STOP_LEFT = 50;
    private const int HOTKEY_SNAP_STOP_RIGHT = 51;
    private const int HOTKEY_SNAP_STOP_UP = 52;
    private const int HOTKEY_SNAP_STOP_DOWN = 53;

    private const uint VK_D1 = 0x31;
    private const uint VK_F15 = 0x7E;

    private const uint VK_S = 0x53;
    private const uint VK_D = 0x44;
    private const uint VK_Q = 0x51;
    private const uint VK_M = 0x4D;
    private const uint VK_E = 0x45;
    private const uint VK_P = 0x50;
    private const uint VK_O = 0x4F;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_LEFT = 0x25;
    private const uint VK_UP = 0x26;
    private const uint VK_RIGHT = 0x27;
    private const uint VK_DOWN = 0x28;
    private const uint VK_NEXT = 0x22;
    private const uint VK_G = 0x47;
    private const uint VK_I = 0x49;
    private const uint VK_H = 0x48;
    private const uint VK_A = 0x41;
    private const uint VK_W = 0x57;
    private const uint VK_F1 = 0x70;
    private const uint VK_SPACE = 0x20;

    private static readonly (int Id, uint Key, NavDirection Direction)[] WasdNavigationHotkeys =
    {
        (HOTKEY_NAV_W, VK_W, NavDirection.Up),
        (HOTKEY_NAV_A, VK_A, NavDirection.Left),
        (HOTKEY_NAV_S, VK_S, NavDirection.Down),
        (HOTKEY_NAV_D, VK_D, NavDirection.Right)
    };

    private Action? _onSearchHotkey;
    private Action? _onOverviewHotkey;
    private Action? _onEscHotkey;
    private bool _escRegistered;
    private Action<NavDirection>? _onNavigate;
    private Action<NavDirection>? _onNavigateToWindow;
    private Action? _onArrangeGrid;
    private bool _navRegistered;

    private Action<int>? _onWorkspaceTeleport;
    private Action<int>? _onWorkspaceMoveWindow;
    private Action<int>? _onWorkspaceReassign;
    private bool _wsRegistered;

    private bool _searchRegistered;
    private bool _overviewRegistered;

    private Action? _onCloseWindowHotkey;
    private bool _closeRegistered;

    private Action? _onFitWindowHotkey;
    private bool _fitRegistered;

    private Action? _onToggleCursorPan;
    private bool _cursorPanRegistered;

    private Action? _onPortalHotkey;
    private bool _portalRegistered;

    private Action? _onPeekHotkey;
    private bool _peekRegistered;

    private Action? _onTabCycleHotkey;
    private bool _tabCycleRegistered;

    private Action? _onInputPauseHotkey;
    private bool _inputPauseRegistered;

    private Action? _onShadeHotkey;
    private bool _shadeRegistered;

    private Action<NavDirection>? _onNudge;
    private bool _nudgeRegistered;
    private Action<int>? _onBookmarkJump;
    private Action<int>? _onBookmarkSave;
    private Action? _onHome;
    private readonly bool[] _bookmarkJumpRegistered = new bool[WorkingSpaces.SlotCount];
    private readonly bool[] _bookmarkSaveRegistered = new bool[WorkingSpaces.SlotCount];
    private bool _homeRegistered;
    private Action? _onMruSwitcher;
    private bool _mruSwitcherRegistered;
    private Action<NavDirection>? _onSnapStop;
    private bool _snapStopRegistered;

    public MessageWindow()
    {
        CreateHandle(new CreateParams());
    }

    /// <summary>
    /// Point F15 at the close-target callback. F15 is a function key that other
    /// apps rarely bind, so it is registered globally and unconditionally once a
    /// callback is supplied; the consumer scopes it to overview-zoom mode. Passing
    /// null releases the hotkey.
    /// </summary>
    public void RegisterCloseWindowHandler(Action? onCloseWindow)
    {
        _onCloseWindowHotkey = onCloseWindow;
        const HOT_KEY_MODIFIERS modifiers = HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _closeRegistered = ApplyHotkey(_closeRegistered, onCloseWindow != null,
            HOTKEY_CLOSE_F15, modifiers, VK_F15);
    }

    /// <summary>
    /// Point the Alt+S / Alt+Q hotkeys at the given callbacks. A null callback
    /// means "don't register this hotkey" — it stays free for other apps.
    ///
    /// Safe to call repeatedly: DisableSearch / DisableZoomHotkey can be edited
    /// in config.ini while the app is running, so each hotkey is registered or
    /// released to match whatever it was handed this time.
    /// </summary>
    public void RegisterHandlers(Action? onSearchHotkey, Action? onOverviewHotkey)
    {
        _onSearchHotkey = onSearchHotkey;
        _onOverviewHotkey = onOverviewHotkey;

        const HOT_KEY_MODIFIERS modifiers = HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _searchRegistered = ApplyHotkey(_searchRegistered, onSearchHotkey != null, HOTKEY_SEARCH, modifiers, VK_S);
        _overviewRegistered = ApplyHotkey(_overviewRegistered, onOverviewHotkey != null, HOTKEY_OVERVIEW, modifiers, VK_Q);
    }

    /// <summary>
    /// Point the Alt+M FitWindow hotkey at the given callback. A null callback
    /// releases it, leaving Alt+M free for other apps. Safe to call repeatedly:
    /// DisableFitHotkey can be edited in config.ini while the app is running.
    /// </summary>
    public void RegisterFitWindowHandler(Action? onFitWindow)
    {
        _onFitWindowHotkey = onFitWindow;
        const HOT_KEY_MODIFIERS modifiers = HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _fitRegistered = ApplyHotkey(_fitRegistered, onFitWindow != null, HOTKEY_FIT, modifiers, VK_M);
    }

    /// <summary>
    /// Point the Ctrl+Alt+E edge-pan toggle hotkey at the given callback.
    /// A null callback releases it. Registered unconditionally so the feature
    /// can always be switched back on; Ctrl+Alt matches the other canvas
    /// bindings (navigation, grid, spaces).
    /// </summary>
    public void RegisterCursorPanHandler(Action? onToggleCursorPan)
    {
        _onToggleCursorPan = onToggleCursorPan;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _cursorPanRegistered = ApplyHotkey(_cursorPanRegistered, onToggleCursorPan != null, HOTKEY_TOGGLE_CURSOR_PAN, modifiers, VK_E);
    }

    /// <summary>
    /// Point the Ctrl+Alt+P portal hotkey at the given callback. A null
    /// callback releases it. Registered unconditionally like the edge-pan
    /// toggle: the feature has no config flag, so the binding always exists.
    /// </summary>
    public void RegisterPortalHandler(Action? onPortalHotkey)
    {
        _onPortalHotkey = onPortalHotkey;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _portalRegistered = ApplyHotkey(_portalRegistered, onPortalHotkey != null, HOTKEY_PORTAL, modifiers, VK_P);
    }

    /// <summary>
    /// Point the Ctrl+Alt+O hold-to-peek hotkey at the given callback. A null
    /// callback releases it. Registered only while EnableHoldToPeek is on so
    /// the binding does not squat on Ctrl+Alt+O when the feature is disabled.
    /// </summary>
    public void RegisterPeekHandler(Action? onPeekHotkey)
    {
        _onPeekHotkey = onPeekHotkey;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _peekRegistered = ApplyHotkey(_peekRegistered, onPeekHotkey != null, HOTKEY_PEEK, modifiers, VK_O);
    }

    /// <summary>
    /// Point the Ctrl+Alt+PageDown tab-cycle hotkey at the given callback. A
    /// null callback releases it. Registered only while EnableTabStacks is on
    /// so the binding does not squat on Ctrl+Alt+PageDown when the feature is
    /// disabled.
    /// </summary>
    public void RegisterTabCycleHandler(Action? onTabCycleHotkey)
    {
        _onTabCycleHotkey = onTabCycleHotkey;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _tabCycleRegistered = ApplyHotkey(_tabCycleRegistered, onTabCycleHotkey != null, HOTKEY_TAB_CYCLE, modifiers, VK_NEXT);
    }

    /// <summary>
    /// Point the Ctrl+Alt+I game-mode input-pause hotkey at the given callback.
    /// A null callback releases it. Registered unconditionally: the pause is
    /// the escape hatch for hook latency / anticheat conflicts, so the binding
    /// must always exist. WM_HOTKEY delivery does not ride the LL hooks, so the
    /// toggle keeps working while the input is suspended.
    /// </summary>
    public void RegisterInputPauseHandler(Action? onInputPauseHotkey)
    {
        _onInputPauseHotkey = onInputPauseHotkey;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _inputPauseRegistered = ApplyHotkey(_inputPauseRegistered, onInputPauseHotkey != null, HOTKEY_INPUT_PAUSE, modifiers, VK_I);
    }

    /// <summary>
    /// Point the Ctrl+Alt+H window-shade hotkey at the given callback.
    /// A null callback releases it. Registered unconditionally, like the
    /// input pause: opening the tray menu steals focus from the window the
    /// shade would act on, so the binding is the practical entry.
    /// </summary>
    public void RegisterShadeHandler(Action? onShadeHotkey)
    {
        _onShadeHotkey = onShadeHotkey;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _shadeRegistered = ApplyHotkey(_shadeRegistered, onShadeHotkey != null, HOTKEY_SHADE, modifiers, VK_H);
    }

    /// <summary>
    /// Point the Shift+Ctrl+Alt+Arrow nudge hotkeys at the given callback.
    /// The save family already owns Shift+Ctrl+Alt+digits; arrows are free.
    /// A null callback releases all four.
    /// </summary>
    public void RegisterNudgeHandlers(Action<NavDirection>? onNudge)
    {
        _onNudge = onNudge;
        bool wanted = onNudge != null;
        if (wanted == _nudgeRegistered) return;

        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_SHIFT
            | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;

        if (!wanted)
        {
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NUDGE_LEFT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NUDGE_RIGHT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NUDGE_UP);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NUDGE_DOWN);
            _nudgeRegistered = false;
            return;
        }

        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NUDGE_LEFT, modifiers, VK_LEFT);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NUDGE_RIGHT, modifiers, VK_RIGHT);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NUDGE_UP, modifiers, VK_UP);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NUDGE_DOWN, modifiers, VK_DOWN);
        _nudgeRegistered = true;
    }

    /// <summary>Register or unregister one hotkey to match <paramref name="wanted"/>. Returns the new state.</summary>
    private bool ApplyHotkey(bool registered, bool wanted, int id, HOT_KEY_MODIFIERS modifiers, uint vk)
    {
        if (wanted == registered) return registered;
        if (!wanted)
        {
            PInvoke.UnregisterHotKey((HWND)Handle, id);
            return false;
        }
        // Registration can legitimately fail if another app already owns the
        // combination; report what actually happened so a later toggle retries.
        return PInvoke.RegisterHotKey((HWND)Handle, id, modifiers, vk);
    }

    /// <summary>
    /// Registers a family of hotkeys sharing one modifier set as
    /// all-or-nothing: any failure rolls the whole family back, so the
    /// registered flag never lies about hotkeys that never arrived and a
    /// later toggle retries cleanly.
    /// </summary>
    private bool RegisterHotkeyFamily(int[] ids, uint[] vks, HOT_KEY_MODIFIERS modifiers)
    {
        bool ok = true;
        for (int i = 0; i < ids.Length; i++)
            ok &= PInvoke.RegisterHotKey((HWND)Handle, ids[i], modifiers, vks[i]);

        if (!ok)
            foreach (int id in ids)
                PInvoke.UnregisterHotKey((HWND)Handle, id);

        return ok;
    }


    /// <summary>
    /// Register the canvas navigation hotkeys: Ctrl+Alt+Arrow steps the camera
    /// (<paramref name="onNavigate"/>), Ctrl+Alt+WASD jumps to the neighbour
    /// window in that direction (<paramref name="onNavigateToWindow"/>, falling
    /// back to <paramref name="onNavigate"/> when null), Ctrl+Alt+G arranges
    /// the grid.
    ///
    /// Ctrl+Alt rather than the more obvious Win+Arrow because the shell owns
    /// Win+Arrow for Snap and RegisterHotKey fails with
    /// ERROR_HOTKEY_ALREADY_REGISTERED for it. The only way to take those keys
    /// is a low-level keyboard hook that swallows them before the shell, which
    /// would break Snap system-wide and put every keystroke through our UI
    /// thread - not worth it for a binding.
    /// </summary>
    public void RegisterNavigationHandlers(Action<NavDirection>? onNavigate, Action? onArrangeGrid,
        Action<NavDirection>? onNavigateToWindow = null)
    {
        _onNavigate = onNavigate;
        _onNavigateToWindow = onNavigateToWindow;
        _onArrangeGrid = onArrangeGrid;

        bool wanted = onNavigate != null || onArrangeGrid != null;
        if (wanted == _navRegistered) return;

        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;

        if (!wanted)
        {
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NAV_LEFT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NAV_RIGHT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NAV_UP);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_NAV_DOWN);
            foreach (var hotkey in WasdNavigationHotkeys)
                PInvoke.UnregisterHotKey((HWND)Handle, hotkey.Id);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_ARRANGE_GRID);
            _navRegistered = false;
            return;
        }

        int[] ids = [HOTKEY_NAV_LEFT, HOTKEY_NAV_RIGHT, HOTKEY_NAV_UP, HOTKEY_NAV_DOWN,
            .. WasdNavigationHotkeys.Select(h => h.Id), HOTKEY_ARRANGE_GRID];
        uint[] vks = [VK_LEFT, VK_RIGHT, VK_UP, VK_DOWN,
            .. WasdNavigationHotkeys.Select(h => h.Key), VK_G];
        _navRegistered = RegisterHotkeyFamily(ids, vks, modifiers);
    }

    internal static bool TryGetWasdNavigationDirection(int hotkeyId, out NavDirection direction)
    {
        foreach (var hotkey in WasdNavigationHotkeys)
        {
            if (hotkey.Id != hotkeyId) continue;
            direction = hotkey.Direction;
            return true;
        }

        direction = default;
        return false;
    }

    /// <summary>
    /// Register the Working Space hotkeys: Shift+Alt+1-5 teleports the camera
    /// to zone N, Ctrl+Alt+1-5 moves the focused window into zone N, and
    /// Shift+Ctrl+Alt+1-5 reassigns zone N to the current camera position.
    ///
    /// RegisterHotKey matches on virtual-key codes, so the digit row works
    /// regardless of what Alt+Shift maps to on the active keyboard layout.
    /// </summary>
    public void RegisterWorkspaceHandlers(
        Action<int>? onTeleport, Action<int>? onMoveWindow, Action<int>? onReassign)
    {
        _onWorkspaceTeleport = onTeleport;
        _onWorkspaceMoveWindow = onMoveWindow;
        _onWorkspaceReassign = onReassign;

        bool wanted = onTeleport != null || onMoveWindow != null || onReassign != null;
        if (wanted == _wsRegistered) return;

        if (!wanted)
        {
            for (int slot = 0; slot < WorkingSpaces.SlotCount; slot++)
            {
                PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_WS_TELEPORT + slot);
                PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_WS_MOVE + slot);
                PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_WS_SAVE + slot);
            }
            _wsRegistered = false;
            return;
        }

        const HOT_KEY_MODIFIERS teleportMods =
            HOT_KEY_MODIFIERS.MOD_SHIFT | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        const HOT_KEY_MODIFIERS moveMods =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        const HOT_KEY_MODIFIERS saveMods =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_SHIFT
            | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;

        int count = WorkingSpaces.SlotCount;
        int[] slots = new int[count];
        uint[] vks = new uint[count];
        for (int i = 0; i < count; i++)
        {
            slots[i] = HOTKEY_WS_TELEPORT + i;
            vks[i] = VK_D1 + (uint)i;
        }

        bool ok = RegisterHotkeyFamily(slots, vks, teleportMods);
        for (int i = 0; i < count; i++) slots[i] = HOTKEY_WS_MOVE + i;
        ok &= RegisterHotkeyFamily(slots, vks, moveMods);
        for (int i = 0; i < count; i++) slots[i] = HOTKEY_WS_SAVE + i;
        ok &= RegisterHotkeyFamily(slots, vks, saveMods);
        _wsRegistered = ok;
    }

    public void RegisterBookmarkHandlers(Action<int>? onJump, Action<int>? onSave, Action? onHome)
    {
        _onBookmarkJump = onJump;
        _onBookmarkSave = onSave;
        _onHome = onHome;
        const HOT_KEY_MODIFIERS jumpMods = HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        const HOT_KEY_MODIFIERS saveMods =
            HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_SHIFT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;

        for (int slot = 0; slot < WorkingSpaces.SlotCount; slot++)
        {
            _bookmarkJumpRegistered[slot] = ApplyHotkey(
                _bookmarkJumpRegistered[slot], onJump != null, HOTKEY_BOOKMARK_JUMP + slot,
                jumpMods, VK_D1 + (uint)slot);
            _bookmarkSaveRegistered[slot] = ApplyHotkey(
                _bookmarkSaveRegistered[slot], onSave != null, HOTKEY_BOOKMARK_SAVE + slot,
                saveMods, VK_F1 + (uint)slot);
        }

        _homeRegistered = ApplyHotkey(_homeRegistered, onHome != null, HOTKEY_HOME, jumpMods, VK_A);
    }

    public void RegisterMruSwitcherHandler(Action? onMruSwitcher)
    {
        _onMruSwitcher = onMruSwitcher;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _mruSwitcherRegistered = ApplyHotkey(
            _mruSwitcherRegistered, onMruSwitcher != null, HOTKEY_MRU_SWITCHER, modifiers, VK_SPACE);
    }

    public void RegisterSnapStopHandler(Action<NavDirection>? onSnapStop)
    {
        _onSnapStop = onSnapStop;
        bool wanted = onSnapStop != null;
        if (wanted == _snapStopRegistered) return;

        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_SHIFT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        if (!wanted)
        {
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SNAP_STOP_LEFT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SNAP_STOP_RIGHT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SNAP_STOP_UP);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SNAP_STOP_DOWN);
            _snapStopRegistered = false;
            return;
        }

        int[] ids = [HOTKEY_SNAP_STOP_LEFT, HOTKEY_SNAP_STOP_RIGHT, HOTKEY_SNAP_STOP_UP, HOTKEY_SNAP_STOP_DOWN];
        uint[] vks = [VK_LEFT, VK_RIGHT, VK_UP, VK_DOWN];
        _snapStopRegistered = RegisterHotkeyFamily(ids, vks, modifiers);
    }

    /// <summary>
    /// Register Esc as a global hotkey. Caller is responsible for pairing this
    /// with <see cref="DisableEscHotkey"/> when the gate (e.g. overview open)
    /// closes — Esc is heavily used by other apps and we shouldn't hold it
    /// outside the moments we actually consume it.
    /// </summary>
    public void EnableEscHotkey(Action onEsc)
    {
        _onEscHotkey = onEsc;
        if (_escRegistered) return;
        const HOT_KEY_MODIFIERS modifiers = HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _escRegistered = PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_ESCAPE, modifiers, VK_ESCAPE);
    }

    public void DisableEscHotkey()
    {
        if (_escRegistered)
        {
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_ESCAPE);
            _escRegistered = false;
        }
        _onEscHotkey = null;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == (int)PInvoke.WM_HOTKEY)
        {
            if (TryGetWasdNavigationDirection(m.WParam.ToInt32(), out NavDirection wasdDirection))
            {
                (_onNavigateToWindow ?? _onNavigate)?.Invoke(wasdDirection);
                return;
            }

            switch (m.WParam.ToInt32())
            {
                case HOTKEY_SEARCH:
                    _onSearchHotkey?.Invoke();
                    return;
                case HOTKEY_OVERVIEW:
                    _onOverviewHotkey?.Invoke();
                    return;
                case HOTKEY_ESCAPE:
                    _onEscHotkey?.Invoke();
                    return;
                case HOTKEY_NAV_LEFT:
                    _onNavigate?.Invoke(NavDirection.Left);
                    return;
                case HOTKEY_NAV_RIGHT:
                    _onNavigate?.Invoke(NavDirection.Right);
                    return;
                case HOTKEY_NAV_UP:
                    _onNavigate?.Invoke(NavDirection.Up);
                    return;
                case HOTKEY_NAV_DOWN:
                    _onNavigate?.Invoke(NavDirection.Down);
                    return;
                case HOTKEY_ARRANGE_GRID:
                    _onArrangeGrid?.Invoke();
                    return;
                case HOTKEY_CLOSE_F15:
                    _onCloseWindowHotkey?.Invoke();
                    return;
                case HOTKEY_FIT:
                    _onFitWindowHotkey?.Invoke();
                    return;
                case HOTKEY_TOGGLE_CURSOR_PAN:
                    _onToggleCursorPan?.Invoke();
                    return;
                case HOTKEY_PORTAL:
                    _onPortalHotkey?.Invoke();
                    return;
                case HOTKEY_PEEK:
                    _onPeekHotkey?.Invoke();
                    return;
                case HOTKEY_TAB_CYCLE:
                    _onTabCycleHotkey?.Invoke();
                    return;
                case HOTKEY_INPUT_PAUSE:
                    _onInputPauseHotkey?.Invoke();
                    return;
                case HOTKEY_SHADE:
                    _onShadeHotkey?.Invoke();
                    return;
                case HOTKEY_NUDGE_LEFT:
                    _onNudge?.Invoke(NavDirection.Left);
                    return;
                case HOTKEY_NUDGE_RIGHT:
                    _onNudge?.Invoke(NavDirection.Right);
                    return;
                case HOTKEY_NUDGE_UP:
                    _onNudge?.Invoke(NavDirection.Up);
                    return;
                case HOTKEY_NUDGE_DOWN:
                    _onNudge?.Invoke(NavDirection.Down);
                    return;
                case HOTKEY_HOME:
                    _onHome?.Invoke();
                    return;
                case HOTKEY_MRU_SWITCHER:
                    _onMruSwitcher?.Invoke();
                    return;
                case HOTKEY_SNAP_STOP_LEFT:
                    _onSnapStop?.Invoke(NavDirection.Left);
                    return;
                case HOTKEY_SNAP_STOP_RIGHT:
                    _onSnapStop?.Invoke(NavDirection.Right);
                    return;
                case HOTKEY_SNAP_STOP_UP:
                    _onSnapStop?.Invoke(NavDirection.Up);
                    return;
                case HOTKEY_SNAP_STOP_DOWN:
                    _onSnapStop?.Invoke(NavDirection.Down);
                    return;
                case >= HOTKEY_BOOKMARK_JUMP and <= HOTKEY_BOOKMARK_JUMP + WorkingSpaces.SlotCount - 1:
                    _onBookmarkJump?.Invoke(m.WParam.ToInt32() - HOTKEY_BOOKMARK_JUMP + 1);
                    return;
                case >= HOTKEY_BOOKMARK_SAVE and <= HOTKEY_BOOKMARK_SAVE + WorkingSpaces.SlotCount - 1:
                    _onBookmarkSave?.Invoke(m.WParam.ToInt32() - HOTKEY_BOOKMARK_SAVE + 1);
                    return;
                case >= HOTKEY_WS_TELEPORT and <= HOTKEY_WS_TELEPORT + WorkingSpaces.SlotCount - 1:
                    _onWorkspaceTeleport?.Invoke(m.WParam.ToInt32() - HOTKEY_WS_TELEPORT + 1);
                    return;
                case >= HOTKEY_WS_MOVE and <= HOTKEY_WS_MOVE + WorkingSpaces.SlotCount - 1:
                    _onWorkspaceMoveWindow?.Invoke(m.WParam.ToInt32() - HOTKEY_WS_MOVE + 1);
                    return;
                case >= HOTKEY_WS_SAVE and <= HOTKEY_WS_SAVE + WorkingSpaces.SlotCount - 1:
                    _onWorkspaceReassign?.Invoke(m.WParam.ToInt32() - HOTKEY_WS_SAVE + 1);
                    return;
            }
        }

        base.WndProc(ref m);
    }

    public void Dispose()
    {
        if (_searchRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SEARCH);
        if (_overviewRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_OVERVIEW);
        if (_escRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_ESCAPE);
        if (_closeRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_CLOSE_F15);
        if (_fitRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_FIT);
        if (_cursorPanRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_TOGGLE_CURSOR_PAN);
        if (_portalRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_PORTAL);
        if (_peekRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_PEEK);
        if (_tabCycleRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_TAB_CYCLE);
        if (_inputPauseRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_INPUT_PAUSE);
        if (_nudgeRegistered)
            RegisterNudgeHandlers(null);
        RegisterBookmarkHandlers(null, null, null);
        RegisterMruSwitcherHandler(null);
        RegisterSnapStopHandler(null);
        if (_navRegistered)
            RegisterNavigationHandlers(null, null);
        if (_wsRegistered)
            RegisterWorkspaceHandlers(null, null, null);
        DestroyHandle();

    }
}
