using System;
using System.Collections.Generic;

namespace CanvasDesktop.Tests;

internal sealed class FakeInputRouter : IInputRouter
{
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

    public int EnableEscHotkeyCalls;
    public int DisableEscHotkeyCalls;
    public bool EscHotkeyEnabled;

    public void EnableEscHotkey()
    {
        EnableEscHotkeyCalls++;
        EscHotkeyEnabled = true;
    }

    public void DisableEscHotkey()
    {
        DisableEscHotkeyCalls++;
        EscHotkeyEnabled = false;
    }

    public void RaiseEscPressed()
    {
        EscPressed?.Invoke();
    }
    public event Action<IntPtr>? WindowMinimized;
    public event Action<IntPtr>? WindowDestroyed;
    public event Action<IntPtr>? WindowShown;
    public event Action<IntPtr>? WindowRestored;
    public event Action<IntPtr>? WindowFocused;
    public event Action<IntPtr>? WindowMoved;
    public event Action? AltTabStarted;
    public event Action? AltTabEnded;

    public bool Enabled { get; set; } = true;

    public List<IntPtr> ExtraPanSurfaces = new();
    public int SetExtraCalls;
    public int ClearExtraCalls;

    // Drainable input
    public int PendingPanDx;
    public int PendingPanDy;
    public bool PendingDragEnded;
    public bool PendingZoom;

    public void SetExtraPanSurfaces(IEnumerable<IntPtr> handles)
    {
        ExtraPanSurfaces = new List<IntPtr>(handles);
        SetExtraCalls++;
    }

    public void ClearExtraPanSurfaces()
    {
        ExtraPanSurfaces.Clear();
        ClearExtraCalls++;
    }

    public int EnableMiddleButtonBlockCalls;
    public int DisableMiddleButtonBlockCalls;
    public bool MiddleButtonBlockEnabled;

    public int ReloadWindowRulesCalls;

    public void ReloadWindowRules()
    {
        ReloadWindowRulesCalls++;
    }

    // ==================== Alt+LMB / Alt+RMB window gestures ====================

    public Func<int, int, bool>? AltLeftDownFilter { get; set; }
    public Func<int, int, bool>? AltRightDownFilter { get; set; }

    public event Action<int, int>? WindowGestureMoved;
    public event Action? WindowGestureEnded;

    public void RaiseWindowGestureMoved(int x, int y)
    {
        WindowGestureMoved?.Invoke(x, y);
    }

    public void RaiseWindowGestureEnded()
    {
        WindowGestureEnded?.Invoke();
    }

    public event Action<int, int>? MinimapLeftPressed;
    public event Action<int, int>? MinimapSettingsRequested;
    public event Action<int, int>? MinimapDragMoved;
    public event Action? MinimapDragEnded;
    public event Action<bool>? CtrlAltHoldChanged;

    public Func<int, int, bool>? MinimapHitTest { get; set; }

    public void RaiseCtrlAltHoldChanged(bool held)
    {
        CtrlAltHoldChanged?.Invoke(held);
    }

    public void RaiseMinimapLeftPressed(int x, int y)
    {
        MinimapLeftPressed?.Invoke(x, y);
    }

    public void RaiseMinimapSettingsRequested(int x, int y)
    {
        MinimapSettingsRequested?.Invoke(x, y);
    }

    public void RaiseMinimapDragMoved(int x, int y)
    {
        MinimapDragMoved?.Invoke(x, y);
    }

    public void RaiseMinimapDragEnded()
    {
        MinimapDragEnded?.Invoke();
    }

    public void EnableMiddleButtonBlock()
    {
        EnableMiddleButtonBlockCalls++;
        MiddleButtonBlockEnabled = true;
    }

    public void DisableMiddleButtonBlock()
    {
        DisableMiddleButtonBlockCalls++;
        MiddleButtonBlockEnabled = false;
    }

    public bool TryDrainPanDelta(out int dx, out int dy)
    {
        dx = PendingPanDx;
        dy = PendingPanDy;
        bool any = dx != 0 || dy != 0;
        PendingPanDx = 0;
        PendingPanDy = 0;
        return any;
    }

