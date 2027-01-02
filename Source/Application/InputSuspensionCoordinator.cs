using System;

namespace CanvasDesktop;

/// <summary>
/// The pause surface <see cref="Win32InputRouter"/> implements: flip the
/// global input interventions on/off and report the current state.
/// </summary>
internal interface IInputPauseTarget
{
    bool InputSuspended { get; }
    void SetInputSuspended(bool suspended);
}

/// <summary>
/// Game-mode input pause (user report: mouse lag / "capture" in games with
/// Easy AntiCheat and occasionally outside them). The app touches every mouse
/// event system-wide through LL hooks and a high-priority raw-input drain;
/// this coordinator releases all of it so the game (and the anticheat) sees
/// a clean input chain.
///
/// Two independent halves, effective pause = manual || auto:
/// - auto, two triggers, either pauses:
///   - a <see cref="FullscreenDetector"/> candidate in the foreground for a
///     consecutive-tick streak (the bg timer, ~1s) pauses; any non-candidate
///     tick resumes at once. The streak stops launch-time flapping.
///   - an <see cref="EasyAntiCheatDetector"/> hit pauses on the very first
///     tick (a process does not flicker); resumes when it is gone. Per user
///     directive the helper alone triggers, game or no game.
/// - manual: Ctrl+Alt+I / tray toggle, for lag outside games.
///
/// Driven by TrayApp's existing 500ms bg tick — no timer of its own.
/// </summary>
internal sealed class InputSuspensionCoordinator
{
    private const int SuspendStreakTicks = 2;

    private readonly IInputPauseTarget _target;
    private readonly FullscreenDetector _detector;
    private readonly Func<bool> _autoEnabled;
    private readonly Func<IntPtr> _getForeground;
    private readonly EasyAntiCheatDetector? _anticheat;
    private readonly Action<string>? _log;

    private bool _manualPause;
    private bool _autoPause;
    private bool _autoPauseByEac;
    private int _candidateStreak;

    public event Action<bool>? EffectiveChanged;

    public InputSuspensionCoordinator(
        IInputPauseTarget target,
        FullscreenDetector detector,
        Func<bool> autoEnabled,
        Func<IntPtr>? getForeground = null,
        EasyAntiCheatDetector? anticheat = null,
        Action<string>? log = null)
    {
        _target = target;
        _detector = detector;
        _autoEnabled = autoEnabled;
        _getForeground = getForeground ?? (() => PInvoke.GetForegroundWindow());
        _anticheat = anticheat;
        _log = log;
    }

    public bool ManualPause => _manualPause;
    public bool AutoPause => _autoPause;

    /// <summary>One background-tick evaluation of the auto half.</summary>
    public void Tick()
    {
        if (!_autoEnabled())
        {
            if (_autoPause)
            {
                _autoPause = false;
                _candidateStreak = 0;
                Apply();
            }
            return;
        }

        bool candidate = _detector.IsFullscreenCandidate(_getForeground());
        _candidateStreak = candidate ? _candidateStreak + 1 : 0;

        bool fullscreen = candidate && _candidateStreak >= SuspendStreakTicks;
        bool eac = _anticheat?.IsRunning() == true;
        bool wantAuto = fullscreen || eac;
        if (wantAuto == _autoPause) return;
        _autoPause = wantAuto;
        _log?.Invoke(wantAuto
            ? (eac
                ? "input-suspend: EasyAntiCheat process detected — input hooks released"
                : $"input-suspend: fullscreen foreground detected ({_detector.Describe(_getForeground())}) — input hooks released")
            : (_autoPauseByEac
                ? "input-suspend: EasyAntiCheat gone — input hooks restored"
                : "input-suspend: fullscreen foreground gone — input hooks restored"));
        _autoPauseByEac = eac;
        Apply();
    }

    /// <summary>Ctrl+Alt+I / tray: flip the manual half.</summary>
    public void ToggleManual()
    {
        _manualPause = !_manualPause;
        _log?.Invoke(_manualPause
            ? "input-suspend: manual pause on (Ctrl+Alt+I)"
            : "input-suspend: manual pause off (Ctrl+Alt+I)");
        Apply();
    }

    private void Apply()
    {
        bool effective = _manualPause || _autoPause;
        if (effective == _target.InputSuspended) return;
        _target.SetInputSuspended(effective);
        EffectiveChanged?.Invoke(effective);
    }
}