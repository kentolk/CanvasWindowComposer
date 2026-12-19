using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class CompanionLinkServiceTests : IDisposable
{
    private const string Exe = @"C:\tools\ref.exe";

    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "companion_link_tests_" + Guid.NewGuid().ToString("N"));
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeClock _clock = new(1000);
    private readonly FakeVirtualDesktops _vds = new();
    private readonly WindowManager _wm;
    private readonly WindowRulesStore _rules;
    private readonly FakeProcessLauncher _launcher = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly CompanionLinkService _service;
    private readonly List<string> _logs = new();

    private int _nextHandle = 3000;
    private uint _nextPid = 700;

    public CompanionLinkServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _rules = new WindowRulesStore(_tempDir);
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock, _vds,
            useAsyncProjection: false);
        _service = new CompanionLinkService(_canvas, _api, _wm, _input, _rules,
            _launcher, _metadata, log: msg => _logs.Add(msg));
    }

    public void Dispose()
    {
        _service.Dispose();
        _wm.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    /// <summary>Adds a window to the api only — registration is the test's choice.</summary>
    private IntPtr AddWindow(string processName, string title, int x, int y,
        int w = 200, int h = 150)
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        uint pid = _nextPid++;
        _api.AddWindow(hWnd, x, y, w, h, pid: pid, title: title);
        _api.Processes[pid] = (processName + ".exe", @"C:\" + processName + ".exe");
        return hWnd;
    }

    private void SetMainRule(string? companionProcess = null, string? companionExe = null)
    {
        _rules.SetRules(new[]
        {
            new WindowRule
            {
                ProcessName = "mainapp*",
                CompanionProcess = companionProcess,
                CompanionExe = companionExe,
            },
        });
    }

    [Fact]
    public void TrackedCompanion_LandsNextToTheMainWindow_WithTheFivePixelGap()
    {
        SetMainRule(companionProcess: "ref*");
        IntPtr main = AddWindow("mainapp", "Main", 100, 100, 400, 300);
        IntPtr reference = AddWindow("refapp", "Reference", 900, 900);
        _wm.RegisterWindow(reference);

        _wm.RegisterWindow(main);

        // PlaceAuto's first clean candidate: right of the nearest occupied
        // rect (the main window) with DefaultGapPx = 5 separation.
        Assert.Equal(505.0, _canvas.Windows[reference].X);
        Assert.Equal(100.0, _canvas.Windows[reference].Y);
        Assert.Equal(200.0, _canvas.Windows[reference].W);
        Assert.Equal(150.0, _canvas.Windows[reference].H);

        // The main window never moves, and nothing was launched.
        Assert.Equal(100.0, _canvas.Windows[main].X);
        Assert.Equal(100.0, _canvas.Windows[main].Y);
        Assert.Empty(_launcher.Launched);
        Assert.Equal(0, _service.PendingCount);
    }

    [Fact]
    public void MissingCompanion_LaunchesTheExe_AndLandsTheWindowOnRegistration()
    {
        SetMainRule(companionProcess: "refapp*", companionExe: Exe);
        IntPtr main = AddWindow("mainapp", "Main", 100, 100, 400, 300);

        _wm.RegisterWindow(main);

        Assert.Contains(Exe, _launcher.Launched);
        Assert.Equal(1, _service.PendingCount);

        IntPtr reference = AddWindow("refapp", "Reference", 800, 800);
        _wm.RegisterWindow(reference);

        Assert.Equal(505.0, _canvas.Windows[reference].X);
        Assert.Equal(100.0, _canvas.Windows[reference].Y);
        Assert.Equal(0, _service.PendingCount);
    }

    [Fact]
    public void LaunchFailure_IsLoggedAndLeavesNoPendingEntry()
    {
        SetMainRule(companionProcess: "refapp*", companionExe: Exe);
        _launcher.Fail.Add(Exe);
        IntPtr main = AddWindow("mainapp", "Main", 100, 100, 400, 300);

        _wm.RegisterWindow(main);

        Assert.Contains(Exe, _launcher.Launched);
        Assert.Contains(_logs, line => line.Contains("launch failed"));
        Assert.Equal(0, _service.PendingCount);
    }

    [Fact]
    public void PinnedCompanion_StaysPut()
    {
        SetMainRule(companionProcess: "refapp*");
        IntPtr reference = AddWindow("refapp", "Reference", 900, 900);
        _wm.RegisterWindow(reference);
        _canvas.SetPinnedToScreen(reference, true);

        IntPtr main = AddWindow("mainapp", "Main", 100, 100, 400, 300);
        _wm.RegisterWindow(main);

        // Screen furniture is invisible to the companion finder: the pinned
        // window keeps its rect and nothing is launched (no exe on the rule).
        Assert.Equal(900.0, _canvas.Windows[reference].X);
        Assert.Equal(900.0, _canvas.Windows[reference].Y);
        Assert.Empty(_launcher.Launched);
    }

    [Fact]
    public void RuleWithoutCompanion_Fields_DoesNothing()
    {
        SetMainRule();
        IntPtr reference = AddWindow("refapp", "Reference", 900, 900);
        _wm.RegisterWindow(reference);

        IntPtr main = AddWindow("mainapp", "Main", 100, 100, 400, 300);
        _wm.RegisterWindow(main);

        Assert.Equal(900.0, _canvas.Windows[reference].X);
        Assert.Empty(_launcher.Launched);
        Assert.Equal(0, _service.PendingCount);
    }

    [Fact]
    public void DestroyedMain_DropsThePendingLaunch()
    {
        SetMainRule(companionProcess: "refapp*", companionExe: Exe);
        IntPtr main = AddWindow("mainapp", "Main", 100, 100, 400, 300);
        _wm.RegisterWindow(main);
        Assert.Equal(1, _service.PendingCount);

        _input.RaiseWindowDestroyed(main);
        Assert.Equal(0, _service.PendingCount);

        // The companion shows up on its own later: no main window asked for
        // it any more, so it keeps its own position.
        IntPtr reference = AddWindow("refapp", "Reference", 800, 800);
        _wm.RegisterWindow(reference);
        Assert.Equal(800.0, _canvas.Windows[reference].X);
    }

    [Fact]
    public void NoScreenWorkingAreas_LeavesTheCompanionAlone()
    {
        SetMainRule(companionProcess: "refapp*");
        _api.ScreenAreas.Clear();

        IntPtr reference = AddWindow("refapp", "Reference", 900, 900);
        _wm.RegisterWindow(reference);
        IntPtr main = AddWindow("mainapp", "Main", 100, 100, 400, 300);
        _wm.RegisterWindow(main);

        // Without a monitor to anchor the solver's slot search, the
        // placement is skipped instead of guessing.
        Assert.Equal(900.0, _canvas.Windows[reference].X);
        Assert.Equal(900.0, _canvas.Windows[reference].Y);
    }
}