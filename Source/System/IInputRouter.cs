using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Unified injectable source for everything the orchestrator listens to:
/// low-level mouse hook signals, system hotkeys, and Win32 window-lifecycle
/// events. Production wraps RawMouseInput + MessageWindow + Win32EventRouter
/// trio; tests use <c>FakeInputRouter</c> to drive synthetic input.
/// </summary>
internal interface IInputRouter
{
    /// <summary>
    /// Raised on the UI thread when the hook has accumulated mouse input
    /// that needs draining (pan delta, drag end, or zoom notch).
    /// </summary>
    event Action? InputAvailable;

    bool TryDrainPanDelta(out int dx, out int dy);
    bool TryDrainDragEnded();
    bool TryDrainZoom();

    event Action? DragStarted;
    event Action? ButtonDown;

    /// <summary>
    /// Ctrl+Alt+middle-click at a screen position: centre the canvas on the
    /// window under that point.
    /// </summary>
    event Action<int, int>? CenterRequested;

    event Action? SearchHotkey;
    event Action? OverviewHotkey;

    /// <summary>
    /// F15: close the window targeted by the overview (hovered, else selected).
    /// Registered globally; the consumer scopes it to overview-zoom mode.
    /// </summary>
    event Action? CloseWindowHotkey;

    /// <summary>Ctrl+Alt+Arrow: step the camera by a fixed distance.</summary>
    event Action<NavDirection>? NavigateHotkey;

    /// <summary>Ctrl+Alt+WASD: jump the camera to the neighbour window in that direction.</summary>
    event Action<NavDirection>? NavigateToWindowHotkey;

    /// <summary>Ctrl+Alt+G: lay the canvas out in a grid.</summary>
    event Action? ArrangeGridHotkey;

    /// <summary>Alt+M: fit the front-most tracked window to its monitor.</summary>
    event Action? FitWindowHotkey;

    /// <summary>
    /// Shift+Alt+middle-click at a screen position: stretch or teleport the
    /// window under that point; repeating the action restores its prior rect.
    /// </summary>
    event Action<int, int>? FillFreeSpaceRequested;

    /// <summary>Ctrl+Alt+E: toggle edge pan (cursor-at-screen-edge canvas panning).</summary>
    event Action? ToggleCursorPanHotkey;

    /// <summary>Ctrl+Alt+P: live portal for the window under the cursor (step 18).</summary>
    event Action? PortalHotkey;

    /// <summary>Ctrl+Alt+O: hold-to-peek on the search overlay's selected window (step 16).</summary>
    event Action? PeekHotkey;

    /// <summary>Ctrl+Alt+PageDown: cycle the tab of the focused window's stack (step 13).</summary>
    event Action? TabCycleHotkey;

    /// <summary>Shift+Ctrl+Alt+Arrow: nudge the front-most tracked window.</summary>
    event Action<NavDirection>? NudgeRequested;

    /// <summary>Shift+Alt+1-5: teleport the camera to Working Space slot (1-5).</summary>
    event Action<int>? WorkspaceTeleport;

    /// <summary>Ctrl+Alt+1-5: move the focused window into Working Space slot (1-5).</summary>
    event Action<int>? WorkspaceMoveWindow;

    /// <summary>Shift+Ctrl+Alt+1-5: reassign Working Space slot (1-5) to the current camera position.</summary>
    event Action<int>? WorkspaceReassign;

    event Action<int>? BookmarkJump;
    event Action<int>? BookmarkSave;
    event Action? HomeToggle;
    /// <summary>Ctrl+Alt+Space: begin the optional hold-to-commit MRU cycle.</summary>
    event Action? MruSwitcherHotkey;
    /// <summary>Ctrl+Shift+Arrow: move the front window to its next snap stop.</summary>
    event Action<NavDirection>? SnapStopRequested;

    /// <summary>
    /// Raised when the user presses Esc while the Esc hotkey is enabled.
    /// Esc is registered/unregistered on demand (via <see cref="EnableEscHotkey"/>
    /// / <see cref="DisableEscHotkey"/>) so we don't steal it globally.
    /// </summary>
    event Action? EscPressed;
    void EnableEscHotkey();
    void DisableEscHotkey();

    event Action<IntPtr>? WindowMinimized;
    event Action<IntPtr>? WindowDestroyed;
    event Action<IntPtr>? WindowShown;
    event Action<IntPtr>? WindowRestored;
    event Action<IntPtr>? WindowFocused;
    event Action<IntPtr>? WindowMoved;
    event Action? AltTabStarted;
    event Action? AltTabEnded;

    bool Enabled { get; set; }
    void SetExtraPanSurfaces(IEnumerable<IntPtr> handles);
    void ClearExtraPanSurfaces();

    /// <summary>
    /// Install a system-wide block of middle-mouse-button clicks. Used while
    /// the overview is panning: the overlay is WS_EX_TRANSPARENT, so without
    /// this the MMB click would reach whatever app is under the cursor.
    /// </summary>
    void EnableMiddleButtonBlock();
    void DisableMiddleButtonBlock();

    /// <summary>
    /// Re-read window_rules.json from disk so pass_mouse/pass_keys rules take
    /// effect without restarting the app.
    /// </summary>
    void ReloadWindowRules();

    /// <summary>
    /// Alt+LMB / Alt+RMB gesture filters, set by the gesture coordinator.
    /// Invoked on the UI thread from the WH_MOUSE_LL hook when the button
    /// goes down at a screen position; return true to consume the click (the
    /// hook blocks it), false to pass through to the application.
    /// </summary>
    Func<int, int, bool>? AltLeftDownFilter { get; set; }
    Func<int, int, bool>? AltRightDownFilter { get; set; }

    /// <summary>Cursor moved while an Alt+LMB/Alt+RMB window gesture is active.</summary>
    event Action<int, int>? WindowGestureMoved;

    /// <summary>The gesture button was released.</summary>
    event Action? WindowGestureEnded;

    /// <summary>
    /// Set by the app: true when the cursor is over a minimap that should
    /// receive the Ctrl+Alt+LMB gesture. Over the map the combination drives
    /// the map (drag/toggle); over a window it stays the ordinary Alt window
    /// gesture with Ctrl (single-window drag, Ctrl-drop stack); over neither
    /// it falls back to the visibility toggle.
    /// </summary>
    Func<int, int, bool>? MinimapHitTest { get; set; }

    /// <summary>
    /// Ctrl+Alt+LMB at a screen position. The consumer decides: over an
    /// unpinned minimap this starts a move-the-map drag, anywhere else it
    /// toggles the minimap's visibility.
    /// </summary>
    event Action<int, int>? MinimapLeftPressed;

    /// <summary>Ctrl+Alt+RMB at a screen position: open the minimap settings.</summary>
    event Action<int, int>? MinimapSettingsRequested;

    /// <summary>
    /// Cursor moved while a Ctrl+Alt+LMB minimap drag is active. The consumer
    /// ignores moves when it did not start a drag (the press toggled instead).
    /// </summary>
    event Action<int, int>? MinimapDragMoved;

    /// <summary>The Ctrl+Alt+LMB minimap drag was released.</summary>
    event Action? MinimapDragEnded;

    /// <summary>
    /// Ctrl+Alt hold state: true once both keys are down, false as soon as
    /// either is released. The minimap's interactivity is gated on this.
    /// </summary>
    event Action<bool>? CtrlAltHoldChanged;
}
