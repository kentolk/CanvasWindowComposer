using System;

namespace CanvasDesktop;

/// <summary>
/// Step 9.1 focus-follows-mouse policy. Pure: the service layer
/// (FocusFollowMouseService) feeds it cursor hits, window facts and a tick;
/// it decides when a window may be activated.
/// </summary>
internal static class FocusFollowPolicy
{
    /// <summary>The cursor must dwell on a window this long before it is focused.</summary>
    public const long DwellMs = 100;

    /// <summary>
    /// A window is an activation candidate only while the overview is hidden
    /// (the desktop is visible), the window is not a Fixed widget, and no
    /// rule explicitly passes the mouse through it (PassMouse == true is the
    /// user's "leave this window alone" declaration, same spirit as Fixed).
    /// </summary>
    public static bool Eligible(bool overviewHidden, bool isFixedWidget, bool passMouseRule)
        => overviewHidden && !isFixedWidget && !passMouseRule;
}

/// <summary>
/// Dwell tracker: reports true exactly once when the same candidate window
/// has been under the cursor for at least <see cref="FocusFollowPolicy.DwellMs"/>.
/// A different candidate restarts the dwell; <see cref="Reset"/> (e.g. after
/// a pan/zoom finishes) makes the service recheck from scratch.
/// </summary>
internal sealed class FocusDwellTracker
{
    private IntPtr _candidate;
    private long _startTick;

    public bool Update(IntPtr window, long nowTick, long dwellMs = FocusFollowPolicy.DwellMs)
    {
        if (window == IntPtr.Zero)
        {
            _candidate = IntPtr.Zero;
            return false;
        }

        if (window != _candidate)
        {
            _candidate = window;
            _startTick = nowTick;
            return false;
        }

        return nowTick - _startTick >= dwellMs;
    }

    public void Reset()
    {
        _candidate = IntPtr.Zero;
    }
}