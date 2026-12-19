using System;
using System.IO;
using System.Linq;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Suspend &amp; restore service: entry recording + polite close (including
/// the UIPI-denied path), discovery-side matching through the real
/// WindowManager hook, relaunch startup pass with the widget/exe gates,
/// explicit restore/delete, and the IPC front-window suspend. All process
/// and capture effects go through fakes — no real processes are spawned.
/// </summary>
public sealed class SuspendServiceTests : IDisposable
{
    private const IntPtr HWnd1 = (IntPtr)1;
    private const IntPtr HWnd2 = (IntPtr)2;
    private const IntPtr HWnd3 = (IntPtr)3;
    private const IntPtr HWnd9 = (IntPtr)9;

    private static readonly byte[] PngBytes = { 1, 2, 3 };

    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "suspend_service_tests_" + Guid.NewGuid().ToString("N"));
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowRulesStore _rules;
    private readonly SessionStore _store;
    private readonly FakeSnapshotCapture _capture = new();
    private readonly FakeProcessLauncher _launcher = new();
    private readonly SuspendService _service;
    private readonly WindowManager _wm;

    public SuspendServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _rules = new WindowRulesStore(_tempDir);
        _store = new SessionStore(_tempDir);
        _service = new SuspendService(_canvas, _api, _metadata, _rules, _store,
            _capture, _launcher, _config);
        _wm = new WindowManager(_canvas, _api, _config, new FakeInputRouter(),
            new FakeClock(), new FakeVirtualDesktops(), useAsyncProjection: false,
            sessionRestore: _service.ConsumeMatch);
    }

    public void Dispose()
    {
        _wm.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // ==================== helpers ====================

    private void SeedEntry(int pid = 5, string? exe = null, string title = "App",
        WindowRect? rect = null, string? snapshot = null)
    {
        _store.Add(new SuspendedWindowEntry(pid, exe ?? @"C:\Apps\app.exe", title,
            rect ?? new WindowRect(10, 20, 300, 200), snapshot));
    }

    private string CreateExeFile(string name = "app.exe")
    {
        string path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, new byte[] { 0 });
        return path;
    }

    private string CreateSnapshotFile()
    {
        string dir = Path.Combine(_tempDir, "snapshots");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "shot.png");
        File.WriteAllBytes(path, PngBytes);
        return path;
    }

    // ==================== suspend ====================

    [Fact]
    public void SuspendWindow_RecordsEntryWritesSnapshotAndClosesPolitely()
    {
        _api.AddWindow(HWnd1, 10, 20, 300, 200, pid: 5, title: "Docs");
        _api.ExePaths[5] = @"C:\Apps\docs.exe";
        _capture.Results[HWnd1] = PngBytes;

        Assert.True(_service.SuspendWindow(HWnd1));

        Assert.Contains(HWnd1, _api.ClosedWindows);
        SuspendedWindowEntry entry = Assert.Single(_service.Entries);
        Assert.Equal(5, entry.Pid);
        Assert.Equal(@"C:\Apps\docs.exe", entry.ExePath);
        Assert.Equal("Docs", entry.Title);
        Assert.Equal(new WindowRect(10, 20, 300, 200), entry.Rect);
        Assert.NotNull(entry.SnapshotPath);
        Assert.True(File.Exists(entry.SnapshotPath));
        Assert.Equal(_tempDir, Path.GetDirectoryName(Path.GetDirectoryName(entry.SnapshotPath)));
        Assert.Equal(PngBytes, File.ReadAllBytes(entry.SnapshotPath!));
    }

    [Fact]
    public void SuspendWindow_CaptureFailure_RecordsWithoutSnapshot()
    {
        _api.AddWindow(HWnd1, 0, 0, 100, 50, pid: 5, title: "Docs");
        // No capture result scripted → null → the entry survives without an image.

        Assert.True(_service.SuspendWindow(HWnd1));

        SuspendedWindowEntry entry = Assert.Single(_service.Entries);
        Assert.Null(entry.SnapshotPath);
        Assert.Contains(HWnd1, _api.ClosedWindows);
    }

    [Fact]
    public void SuspendWindow_CaptureThrows_StillSucceedsWithoutSnapshot()
    {
        _api.AddWindow(HWnd1, 0, 0, 100, 50, pid: 5, title: "Docs");
        _capture.Throw = new InvalidOperationException("capture exploded");

        Assert.True(_service.SuspendWindow(HWnd1));
        Assert.Null(Assert.Single(_service.Entries).SnapshotPath);
    }

    [Fact]
    public void SuspendWindow_CloseDenied_RecordsNothing()
    {
        _api.AddWindow(HWnd1, 0, 0, 100, 50, pid: 5, title: "Docs");
        _capture.Results[HWnd1] = PngBytes;
        _api.CloseWindowThrows = new UnauthorizedAccessException();

        Assert.False(_service.SuspendWindow(HWnd1));
        Assert.Empty(_service.Entries);
        Assert.Empty(_api.ClosedWindows);
    }

    [Fact]
    public void SuspendWindow_UnknownWindow_ReturnsFalse()
    {
        // Not in the fake API → zero rect → nothing to suspend.
        Assert.False(_service.SuspendWindow(HWnd9));
        Assert.Empty(_service.Entries);
    }

    [Fact]
    public void SuspendTrackedWindows_SkipsPinnedAndFixedWidgets()
    {
        _api.AddWindow(HWnd1, 0, 0, 100, 50, pid: 1, title: "Pinned");
        _api.AddWindow(HWnd2, 0, 0, 100, 50, pid: 2, title: "Widget");
        _api.AddWindow(HWnd3, 0, 0, 100, 50, pid: 3, title: "Ordinary");
        foreach (IntPtr hWnd in new[] { HWnd1, HWnd2, HWnd3 })
            _canvas.SetWindow(hWnd, 0, 0, 100, 50);
        _canvas.SetPinnedToScreen(HWnd1, true);
        _metadata.Set(HWnd2, WidgetMode.Fixed);

        _service.SuspendTrackedWindows();

        Assert.Equal(new[] { HWnd3 }, _api.ClosedWindows);
        Assert.Equal("Ordinary", Assert.Single(_service.Entries).Title);
    }

    // ==================== discovery-side restore ====================

    [Fact]
    public void ConsumeMatch_MatchedWindow_ReturnsRectAndConsumesEntry()
    {
        _config.RestoreWindowsMode = "relaunch";
        string snapshot = CreateSnapshotFile();
        SeedEntry(pid: 5, exe: @"C:\Apps\docs.exe", title: "Docs",
            rect: new WindowRect(100, 50, 400, 300), snapshot: snapshot);
        _api.AddWindow(HWnd2, 0, 0, 50, 50, pid: 5, title: "Docs");
        _api.ExePaths[5] = @"C:\Apps\docs.exe";

        WindowRect? rect = _service.ConsumeMatch(HWnd2);

        Assert.Equal(new WindowRect(100, 50, 400, 300), rect);
        Assert.Empty(_service.Entries);
        Assert.False(File.Exists(snapshot));
    }

    [Fact]
    public void ConsumeMatch_OffMode_IgnoresEntries()
    {
        SeedEntry(); // FakeAppConfig default mode is "off".
        _api.AddWindow(HWnd2, 0, 0, 50, 50, pid: 5, title: "App");
        _api.ExePaths[5] = @"C:\Apps\app.exe";

        Assert.Null(_service.ConsumeMatch(HWnd2));
        Assert.Single(_service.Entries);
    }

    [Fact]
    public void ConsumeMatch_TitleDrift_FallsBackToTheExeTier()
    {
        _config.RestoreWindowsMode = "placeholders";
        SeedEntry(pid: 5, exe: @"C:\Apps\docs.exe", title: "Docs");
        // A different pid AND a drifted title — only the case-insensitive
        // exe path ties them together.
        _api.AddWindow(HWnd2, 0, 0, 50, 50, pid: 6, title: "Docs — copy 2");
        _api.ExePaths[6] = @"c:\apps\DOCS.EXE";

        Assert.NotNull(_service.ConsumeMatch(HWnd2));
        Assert.Empty(_service.Entries);
    }

    [Fact]
    public void Discovery_LandsMatchedWindowOnSavedRect()
    {
        _config.RestoreWindowsMode = "placeholders";
        SeedEntry(pid: 5, exe: @"C:\Apps\docs.exe", title: "Docs",
            rect: new WindowRect(100, 50, 400, 300));
        _api.AddWindow(HWnd2, 0, 0, 50, 50, pid: 5, title: "Docs");
        _api.ExePaths[5] = @"C:\Apps\docs.exe";

        _wm.DiscoverNewWindows();

        Assert.Contains(_api.SetPositionCalls, c =>
            c.hWnd == HWnd2 && c.x == 100 && c.y == 50 && c.w == 400 && c.h == 300);
        Assert.Empty(_service.Entries);
    }

    // ==================== relaunch startup ====================

    [Fact]
    public void RestoreStartup_Relaunch_RekeysLaunchableNonWidgetEntries()
    {
        _config.RestoreWindowsMode = "relaunch";
        string exeA = CreateExeFile("a.exe");
        string exeC = CreateExeFile("widgetapp.exe");
        SeedEntry(pid: 1, exe: exeA, title: "A");
        SeedEntry(pid: 2, exe: Path.Combine(_tempDir, "missing.exe"), title: "B");
        SeedEntry(pid: 3, exe: exeC, title: "C");
        _rules.SetRules(new[] { new WindowRule { ProcessName = "widgetapp", Widget = "fixed" } });
        _launcher.Pids.Enqueue(500u);

        _service.RestoreStartup();

        Assert.Equal(new[] { exeA }, _launcher.Launched);
        Assert.True(_service.Exists(500));   // entry A re-keyed to the spawned pid
        Assert.False(_service.Exists(1));
        Assert.True(_service.Exists(2));     // missing exe: left in place
        Assert.True(_service.Exists(3));     // fixed widget: not launched
    }

    [Fact]
    public void RestoreStartup_OtherModes_DoNothing()
    {
        string exe = CreateExeFile();
        SeedEntry(exe: exe);

        _config.RestoreWindowsMode = "off";
        _service.RestoreStartup();
        _config.RestoreWindowsMode = "placeholders";
        _service.RestoreStartup();

        Assert.Empty(_launcher.Launched);
        Assert.True(_service.Exists(5));
    }

    // ==================== explicit restore / delete ====================

    [Fact]
    public void Restore_KnownPid_RelaunchesAndRekeys()
    {
        string exe = CreateExeFile();
        SeedEntry(pid: 5, exe: exe);
        _launcher.Pids.Enqueue(600u);

        Assert.Equal(1, _service.Restore(5));
        Assert.Equal(new[] { exe }, _launcher.Launched);
        Assert.True(_service.Exists(600));
    }

    [Fact]
    public void Restore_UnknownPid_ReturnsZero()
    {
        Assert.Equal(0, _service.Restore(42));
    }

    [Fact]
    public void Restore_MissingExe_DropsEntryAndSnapshot()
    {
        string snapshot = CreateSnapshotFile();
        SeedEntry(pid: 5, exe: Path.Combine(_tempDir, "gone.exe"), snapshot: snapshot);

        Assert.Equal(0, _service.Restore(5));
        Assert.Empty(_service.Entries);
        Assert.False(File.Exists(snapshot));
    }

    [Fact]
    public void RestoreAll_LaunchesWhatItCanAndDropsTheRest()
    {
        string exe = CreateExeFile();
        SeedEntry(pid: 5, exe: exe);
        SeedEntry(pid: 6, exe: Path.Combine(_tempDir, "gone.exe"));
        _launcher.Pids.Enqueue(700u);

        Assert.Equal(1, _service.RestoreAll());
        Assert.True(_service.Exists(700));
        Assert.False(_service.Exists(6));
    }

    [Fact]
    public void Delete_DropsEntryAndSnapshot()
    {
        string snapshot = CreateSnapshotFile();
        SeedEntry(pid: 5, snapshot: snapshot);

        Assert.True(_service.Delete(5));
        Assert.False(File.Exists(snapshot));
        Assert.Empty(_service.Entries);
        Assert.False(_service.Delete(5));
    }

    // ==================== IPC front window ====================

    [Fact]
    public void SuspendFrontWindow_ForegroundTracked_Suspends()
    {
        _api.AddWindow(HWnd1, 0, 0, 100, 50, pid: 5, title: "Docs");
        _canvas.SetWindow(HWnd1, 0, 0, 100, 50);
        _api.ForegroundWindow = HWnd1;

        Assert.True(_service.SuspendFrontWindow());
        Assert.Single(_service.Entries);
        Assert.Contains(HWnd1, _api.ClosedWindows);
    }

    [Fact]
    public void SuspendFrontWindow_UntrackedOrZeroForeground_Fails()
    {
        _api.AddWindow(HWnd1, 0, 0, 100, 50, pid: 5, title: "Docs");
        _api.ForegroundWindow = HWnd1; // Not tracked by the canvas.

        Assert.False(_service.SuspendFrontWindow());

        _api.ForegroundWindow = IntPtr.Zero;
        Assert.False(_service.SuspendFrontWindow());
        Assert.Empty(_service.Entries);
    }
}