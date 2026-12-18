using System;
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

    // Working spaces, three families of five (slots 1-5), ids contiguous:
    // Shift+Alt+1-5 teleport the camera, Ctrl+Alt+1-5 moves the focused
    // window, Shift+Ctrl+Alt+1-5 reassigns the zone to the current view.
    private const int HOTKEY_WS_TELEPORT = 9;
    private const int HOTKEY_WS_MOVE = 14;
    private const int HOTKEY_WS_SAVE = 19;
    private const int HOTKEY_CLOSE_F15 = 20;

    // Alt+M FitWindow. Id 24: the working-space families occupy 9-23.
    private const int HOTKEY_FIT = 24;

    // Ctrl+Alt+F pseudo-fullscreen (id 25) and Shift+Ctrl+Alt+Arrow nudge
    // (ids 26-29). Ctrl+Alt rather than Alt+F for pseudo-fullscreen because
    // Alt+F is the File-menu mnemonic in most Windows apps and a global
    // registration would steal it everywhere; Shift+Ctrl+Alt+Arrow for nudge
    // because Ctrl+Alt+Arrow already belongs to window navigation.
    private const int HOTKEY_PSEUDO_FULLSCREEN = 25;
    private const int HOTKEY_NUDGE_LEFT = 26;
    private const int HOTKEY_NUDGE_RIGHT = 27;
    private const int HOTKEY_NUDGE_UP = 28;
    private const int HOTKEY_NUDGE_DOWN = 29;
    private const int HOTKEY_BOOKMARK_JUMP = 30;
    private const int HOTKEY_BOOKMARK_SAVE = 39;
    private const int HOTKEY_HOME_TOGGLE = 48;
    private const int HOTKEY_SPATIAL_LEFT = 49;
    private const int HOTKEY_SPATIAL_RIGHT = 50;
    private const int HOTKEY_SPATIAL_UP = 51;
    private const int HOTKEY_SPATIAL_DOWN = 52;
    private const int HOTKEY_MRU_SWITCHER = 53;

    private const uint VK_D1 = 0x31;
    private const uint VK_F15 = 0x7E;

    private const uint VK_S = 0x53;
    private const uint VK_Q = 0x51;
    private const uint VK_M = 0x4D;
    private const uint VK_F = 0x46;
    private const uint VK_ESCAPE = 0x1B;
    private const uint VK_LEFT = 0x25;
    private const uint VK_UP = 0x26;
    private const uint VK_RIGHT = 0x27;
    private const uint VK_DOWN = 0x28;
    private const uint VK_G = 0x47;
    private const uint VK_A = 0x41;
    private const uint VK_F1 = 0x70;
    private const uint VK_W = 0x57;
    private const uint VK_D = 0x44;
    private const uint VK_SPACE = 0x20;


    private Action? _onSearchHotkey;
    private Action? _onOverviewHotkey;
    private Action? _onEscHotkey;
    private bool _escRegistered;
    private Action<NavDirection>? _onNavigate;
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

    private Action? _onPseudoFullscreen;
    private bool _pfsRegistered;

    private Action<NavDirection>? _onNudge;
    private bool _nudgeRegistered;

    private Action<int>? _onBookmarkJump;
    private Action<int>? _onBookmarkSave;
    private Action? _onHomeToggle;
    private bool _bookmarkRegistered;
    private Action<NavDirection>? _onSpatialNavigate;
    private bool _spatialNavigationRegistered;
    private Action? _onMruSwitcher;
    private bool _mruSwitcherRegistered;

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
    /// Point the Ctrl+Alt+F pseudo-fullscreen hotkey at the given callback.
    /// A null callback releases it. Ctrl+Alt rather than Alt+F because Alt+F
    /// is the File-menu mnemonic in most Windows apps.
    /// </summary>
    public void RegisterPseudoFullscreenHandler(Action? onPseudoFullscreen)
    {
        _onPseudoFullscreen = onPseudoFullscreen;
        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _pfsRegistered = ApplyHotkey(_pfsRegistered, onPseudoFullscreen != null, HOTKEY_PSEUDO_FULLSCREEN, modifiers, VK_F);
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
    /// Register the canvas navigation hotkeys: Ctrl+Alt+Arrow to step between
    /// windows, Ctrl+Alt+G to arrange the grid.
    ///
    /// Ctrl+Alt rather than the more obvious Win+Arrow because the shell owns
    /// Win+Arrow for Snap and RegisterHotKey fails with
    /// ERROR_HOTKEY_ALREADY_REGISTERED for it. The only way to take those keys
    /// is a low-level keyboard hook that swallows them before the shell, which
    /// would break Snap system-wide and put every keystroke through our UI
    /// thread - not worth it for a binding.
    /// </summary>
    public void RegisterNavigationHandlers(Action<NavDirection>? onNavigate, Action? onArrangeGrid)
    {
        _onNavigate = onNavigate;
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
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_ARRANGE_GRID);
            _navRegistered = false;
            return;
        }

        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NAV_LEFT, modifiers, VK_LEFT);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NAV_RIGHT, modifiers, VK_RIGHT);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NAV_UP, modifiers, VK_UP);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_NAV_DOWN, modifiers, VK_DOWN);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_ARRANGE_GRID, modifiers, VK_G);
        _navRegistered = true;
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

        for (int slot = 1; slot <= WorkingSpaces.SlotCount; slot++)
        {
            uint vk = VK_D1 + (uint)(slot - 1);
            PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_WS_TELEPORT + slot - 1, teleportMods, vk);
            PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_WS_MOVE + slot - 1, moveMods, vk);
            PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_WS_SAVE + slot - 1, saveMods, vk);
        }
        _wsRegistered = true;
    }

    /// <summary>
    /// Alt+1-9 jumps to bookmark slots, Alt+Shift+F1-F9 saves them, and Alt+A
    /// toggles Home. F-keys keep saves separate from Shift+Alt+1-5 workspaces.
    /// </summary>
    public void RegisterBookmarkHandlers(Action<int>? onJump, Action<int>? onSave, Action? onHome)
    {
        _onBookmarkJump = onJump;
        _onBookmarkSave = onSave;
        _onHomeToggle = onHome;
        bool wanted = onJump != null || onSave != null || onHome != null;
        if (wanted == _bookmarkRegistered) return;

        if (!wanted)
        {
            for (int slot = 0; slot < 9; slot++)
            {
                PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_BOOKMARK_JUMP + slot);
                PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_BOOKMARK_SAVE + slot);
            }
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_HOME_TOGGLE);
            _bookmarkRegistered = false;
            return;
        }

        const HOT_KEY_MODIFIERS jumpMods = HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        const HOT_KEY_MODIFIERS saveMods =
            HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_SHIFT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        for (int slot = 0; slot < 9; slot++)
        {
            PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_BOOKMARK_JUMP + slot, jumpMods, VK_D1 + (uint)slot);
            PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_BOOKMARK_SAVE + slot, saveMods, VK_F1 + (uint)slot);
        }
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_HOME_TOGGLE, jumpMods, VK_A);
        _bookmarkRegistered = true;
    }

    /// <summary>
    /// Register Ctrl+Alt+Shift+W/A/S/D for cone search. These avoid the
    /// existing Ctrl+Alt+Arrow navigation and Shift+Ctrl+Alt+Arrow nudge keys.
    /// </summary>
    public void RegisterSpatialNavigationHandler(Action<NavDirection>? onNavigate)
    {
        _onSpatialNavigate = onNavigate;
        bool wanted = onNavigate != null;
        if (wanted == _spatialNavigationRegistered) return;

        if (!wanted)
        {
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SPATIAL_LEFT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SPATIAL_RIGHT);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SPATIAL_UP);
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_SPATIAL_DOWN);
            _spatialNavigationRegistered = false;
            return;
        }

        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT |
            HOT_KEY_MODIFIERS.MOD_SHIFT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_SPATIAL_LEFT, modifiers, VK_A);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_SPATIAL_RIGHT, modifiers, VK_D);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_SPATIAL_UP, modifiers, VK_W);
        PInvoke.RegisterHotKey((HWND)Handle, HOTKEY_SPATIAL_DOWN, modifiers, VK_S);
        _spatialNavigationRegistered = true;
    }

    /// <summary>
    /// Register Ctrl+Alt+Space for the opt-in MRU switcher. Alt+Tab remains
    /// owned by Windows and is never registered or swallowed here.
    /// </summary>
    public void RegisterMruSwitcherHandler(Action? onStart)
    {
        _onMruSwitcher = onStart;
        bool wanted = onStart != null;
        if (wanted == _mruSwitcherRegistered) return;

        if (!wanted)
        {
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_MRU_SWITCHER);
            _mruSwitcherRegistered = false;
            return;
        }

        const HOT_KEY_MODIFIERS modifiers =
            HOT_KEY_MODIFIERS.MOD_CONTROL | HOT_KEY_MODIFIERS.MOD_ALT | HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        _mruSwitcherRegistered = PInvoke.RegisterHotKey(
            (HWND)Handle, HOTKEY_MRU_SWITCHER, modifiers, VK_SPACE);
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
                case HOTKEY_PSEUDO_FULLSCREEN:
                    _onPseudoFullscreen?.Invoke();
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
                case HOTKEY_HOME_TOGGLE:
                    _onHomeToggle?.Invoke();
                    return;
                case HOTKEY_SPATIAL_LEFT:
                    _onSpatialNavigate?.Invoke(NavDirection.Left);
                    return;
                case HOTKEY_SPATIAL_RIGHT:
                    _onSpatialNavigate?.Invoke(NavDirection.Right);
                    return;
                case HOTKEY_SPATIAL_UP:
                    _onSpatialNavigate?.Invoke(NavDirection.Up);
                    return;
                case HOTKEY_SPATIAL_DOWN:
                    _onSpatialNavigate?.Invoke(NavDirection.Down);
                    return;
                case HOTKEY_MRU_SWITCHER:
                    _onMruSwitcher?.Invoke();
                    return;
                case >= HOTKEY_BOOKMARK_JUMP and <= HOTKEY_BOOKMARK_JUMP + 8:
                    _onBookmarkJump?.Invoke(m.WParam.ToInt32() - HOTKEY_BOOKMARK_JUMP + 1);
                    return;
                case >= HOTKEY_BOOKMARK_SAVE and <= HOTKEY_BOOKMARK_SAVE + 8:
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
        if (_pfsRegistered)
            PInvoke.UnregisterHotKey((HWND)Handle, HOTKEY_PSEUDO_FULLSCREEN);
        if (_nudgeRegistered)
            RegisterNudgeHandlers(null);
        if (_bookmarkRegistered)
            RegisterBookmarkHandlers(null, null, null);
        if (_spatialNavigationRegistered)
            RegisterSpatialNavigationHandler(null);
        if (_mruSwitcherRegistered)
            RegisterMruSwitcherHandler(null);
        if (_navRegistered)
            RegisterNavigationHandlers(null, null);
        if (_wsRegistered)
            RegisterWorkspaceHandlers(null, null, null);
        DestroyHandle();

    }
}
