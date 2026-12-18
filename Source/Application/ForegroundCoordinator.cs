using System;

namespace CanvasDesktop;

/// <summary>
/// Foreground-suppression policy: ignore <see cref="IInputRouter.WindowFocused"/>
/// events that fire shortly after a tracked window vanishes (minimize/destroy)
/// or an overview overlay closes, so the camera doesn't recenter on transient
/// focus blips. When a focused window is genuinely off-screen, recenter the
/// canvas on it.
/// </summary>
internal sealed class ForegroundCoordinator : IDisposable
{
    private const long ForegroundSuppressionMs = 500;

    private readonly Canvas _canvas;
    private readonly IOverviewController _overview;
    private readonly IInputRouter _input;
    private readonly IClock _clock;
    private readonly IScreens _screens;
    private readonly IAppConfig _config;

    private long _lastWindowLostTick;
    private long _lastOverlayClosedTick;

    /// <summary>
    /// The last window the system handed the foreground to, tracked or not.
    ///
    /// Suppression exists for exactly one situation: the window that *had* the
    /// foreground vanishes and Windows reassigns focus to whatever is next in
    /// line. A background window leaving reassigns nothing, so stamping for it
    /// only blocks the next legitimate recentre.
    /// </summary>
    private IntPtr _lastFocusedHWnd;
    private IntPtr _lastTrackedFocusedHWnd;

    public bool ClusterAwareFocus { get; set; }
    public Func<IntPtr, IntPtr, bool>? IsSameCluster { get; set; }

    public ForegroundCoordinator(
        Canvas canvas,
        IOverviewController overview,
        IInputRouter input,
        IClock clock,
        IScreens screens,
        IAppConfig config,
        Func<IntPtr>? getForeground = null)
    {
        _canvas = canvas;
        _overview = overview;
        _input = input;
        _clock = clock;
        _screens = screens;
        _config = config;
        _lastFocusedHWnd = getForeground?.Invoke() ?? IntPtr.Zero;
        _lastTrackedFocusedHWnd = _lastFocusedHWnd;

        overview.BeforeModeChanged += OnOverviewModeChanged;

        // Not input.WindowDestroyed: EVENT_OBJECT_DESTROY fires for every
        // top-level window on the system, and hovering the taskbar destroys
        // tooltips and the thumbnail flyout continuously. Each one refreshed the
        // suppression stamp, so clicking a taskbar thumbnail activated the
        // window but never recentred on it. Canvas.WindowRemoved fires only for
        // windows we actually tracked.
        canvas.WindowRemoved += OnTrackedWindowRemoved;
        input.WindowFocused   += OnWindowFocused;
        input.WindowMinimized += OnWindowMinimized;
        input.WindowRestored  += OnWindowRestored;
    }

    public void Dispose()
    {
        _overview.BeforeModeChanged -= OnOverviewModeChanged;
        _canvas.WindowRemoved -= OnTrackedWindowRemoved;
        _input.WindowFocused -= OnWindowFocused;
        _input.WindowMinimized -= OnWindowMinimized;
        _input.WindowRestored -= OnWindowRestored;
    }

    private void OnOverviewModeChanged(OverviewMode from, OverviewMode to)
    {
        if (to == OverviewMode.Hidden)
            _lastOverlayClosedTick = _clock.TickCount64;
    }

    private void OnWindowMinimized(IntPtr hWnd)
    {
        // Same reasoning: only a window we manage vanishing is worth suppressing
        // a camera move for.
        if (!_canvas.HasWindow(hWnd)) return;
        if (WasHoldingFocus(hWnd))
            _lastWindowLostTick = _clock.TickCount64;
        if (_lastTrackedFocusedHWnd == hWnd)
            _lastTrackedFocusedHWnd = IntPtr.Zero;
    }

    private void OnTrackedWindowRemoved(IntPtr hWnd)
    {
        if (WasHoldingFocus(hWnd))
            _lastWindowLostTick = _clock.TickCount64;
        if (_lastTrackedFocusedHWnd == hWnd)
            _lastTrackedFocusedHWnd = IntPtr.Zero;
    }

