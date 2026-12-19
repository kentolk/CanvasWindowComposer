using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Service-level tests for <see cref="SceneService"/> (step 22): capture
/// reads the live canvas, replay runs launch / suspend / move / camera in
/// order, and — the safety rule — a window is only ever closed when it sits
/// on the scene's explicit suspend list.
/// </summary>
public sealed class SceneServiceTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "scene_service_tests_" + Guid.NewGuid().ToString("N"));
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeScreens _screens = new();
    private readonly FakeClock _clock = new();
    private readonly FakeProcessLauncher _launcher = new();
    private readonly FakeSnapshotCapture _capture = new();
    private readonly WindowManager _wm;
    private readonly WorkspaceManager _workspaces;
    private readonly SuspendService _suspend;
    private readonly SceneStore _store;
    private readonly SceneService _service;
    private readonly List<string> _logs = new();

    private int _nextHandle = 1000;
    private uint _nextPid = 1;

    public SceneServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock);
        _workspaces = new WorkspaceManager(_canvas, _wm, _input, _screens, _config);
        _store = new SceneStore(_tempDir);
        _store.Load();
        var sessions = new SessionStore(_tempDir);
        _suspend = new SuspendService(_canvas, _api, new TrackedWindowMetadata(), null,
            sessions, _capture, _launcher, _config);
        _service = new SceneService(_store, _canvas, _api, _workspaces, _suspend,
            _launcher, _wm, log: msg => _logs.Add(msg));
    }

    public void Dispose()
    {
        _workspaces.Dispose();
        _wm.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    /// <summary>
    /// Registers a window in both the api and the canvas — the same shape
    /// the discovery pass leaves behind.
    /// </summary>
    private IntPtr AddTrackedWindow(string processName, string title, double x, double y,
        double w = 300, double h = 200, bool pinned = false)
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        uint pid = _nextPid++;
        _api.AddWindow(hWnd, (int)x, (int)y, (int)w, (int)h, pid: pid, title: title);
        _api.Processes[pid] = (processName + ".exe", @"C:\" + processName + ".exe");
        _canvas.SetWindow(hWnd, x, y, w, h);
        if (pinned) _canvas.SetPinnedToScreen(hWnd, true);
        return hWnd;
    }

    private static WindowRect RectOf(Canvas canvas, IntPtr hWnd)
    {
        WorldRect world = canvas.Windows[hWnd];
        return new WindowRect((int)world.X, (int)world.Y, (int)world.W, (int)world.H);
    }

    // ==================== capture ====================

    [Fact]
    public void Capture_ReadsCameraWindowsAndZoneSlots()
    {
        _canvas.SetView(11, 22, 0.9);
        AddTrackedWindow("app", "Main", 100, 100);            // centre inside zone 1
        AddTrackedWindow("other", "Log", -9000, -5000);      // centre outside every zone

        // A window whose process is unreadable cannot be keyed and is skipped.
        IntPtr nameless = (IntPtr)2000;
        _api.AddWindow(nameless, 0, 0, 100, 100, pid: 77, title: "X");
        _canvas.SetWindow(nameless, 0, 0, 100, 100);

        WorkspaceScene scene = _service.Capture("Work");

        Assert.Equal("Work", scene.Name);
        Assert.Equal(11, scene.CameraX);
        Assert.Equal(22, scene.CameraY);
        Assert.Equal(0.9, scene.Zoom);

        Assert.Equal(2, scene.Windows!.Count);
        SceneWindow main = scene.Windows.Single(w => w.Title == "Main");
        Assert.Equal("app.exe", main.Process);
        Assert.Equal(new WindowRect(100, 100, 300, 200), main.Rect);
        Assert.Equal(1, main.Workspace);   // centre (250,200) sits in zone 1
        Assert.Equal(0, scene.Windows.Single(w => w.Title == "Log").Workspace);
    }

    [Fact]
    public void Capture_PersistsToTheStore()
    {
        AddTrackedWindow("app", "Main", 0, 0);
        _service.Capture("Work");

        SceneStore reloaded = new SceneStore(_tempDir);
        reloaded.Load();

        WorkspaceScene scene = Assert.Single(reloaded.Scenes);
        Assert.Equal("Work", scene.Name);
        Assert.Single(scene.Windows!);
    }

    [Fact]
    public void Capture_SameNameTwice_KeepsOneNewestScene()
    {
        IntPtr hWnd = AddTrackedWindow("app", "Main", 0, 0);
        _service.Capture("Work");

        _canvas.SetWindow(hWnd, 700, 800, 300, 200);
        _service.Capture("Work");

        Assert.Single(_service.Scenes);
        Assert.Equal(new WindowRect(700, 800, 300, 200),
            _service.Scenes[0].Windows![0].Rect);
    }

    // ==================== replay: launch ====================

    [Fact]
    public void Load_LaunchesEveryExe_AndLogsTheMisses()
    {
        _store.SaveScene(new WorkspaceScene("Work", 0, 0, 1, null,
            new[] { @"C:\tools\good.exe", @"C:\gone\bad.exe" }, null));
        _launcher.Fail.Add(@"C:\gone\bad.exe");

        Assert.True(_service.Load("Work"));

        Assert.Equal(new[] { @"C:\tools\good.exe", @"C:\gone\bad.exe" }, _launcher.Launched);
        Assert.Contains(_logs, line => line.Contains("bad.exe"));
        Assert.DoesNotContain(_logs, line => line.Contains("good.exe"));
    }

    // ==================== replay: suspend ====================

    [Fact]
    public void Load_SoftSuspendsListedProcesses_KeepingPinnedAndUnlisted()
    {
        IntPtr listed = AddTrackedWindow("app", "Main", 10, 10);
        IntPtr sameProcess = AddTrackedWindow("APP", "Second", 20, 20);   // case-folded match
        IntPtr pinned = AddTrackedWindow("app", "Pinned", 30, 30, pinned: true);
        IntPtr unlisted = AddTrackedWindow("other", "Log", 40, 40);

        _store.SaveScene(new WorkspaceScene("Work", 0, 0, 1, null, null, new[] { "app.exe" }));
        Assert.True(_service.Load("Work"));

        Assert.Contains(listed, _api.ClosedWindows);
        Assert.Contains(sameProcess, _api.ClosedWindows);
        Assert.DoesNotContain(pinned, _api.ClosedWindows);
        Assert.DoesNotContain(unlisted, _api.ClosedWindows);
    }

    [Fact]
    public void Load_NeverClosesWindowsThatArentOnTheSuspendList()
    {
        AddTrackedWindow("app", "Main", 10, 10);
        _store.SaveScene(new WorkspaceScene("Work", 0, 0, 1,
            new[] { new SceneWindow("app.exe", "Main", new WindowRect(99, 99, 300, 200)) },
            null, null));

        Assert.True(_service.Load("Work"));
        Assert.Empty(_api.ClosedWindows);
    }

    // ==================== replay: window rects ====================

    [Fact]
    public void Load_MovesWindows_TitleTierFirstThenProcessFallback()
    {
        IntPtr a = AddTrackedWindow("notepad", "untitled - Notepad", 500, 500);
        IntPtr b = AddTrackedWindow("notepad", "log - Notepad", 600, 600);

        _store.SaveScene(new WorkspaceScene("Work", 0, 0, 1, new[]
        {
            new SceneWindow("notepad.exe", "log - Notepad", new WindowRect(10, 20, 300, 200)),
            new SceneWindow("notepad.exe", "stale title", new WindowRect(300, 400, 300, 200)),
        }, null, null));

        Assert.True(_service.Load("Work"));

        // The exact title match lands the first entry on window b...
        Assert.Equal(new WindowRect(10, 20, 300, 200), RectOf(_canvas, b));
        // ...and the drifted title falls back to the process tier on window a,
        // which the first entry already consumed.
        Assert.Equal(new WindowRect(300, 400, 300, 200), RectOf(_canvas, a));
    }

    [Fact]
    public void Load_SavedRectWithoutALiveWindow_IsSkippedCalmly()
    {
        AddTrackedWindow("app", "Main", 10, 10);
        _store.SaveScene(new WorkspaceScene("Work", 0, 0, 1, new[]
        {
            new SceneWindow("ghost.exe", "gone", new WindowRect(1, 2, 300, 200)),
        }, null, null));

        Assert.True(_service.Load("Work"));
        Assert.Equal(new WindowRect(10, 10, 300, 200), RectOf(_canvas, (IntPtr)1000));
    }

    // ==================== replay: camera ====================

    [Fact]
    public void Load_JumpsTheCameraToTheScene()
    {
        _store.SaveScene(new WorkspaceScene("Work", 123, 456, 0.5));
        Assert.True(_service.Load("Work"));

        Assert.Equal(123, _canvas.CamX);
        Assert.Equal(456, _canvas.CamY);
        Assert.Equal(0.5, _canvas.Zoom);
    }

    // ==================== lookup / delete ====================

    [Fact]
    public void Load_MissingScene_ReturnsFalseAndTouchesNothing()
    {
        IntPtr hWnd = AddTrackedWindow("app", "Main", 50, 60);

        Assert.False(_service.Load("Nope"));

        Assert.Equal(new WindowRect(50, 60, 300, 200), RectOf(_canvas, hWnd));
        Assert.Empty(_api.ClosedWindows);
        Assert.Empty(_launcher.Launched);
    }

    [Fact]
    public void Delete_RemovesTheScene_CaseFolded()
    {
        _store.SaveScene(new WorkspaceScene("Work", 0, 0, 1));

        Assert.True(_service.Delete("WORK"));
        Assert.False(_service.Delete("WORK"));
        Assert.Empty(_service.Scenes);
    }
}