    public bool TryDrainDragEnded()
    {
        bool was = PendingDragEnded;
        PendingDragEnded = false;
        return was;
    }

    public bool TryDrainZoom()
    {
        bool was = PendingZoom;
        PendingZoom = false;
        return was;
    }

    // ==================== Test helpers ====================

    public void RaiseInputAvailable()
    {
        InputAvailable?.Invoke();
    }

    public void RaiseDragStarted()
    {
        DragStarted?.Invoke();
    }

    public void RaiseButtonDown()
    {
        ButtonDown?.Invoke();
    }

    public void RaiseCenterRequested(int screenX, int screenY)
    {
        CenterRequested?.Invoke(screenX, screenY);
    }


    public void RaiseSearchHotkey()
    {
        SearchHotkey?.Invoke();
    }

    public void RaiseNavigateHotkey(NavDirection direction)
    {
        NavigateHotkey?.Invoke(direction);
    }

    public void RaiseNavigateToWindowHotkey(NavDirection direction)
    {
        NavigateToWindowHotkey?.Invoke(direction);
    }

    public void RaiseArrangeGridHotkey()
    {
        ArrangeGridHotkey?.Invoke();
    }

    public void RaiseFitWindowHotkey()
    {
        FitWindowHotkey?.Invoke();
    }

    public void RaiseFillFreeSpaceRequested(int screenX, int screenY)
    {
        FillFreeSpaceRequested?.Invoke(screenX, screenY);
    }

    public void RaiseToggleCursorPanHotkey()
    {
        ToggleCursorPanHotkey?.Invoke();
    }

    public void RaiseNudgeRequested(NavDirection direction)
    {
        NudgeRequested?.Invoke(direction);
    }

    public void RaisePortalHotkey()
    {
        PortalHotkey?.Invoke();
    }

    public void RaisePeekHotkey()
    {
        PeekHotkey?.Invoke();
    }

    public void RaiseTabCycleHotkey()
    {
        TabCycleHotkey?.Invoke();
    }

    public void RaiseWorkspaceTeleport(int slot)
    {
        WorkspaceTeleport?.Invoke(slot);
    }

    public void RaiseWorkspaceMoveWindow(int slot)
    {
        WorkspaceMoveWindow?.Invoke(slot);
    }

    public void RaiseWorkspaceReassign(int slot)
    {
        WorkspaceReassign?.Invoke(slot);
    }

    public void RaiseBookmarkJump(int slot) => BookmarkJump?.Invoke(slot);
    public void RaiseBookmarkSave(int slot) => BookmarkSave?.Invoke(slot);
    public void RaiseHomeToggle() => HomeToggle?.Invoke();
    public void RaiseMruSwitcherHotkey() => MruSwitcherHotkey?.Invoke();
    public void RaiseSnapStopRequested(NavDirection direction) => SnapStopRequested?.Invoke(direction);

    public void RaiseOverviewHotkey()

    {
        OverviewHotkey?.Invoke();
    }

    public void RaiseCloseWindowHotkey()
    {
        CloseWindowHotkey?.Invoke();
    }

    public void RaiseWindowMinimized(IntPtr h)
    {
        WindowMinimized?.Invoke(h);
    }

    public void RaiseWindowDestroyed(IntPtr h)
    {
        WindowDestroyed?.Invoke(h);
    }

    public void RaiseWindowShown(IntPtr h)
    {
        WindowShown?.Invoke(h);
    }

    public void RaiseWindowRestored(IntPtr h)
    {
        WindowRestored?.Invoke(h);
    }

    public void RaiseWindowFocused(IntPtr h)
    {
        WindowFocused?.Invoke(h);
    }

    public void RaiseWindowMoved(IntPtr h)
    {
        WindowMoved?.Invoke(h);
    }

    public void RaiseAltTabStarted()
    {
        AltTabStarted?.Invoke();
    }

    public void RaiseAltTabEnded()
    {
        AltTabEnded?.Invoke();
    }

    /// <summary>Convenience: queue a pan delta and fire InputAvailable.</summary>
    public void QueuePanAndRaise(int dx, int dy)
    {
        PendingPanDx += dx;
        PendingPanDy += dy;
        InputAvailable?.Invoke();
    }
}