    /// <summary>
    /// Whether <paramref name="hWnd"/> is the window the foreground is being
    /// taken from — the only case where the focus event that follows is a
    /// consequence of the vanish rather than something the user asked for.
    ///
    /// Without this, *any* tracked window leaving armed a 500ms blackout on
    /// recentring, and plenty of them leave without the user doing anything:
    /// <see cref="WindowManager.RemoveStale"/> drops windows on a 500ms tick,
    /// and the Win11 shell churns short-lived top-level windows that discovery
    /// can pick up. A taskbar-icon click landing inside a blackout it had
    /// nothing to do with is exactly the "it came to the front and lit up on the
    /// minimap, but the camera never moved" case.
    /// </summary>
    private bool WasHoldingFocus(IntPtr hWnd)
    {
        return hWnd == _lastFocusedHWnd;
    }

    private void OnWindowRestored(IntPtr hWnd)
    {
        if (!_canvas.HasWindow(hWnd)) return;
        if (_lastTrackedFocusedHWnd == hWnd)
            _lastTrackedFocusedHWnd = IntPtr.Zero;

        // Restoring is the user explicitly asking for this window, not the kind
        // of transient focus blip the suppression window exists to absorb. Clear
        // the stamp so the focus event that follows a restore can recentre —
        // otherwise a taskbar-icon minimise/restore round trip lands inside the
        // suppression window and the window comes back still off-screen.
        _lastWindowLostTick = _clock.TickCount64 - ForegroundSuppressionMs;
    }

    private void OnWindowFocused(IntPtr hwnd)
    {
        // Keep the actual system foreground for vanish suppression, including
        // untracked shell surfaces, but only treat a new tracked HWND as a focus
        // transition. Win+Space and similar shell flyouts can report the same
        // app foreground again when they close; that is not a user focus change.
        IntPtr previousTrackedFocusedHWnd = _lastTrackedFocusedHWnd;
        _lastFocusedHWnd = hwnd;

        if (!_canvas.HasWindow(hwnd))
            return;

        _lastTrackedFocusedHWnd = hwnd;
        if (previousTrackedFocusedHWnd == hwnd)
            return;

        // Read per-event, not cached, so toggling it in the tray or editing
        // config.ini takes effect on the very next focus change.
        if (!_config.FollowFocusedWindows)
            return;

        if (_overview.CurrentMode != OverviewMode.Hidden)
            return;

        long now = _clock.TickCount64;
        if (now - _lastWindowLostTick    < ForegroundSuppressionMs ||
            now - _lastOverlayClosedTick < ForegroundSuppressionMs)
            return;

        if (_canvas.HasWindow(hwnd))
        {
            var world = _canvas.Windows[hwnd];
            if (world.PinnedToScreen)
                return;

            var r = _canvas.WorldToScreen(world);
            bool sameCluster = ClusterAwareFocus &&
                previousTrackedFocusedHWnd != IntPtr.Zero &&
                IsSameCluster?.Invoke(previousTrackedFocusedHWnd, hwnd) == true;
            bool moved = false;
            if (ClusterAwareFocus)
            {
                if (sameCluster)
                    moved = CanvasNavigation.ScrollIntoViewMinimal(_canvas, _screens, world);
                else
                {
                    CanvasNavigation.CenterOnWindow(_canvas, _screens, world);
                    moved = true;
                }
            }
            else if (ShouldBringIntoView(r))
            {
                CanvasNavigation.CenterOnWindow(_canvas, _screens, world);
                moved = true;
            }

            if (moved) _canvas.Commit();
        }
    }

    /// <summary>
    /// Whether the camera should travel to a window that has just taken focus.
    ///
    /// True only when the window has no pixels on any monitor — the user focused
    /// something they cannot see at all, from the taskbar or Alt-Tab, and without
    /// this it would hold focus while they had no idea where it went.
    ///
    /// Anything with even a sliver on screen is left alone. Squaring up a window
    /// that fills most of the view but hangs off an edge used to happen here too,
    /// and it fired too rarely to be predictable; it is now the explicit
    /// Ctrl+Alt+middle-click gesture in <see cref="CanvasNavigator"/>, where the
    /// user asks for it by name.
    /// </summary>
    private bool ShouldBringIntoView(WindowRect r)
    {
        if (r.W <= 0 || r.H <= 0) return false;
        return CanvasNavigation.ScreenCoverage(r, _screens) <= 0;
    }
}
