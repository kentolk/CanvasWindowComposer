using System;
using System.Collections.Generic;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

/// <summary>
/// Game-mode input pause (FullscreenDetector + InputSuspensionCoordinator):
/// the borderless-fullscreen geometry decision and the manual/auto state
/// machine with its streak hysteresis.
/// </summary>
public class InputSuspensionTests
{
    private const uint OwnPid = 7;
    private const uint OtherPid = 42;
    private static readonly IntPtr GameHwnd = new(0x1234);
    private static readonly (int X, int Y, int W, int H) FullscreenRect = (0, 0, 1920, 1080);

    // ==================== FullscreenDetector ====================

    private static FullscreenDetector MakeDetector(
        (int X, int Y, int W, int H) rect = default,
        uint pid = OtherPid,
        string? className = "GameWindowClass",
        bool canvasTracked = false,
        ScreenRect? primary = null)
    {
        var mon = primary ?? new ScreenRect(0, 0, 1920, 1080);
        return new FullscreenDetector(
            _ => rect,
            _ => pid,
            _ => className,
            _ => canvasTracked,
            () => mon,
            OwnPid);
    }

    [Fact]
    public void WindowCoveringWholeMonitor_IsCandidate()
    {
        var detector = MakeDetector(rect: FullscreenRect);
        Assert.True(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Fact]
    public void BorderlessWindowSlightlyInsideTolerance_IsCandidate()
    {
        var detector = MakeDetector(rect: (2, 2, 1916, 1076));
        Assert.True(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Fact]
    public void WindowFallingShortBeyondTolerance_IsNotCandidate()
    {
        var detector = MakeDetector(rect: (20, 20, 1880, 1040));
        Assert.False(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Fact]
    public void MaximizedWindowStoppingAtWorkingArea_IsNotCandidate()
    {
        // 1920x1080 monitor with a 40px taskbar: a maximized window reaches
        // y=1040 but never the monitor bottom — the borderless game does.
        var detector = MakeDetector(rect: (0, 0, 1920, 1040));
        Assert.False(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Fact]
    public void WindowCoveringASideMonitor_IsNotCandidate()
    {
        // Side monitors carry no taskbar, so any maximized window there covers
        // the monitor whole — pausing on that would kill the canvas pan
        // mid-work. Games run on the primary; Ctrl+Alt+I is the manual path.
        var detector = MakeDetector(rect: (1920, 0, 1920, 1080));
        Assert.False(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Fact]
    public void Describe_IncludesClassAndRect()
    {
        var detector = MakeDetector(rect: FullscreenRect);
        Assert.Equal("class=GameWindowClass rect=0,0 1920x1080", detector.Describe(GameHwnd));
    }

    [Fact]
    public void OwnProcessWindow_IsNotCandidate()
    {
        var detector = MakeDetector(rect: FullscreenRect, pid: OwnPid);
        Assert.False(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Fact]
    public void CanvasTrackedWindow_IsNotCandidate()
    {
        var detector = MakeDetector(rect: FullscreenRect, canvasTracked: true);
        Assert.False(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Theory]
    [InlineData("Shell_TrayWnd")]
    [InlineData("Progman")]
    [InlineData("WorkerW")]
    public void ShellClassWindow_IsNotCandidate(string className)
    {
        // Progman is the desktop window (caption "Program Manager"); it spans
        // every monitor, so a bare-wallpaper click would false-positive it.
        var detector = MakeDetector(rect: FullscreenRect, className: className);
        Assert.False(detector.IsFullscreenCandidate(GameHwnd));
    }

    [Fact]
    public void ZeroWindow_IsNotCandidate()
    {
        var detector = MakeDetector(rect: FullscreenRect);
        Assert.False(detector.IsFullscreenCandidate(IntPtr.Zero));
    }

    [Fact]
    public void DeadRect_IsNotCandidate()
    {
        var detector = MakeDetector(rect: (0, 0, 0, 0));
        Assert.False(detector.IsFullscreenCandidate(GameHwnd));
    }

    // ==================== EasyAntiCheatDetector ====================

    private static EasyAntiCheatDetector MakeEacDetector(params string[] names) =>
        new(() => names);

    [Fact]
    public void EacHelperProcess_Running()
    {
        Assert.True(MakeEacDetector("explorer", "EasyAntiCheat").IsRunning());
    }

    [Fact]
    public void EacSandboxProcess_Running()
    {
        Assert.True(MakeEacDetector("chrome", "EasyAntiCheat_Sandbox").IsRunning());
    }

    [Fact]
    public void EacProcessName_MatchIsCaseInsensitive()
    {
        Assert.True(MakeEacDetector("easyanticheat_eos").IsRunning());
    }

    [Fact]
    public void NoEacProcess_NotRunning()
    {
        Assert.False(MakeEacDetector("explorer", "chrome", "steam").IsRunning());
    }

    [Fact]
    public void NoProcesses_NotRunning()
    {
        Assert.False(MakeEacDetector().IsRunning());
    }

    [Fact]
    public void SimilarButNotEacName_NotRunning()
    {
        Assert.False(MakeEacDetector("EasyCheat", "EasyAnti").IsRunning());
    }

    // ==================== InputSuspensionCoordinator ====================

    private sealed class FakePauseTarget : IInputPauseTarget
    {
        public bool InputSuspended { get; private set; }
        public int SetCalls;

        public void SetInputSuspended(bool suspended)
        {
            InputSuspended = suspended;
            SetCalls++;
        }
    }

    private static InputSuspensionCoordinator MakeCoordinator(
        FakePauseTarget target,
        FullscreenDetector detector,
        Func<bool> autoEnabled) =>
        new(target, detector, autoEnabled, () => GameHwnd);

    private static readonly (int X, int Y, int W, int H) WindowedRect = (100, 100, 800, 600);

    /// <summary>Detector whose window rect flips through a shared cell.</summary>
    private static FullscreenDetector MakeFlippingDetector((int X, int Y, int W, int H)[] state) =>
        new(
            _ => state[0],
            _ => OtherPid,
            _ => "GameWindowClass",
            _ => false,
            () => new ScreenRect(0, 0, 1920, 1080),
            OwnPid);

    [Fact]
    public void TwoConsecutiveCandidateTicks_Pause_WithStreakHysteresis()
    {
        var target = new FakePauseTarget();
        var coord = MakeCoordinator(target, MakeDetector(rect: FullscreenRect), () => true);
        var changes = new List<bool>();
        coord.EffectiveChanged += v => changes.Add(v);

        coord.Tick();
        Assert.False(target.InputSuspended);

        coord.Tick();
        Assert.True(target.InputSuspended);
        Assert.True(coord.AutoPause);
        Assert.Equal(new[] { true }, changes);
    }

    [Fact]
    public void CandidateInterruptedByNonCandidate_StreakResets_NoPause()
    {
        var state = new[] { FullscreenRect };
        var target = new FakePauseTarget();
        var coord = new InputSuspensionCoordinator(
            target, MakeFlippingDetector(state), () => true, () => GameHwnd);

        coord.Tick();   // streak 1
        state[0] = WindowedRect;
        coord.Tick();   // window-switch flicker: streak resets, no pause
        Assert.False(target.InputSuspended);

        state[0] = FullscreenRect;
        coord.Tick();   // streak 1 again
        Assert.False(target.InputSuspended);
        coord.Tick();   // streak 2 — now it pauses
        Assert.True(target.InputSuspended);
    }

    [Fact]
    public void GameLeaves_ResumesImmediately()
    {
        var state = new[] { FullscreenRect };
        var target = new FakePauseTarget();
        var coord = new InputSuspensionCoordinator(
            target, MakeFlippingDetector(state), () => true, () => GameHwnd);
        var changes = new List<bool>();
        coord.EffectiveChanged += v => changes.Add(v);

        coord.Tick();
        coord.Tick();
        Assert.True(target.InputSuspended);

        state[0] = WindowedRect;
        coord.Tick();
        Assert.False(target.InputSuspended);
        Assert.Equal(new[] { true, false }, changes);
    }

    [Fact]
    public void AutoDisabledWhilePaused_ResumesAndStaysResumed()
    {
        var target = new FakePauseTarget();
        var enabled = true;
        var coord = MakeCoordinator(target, MakeDetector(rect: FullscreenRect), () => enabled);

        coord.Tick();
        coord.Tick();
        Assert.True(target.InputSuspended);

        enabled = false;
        coord.Tick();
        Assert.False(target.InputSuspended);

        int calls = target.SetCalls;
        coord.Tick();
        coord.Tick();
        Assert.Equal(calls, target.SetCalls);
        Assert.False(coord.AutoPause);
    }

    [Fact]
    public void AutoDisabledNeverPauses()
    {
        var target = new FakePauseTarget();
        var coord = MakeCoordinator(target, MakeDetector(rect: FullscreenRect), () => false);

        coord.Tick();
        coord.Tick();
        coord.Tick();

        Assert.False(target.InputSuspended);
        Assert.Equal(0, target.SetCalls);
    }

    [Fact]
    public void ManualToggle_PausesAndResumes()
    {
        var target = new FakePauseTarget();
        var coord = MakeCoordinator(target, MakeDetector(rect: (100, 100, 800, 600)), () => false);
        var changes = new List<bool>();
        coord.EffectiveChanged += v => changes.Add(v);

        coord.ToggleManual();
        Assert.True(target.InputSuspended);
        Assert.True(coord.ManualPause);

        coord.ToggleManual();
        Assert.False(target.InputSuspended);
        Assert.False(coord.ManualPause);
        Assert.Equal(new[] { true, false }, changes);
    }

    [Fact]
    public void ManualOffWhileAutoOn_StaysSuspended_UntilGameLeaves()
    {
        var state = new[] { FullscreenRect };
        var target = new FakePauseTarget();
        var coord = new InputSuspensionCoordinator(
            target, MakeFlippingDetector(state), () => true, () => GameHwnd);
        var changes = new List<bool>();
        coord.EffectiveChanged += v => changes.Add(v);

        coord.Tick();
        coord.Tick();
        Assert.True(target.InputSuspended);

        // Manual pause flips on top of the auto pause: no new transition.
        coord.ToggleManual();
        Assert.Equal(1, target.SetCalls);

        // Manual pause off — the auto half still holds the pause.
        coord.ToggleManual();
        Assert.True(target.InputSuspended);
        Assert.Equal(1, target.SetCalls);

        state[0] = WindowedRect;
        coord.Tick();
        Assert.False(target.InputSuspended);
        Assert.Equal(new[] { true, false }, changes);
    }

    // ==================== EAC auto trigger ====================

    private static InputSuspensionCoordinator MakeEacCoordinator(
        FakePauseTarget target,
        EasyAntiCheatDetector anticheat,
        Func<bool>? autoEnabled = null) =>
        new(target, MakeDetector(rect: WindowedRect), autoEnabled ?? (() => true), () => GameHwnd, anticheat);

    [Fact]
    public void EacProcess_PausesOnFirstTick_NoStreak()
    {
        var target = new FakePauseTarget();
        var running = true;
        var coord = MakeEacCoordinator(target, new EasyAntiCheatDetector(() =>
            running ? new[] { "EasyAntiCheat_Sandbox" } : Array.Empty<string>()));

        coord.Tick();
        Assert.True(target.InputSuspended);
        Assert.True(coord.AutoPause);

        running = false;
        coord.Tick();
        Assert.False(target.InputSuspended);
    }

    [Fact]
    public void NoEacProcess_NoFullscreen_NoPause()
    {
        var target = new FakePauseTarget();
        var coord = MakeEacCoordinator(target, MakeEacDetector("explorer"));

        coord.Tick();
        coord.Tick();
        coord.Tick();

        Assert.False(target.InputSuspended);
    }

    [Fact]
    public void AutoDisabled_EacProcessDoesNotPause()
    {
        var target = new FakePauseTarget();
        var coord = MakeEacCoordinator(target, MakeEacDetector("EasyAntiCheat"), autoEnabled: () => false);

        coord.Tick();
        coord.Tick();

        Assert.False(target.InputSuspended);
    }

    [Fact]
    public void ManualOffWhileEacOn_StaysSuspended_UntilProcessGone()
    {
        var running = true;
        var target = new FakePauseTarget();
        var coord = MakeEacCoordinator(target, new EasyAntiCheatDetector(() =>
            running ? new[] { "EasyAntiCheat" } : Array.Empty<string>()));

        coord.Tick();
        Assert.True(target.InputSuspended);

        coord.ToggleManual();
        Assert.Equal(1, target.SetCalls);
        coord.ToggleManual();
        Assert.True(target.InputSuspended);
        Assert.Equal(1, target.SetCalls);

        running = false;
        coord.Tick();
        Assert.False(target.InputSuspended);
    }

    [Fact]
    public void EffectiveChanged_FiresOnlyOnActualTransitions()
    {
        var target = new FakePauseTarget();
        var coord = MakeCoordinator(target, MakeDetector(rect: (100, 100, 800, 600)), () => false);
        var changes = new List<bool>();
        coord.EffectiveChanged += v => changes.Add(v);

        coord.ToggleManual();
        coord.ToggleManual();
        coord.ToggleManual();

        Assert.Equal(new[] { true, false, true }, changes);
        Assert.Equal(3, target.SetCalls);
    }
}