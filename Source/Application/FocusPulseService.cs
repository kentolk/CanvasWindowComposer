using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Soft focus pulse (step 19): while <see cref="IAppConfig.EnableFocusPulse"/>
/// is on, a gentle 2px frame fades in and out around every newly focused
/// tracked window. Minimized, pinned and fullscreen (game/video) windows are
/// skipped, and the animator's per-window cooldown keeps a fast Alt+Tab or
/// FocusFollowsMouse switch from strobing. The overlay is click-through and
/// never touches the target window's styles; the step-23 pause-effects /
/// resume-effects actions reach it through <see cref="SetPaused"/>.
/// </summary>
internal sealed class FocusPulseService : IDisposable
{
    private const int FrameIntervalMs = 16;

    private readonly Canvas _canvas;
    private readonly IWindowApi _api;
    private readonly IScreens _screens;
    private readonly IAppConfig _config;
    private readonly IInputRouter _input;
    private readonly IClock _clock;
    private readonly Action<double, Rectangle>? _render;
    private readonly Action? _hide;
    private readonly System.Windows.Forms.Timer _timer;
    private FocusPulseAnimator _animator;
    private FocusPulseOverlay? _overlay;
    private bool _disposed;
    private bool _paused;
    // Language-switch round trip (Win+Space): an untracked shell flyout takes
    // focus and hands it straight back to the same tracked window. Remember
    // both sides so no pulse fires on the return leg — the user focused
    // nothing, Windows just closed the flyout (user report: switching
    // language "highlights the window as if it were selected").
    private IntPtr _preFlyoutHWnd;
    private bool _inFlyoutGap;

    public FocusPulseService(
        Canvas canvas,
        IWindowApi api,
        IScreens screens,
        IAppConfig config,
        IInputRouter input,
        IClock? clock = null,
        Action<double, Rectangle>? render = null,
        Action? hide = null)
    {
        _canvas = canvas;
        _api = api;
        _screens = screens;
        _config = config;
        _input = input;
        _clock = clock ?? SystemClock.Instance;
        _render = render;
        _hide = hide;
        _animator = CreateAnimator();

        _timer = new System.Windows.Forms.Timer { Interval = FrameIntervalMs };
        _timer.Tick += OnFrameTick;
        _input.WindowFocused += OnWindowFocused;
        _config.Changed += OnConfigChanged;
    }

    /// <summary>True while a pulse is mid-flight.</summary>
    public bool IsPulseActive => _animator.IsActive;

    /// <summary>True while the step-23 effects pause holds new pulses off.</summary>
    public bool IsPaused => _paused;

    /// <summary>
    /// The step-23 pause-effects / resume-effects hook: while paused, new
    /// pulses are ignored and an in-flight one is cancelled and hidden.
    /// </summary>
    public void SetPaused(bool paused)
    {
        if (_disposed || _paused == paused) return;
        _paused = paused;
        if (paused)
        {
            _timer.Stop();
            _animator.Cancel();
            HidePulse();
        }
    }

    private void OnWindowFocused(IntPtr hWnd)
    {
        if (_disposed || _paused || !_config.EnableFocusPulse || _config.ReduceMotion) return;
        if (!_canvas.Windows.TryGetValue(hWnd, out var world))
        {
            // Untracked shell surface (Win+Space language flyout, IME popups):
            // focus leaving a tracked window for one of these and returning
            // is a round trip, not a user focus change.
            _inFlyoutGap = true;
            return;
        }

        bool roundTrip = _inFlyoutGap;
        _inFlyoutGap = false;
        if (world.State == WindowState.Minimized) return;
        if (_canvas.IsPinnedToScreen(hWnd)) return;
        if (roundTrip && hWnd == _preFlyoutHWnd) return;

        var (x, y, w, h) = _api.GetWindowRect(hWnd);
        if (w <= 0 || h <= 0) return;
        // A fullscreen game/video covers a whole monitor — no frame there.
        if (AutomationService.CoversAnyMonitor(x, y, w, h, _screens.AllBounds)) return;

        _preFlyoutHWnd = hWnd;
        if (!_animator.Trigger(hWnd, _clock.TickCount64)) return;
        _timer.Start();
        RenderFrame();
    }

    private void OnFrameTick(object? sender, EventArgs e) => RenderFrame();

    /// <summary>Test hook: drives one frame without waiting for the timer.</summary>
    internal void TickOnce() => RenderFrame();

    private void RenderFrame()
    {
        IntPtr hWnd = _animator.CurrentHWnd;
        double alpha = _animator.Tick(_clock.TickCount64);

        if (!_animator.IsActive || !_canvas.Windows.ContainsKey(hWnd))
        {
            // The pulse completed (or its window vanished mid-flight).
            _timer.Stop();
            _animator.Cancel();
            HidePulse();
            return;
        }

        // The native rect is where the window actually is; the canvas
        // projection can lag it (async batch moves, camera animation) or
        // never catch up (maximized windows are exempt from Reconcile,
        // external moves may arrive without a WindowMoved event). Projecting
        // the world rect let the frame land next to the window instead of
        // around it (user report).
        var (x, y, w, h) = _api.GetWindowRect(hWnd);
        var rect = new Rectangle(x, y, w, h);
        if (_render is not null)
        {
            _render(alpha, rect);
        }
        else
        {
            ShowOverlay(alpha, rect);
        }
    }

    private void ShowOverlay(double alpha, Rectangle rect)
    {
        _overlay ??= new FocusPulseOverlay();
        _overlay.PositionAt(rect);
        _overlay.SetFrame(ParsePulseColor(_config.FocusPulseColor), (int)Math.Round(alpha * 255));
        if (!_overlay.Visible) _overlay.Show();
    }

    private void HidePulse()
    {
        if (_hide is not null)
        {
            _hide();
            return;
        }
        if (_overlay is { Visible: true }) _overlay.Hide();
    }

    private void OnConfigChanged()
    {
        if (_disposed) return;
        // A config edit ends any pulse mid-flight; the new parameters apply
        // to the next focus change.
        _animator = CreateAnimator();
        _timer.Stop();
        HidePulse();
    }

    private FocusPulseAnimator CreateAnimator() => new(
        _config.FocusPulseDurationMs,
        FocusPulseAnimator.DefaultFadeInMs,
        _config.FocusPulseMaxAlpha);

    /// <summary>
    /// Parses the configured #RRGGBB color; anything unparseable falls back
    /// to the documented default. Internal so the tests pin the contract.
    /// </summary>
    internal static Color ParsePulseColor(string? raw)
    {
        if (raw is not null)
        {
            string hex = raw.Trim().TrimStart('#');
            if (hex.Length == 6 &&
                hex.All(Uri.IsHexDigit) &&
                int.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out int rgb))
            {
                return Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
            }
        }
        return Color.FromArgb(255, 0x8A, 0xB4, 0xF8);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _input.WindowFocused -= OnWindowFocused;
        _config.Changed -= OnConfigChanged;
        _timer.Stop();
        _timer.Dispose();
        _animator.Cancel();
        _hide?.Invoke();
        _overlay?.Dispose();
    }
}