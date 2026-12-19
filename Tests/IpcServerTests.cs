using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// End-to-end pipe tests: every request goes through a real
/// NamedPipeClientStream/ServerStream pair on a unique pipe name, exactly the
/// way the --msg CLI (6.3) will drive it. The dispatcher runs headless — no
/// UI sync context is captured on the test thread, so mutations execute
/// inline before the response is written.
/// </summary>
public sealed class IpcServerTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "ipc_server_tests_" + Guid.NewGuid().ToString("N"));
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeScreens _screens = new();
    private readonly FakeClock _clock = new();
    private readonly FakeVirtualDesktops _vds = new();
    private readonly WindowManager _wm;
    private readonly WindowPositionStore _positions;
    private readonly WorkspaceManager _workspaces;
    private readonly SessionStore _sessions;
    private readonly FakeSnapshotCapture _capture = new();
    private readonly FakeProcessLauncher _launcher = new();
    private readonly SuspendService _suspend;
    private readonly CanvasNavigator _navigator;
    private readonly FakeProcessThrottleApi _throttleApi = new();
    private readonly EcoQosService _eco;
    private readonly SceneStore _scenes;
    private readonly SceneService _sceneService;
    private readonly List<IntPtr> _focused = new();

    public IpcServerTests()
    {
        Directory.CreateDirectory(_tempDir);
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock, _vds,
            useAsyncProjection: false);
        _positions = new WindowPositionStore(_tempDir);
        _workspaces = new WorkspaceManager(_canvas, _wm, _input, _screens, _config,
            positions: _positions);
        _navigator = new CanvasNavigator(_canvas, _wm, _input, _api, _screens, _config,
            _clock, positions: _positions);
        _sessions = new SessionStore(_tempDir);
        _suspend = new SuspendService(_canvas, _api, new TrackedWindowMetadata(), null,
            _sessions, _capture, _launcher, _config);
        _eco = new EcoQosService(_canvas, _api, _screens, _config, _throttleApi, _clock);
        _scenes = new SceneStore(_tempDir);
        _scenes.Load();
        _sceneService = new SceneService(_scenes, _canvas, _api, _workspaces, _suspend,
            _launcher, _wm);
    }

    public void Dispose()
    {
        _eco.Dispose();
        _workspaces.Dispose();
        _navigator.Dispose();
        _wm.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // The same wiring TrayApp builds: everything the step-25 commands need,
    // minus a PortalManager (kept null so portal gating stays testable).
    // Step 20 adds the EcoQoS service behind eco.status/eco.toggle; step 22
    // adds the scene service behind scene.save/load/list/delete.
    private IpcDispatcher NewDispatcher() => new(_canvas, _workspaces, _positions, _suspend,
        windows: _wm, navigator: _navigator, api: _api, capture: _capture, input: _input,
        setForeground: h => _focused.Add(h), snapshotsDir: _tempDir, eco: _eco,
        scenes: _sceneService);

    private static string NewPipeName() => "CWC_Test_" + Guid.NewGuid().ToString("N");

    private static async Task<string[]> ExchangeAsync(string pipeName, params string[] lines)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await client.ConnectAsync(5000, cts.Token);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true);
        using var reader = new StreamReader(client, new UTF8Encoding(false), false, 1024, leaveOpen: true);

        var responses = new List<string>(lines.Length);
        foreach (string line in lines)
        {
            await writer.WriteLineAsync(line);
            await writer.FlushAsync();
            string? response = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(response);
            responses.Add(response!);
        }
        return responses.ToArray();
    }

    private static JsonElement DataOf(string response)
    {
        using JsonDocument doc = JsonDocument.Parse(response);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean(), response);
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static string ErrorOf(string response)
    {
        using JsonDocument doc = JsonDocument.Parse(response);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean(), response);
        return doc.RootElement.GetProperty("error").GetString()!;
    }

    // ==================== ping / state ====================

    [Fact]
    public async Task Ping_ReturnsOk()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"ping\"}");

        using JsonDocument doc = JsonDocument.Parse(responses[0]);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task State_ReturnsCameraZoomAndWindowCount()
    {
        _canvas.SetView(120, -60, 0.5);
        _canvas.SetWindow((IntPtr)42, 0, 0, 100, 100);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"state\"}");

        JsonElement data = DataOf(responses[0]);
        Assert.Equal(120, data.GetProperty("camX").GetDouble());
        Assert.Equal(-60, data.GetProperty("camY").GetDouble());
        Assert.Equal(0.5, data.GetProperty("zoom").GetDouble());
        Assert.Equal(1, data.GetProperty("windows").GetInt32());
    }

    // ==================== pan ====================

    [Fact]
    public async Task Pan_MovesTheCanvas()
    {
        _canvas.SetView(0, 0, 1);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        await ExchangeAsync(pipe, "{\"command\":\"pan\",\"args\":{\"dx\":100,\"dy\":50}}");

        Assert.Equal(-100, _canvas.CamX);
        Assert.Equal(-50, _canvas.CamY);
    }

    [Fact]
    public async Task Pan_WithMissingOrNonIntegerArgs_IsBadRequest()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"pan\"}",
            "{\"command\":\"pan\",\"args\":{\"dx\":1.5,\"dy\":0}}",
            "{\"command\":\"pan\",\"args\":{\"dx\":10}}");

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[1]));
        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[2]));
    }

    // ==================== protocol-level failures ====================

    [Fact]
    public async Task UnknownCommand_ReturnsUnknownCommandError()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"bogus\"}");

        Assert.Equal(IpcProtocol.UnknownCommand, ErrorOf(responses[0]));
    }

    [Fact]
    public async Task UnwiredCommands_ReturnNotImplemented()
    {
        // Step 25 wired the whole protocol surface, but each command still
        // gates on its own dependencies: a dispatcher built without the
        // step-25 services answers not_implemented, exactly like TrayApp
        // would if the EnableIpc-gated wiring never ran.
        string pipe = NewPipeName();
        using var server = new IpcServer(
            new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"screenshot\"}",
            "{\"command\":\"rules.reload\"}",
            "{\"command\":\"focus\"}",
            "{\"command\":\"move\",\"args\":{\"hwnd\":41,\"x\":1}}",
            "{\"command\":\"nudge\",\"args\":{\"direction\":\"right\"}}",
            "{\"command\":\"eco.status\"}",
            "{\"command\":\"eco.toggle\"}");

        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[1]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[2]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[3]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[4]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[5]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[6]));
    }

    [Fact]
    public async Task PortalCommands_WithoutAManager_ReturnNotImplemented()
    {
        // portal.add/portal.remove are wired (step 18), but only when the
        // dispatcher was handed a PortalManager — NewDispatcher() deliberately
        // leaves it null so this gating stays covered.
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"portal.add\",\"args\":{\"pid\":1}}",
            "{\"command\":\"portal.remove\"}");

        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[1]));
    }

    // ==================== eco.status / eco.toggle (step 20) ====================

    [Fact]
    public async Task EcoStatus_WithoutAService_ReturnsNotImplemented()
    {
        // The bare dispatcher (no eco) must answer not_implemented, exactly
        // like UnwiredCommands above; this one isolates the eco gating.
        string pipe = NewPipeName();
        using var server = new IpcServer(
            new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"eco.status\"}",
            "{\"command\":\"eco.toggle\"}");

        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[1]));
    }

    [Fact]
    public async Task EcoStatus_WithAService_ReportsConfigAndThrottledProcesses()
    {
        _config.EnableEcoQos = true;
        _config.EcoQosDelaySec = 1;
        _api.AddWindow((IntPtr)42, 0, 0, 100, 100, pid: 7, title: "App");
        _api.Processes[7] = ("app.exe", @"C:\app.exe");
        _canvas.SetWindow((IntPtr)42, -5000, -5000, 100, 100);

        _eco.Tick();                    // grace starts
        _clock.Advance(1000);
        _eco.Tick();                    // delay elapsed -> throttled

        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"eco.status\"}");
        JsonElement data = DataOf(responses[0]);

        Assert.True(data.GetProperty("enabled").GetBoolean());
        Assert.Equal(1, data.GetProperty("delaySec").GetInt32());
        Assert.False(data.GetProperty("lowerPriority").GetBoolean());
        Assert.Equal(new uint[] { 7 },
            data.GetProperty("throttled").EnumerateArray().Select(e => e.GetUInt32()));
        Assert.Contains((7u, true), _throttleApi.ThrottleCalls);
    }

    [Fact]
    public async Task EcoToggle_FlipsTheFlagAndReportsTheNewState()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"eco.status\"}",
            "{\"command\":\"eco.toggle\"}",
            "{\"command\":\"eco.status\"}",
            "{\"command\":\"eco.toggle\"}");

        // All four exchanges run before any assertion, so only the FINAL
        // config state is directly observable; the intermediate flip is
        // proven by the status responses.
        Assert.False(DataOf(responses[0]).GetProperty("enabled").GetBoolean());
        Assert.True(DataOf(responses[1]).GetProperty("enabled").GetBoolean());
        Assert.True(DataOf(responses[2]).GetProperty("enabled").GetBoolean());
        Assert.False(DataOf(responses[3]).GetProperty("enabled").GetBoolean());
        Assert.False(_config.EnableEcoQos);
    }

    // ==================== workspace scenes (step 22) ====================

    [Fact]
    public async Task SceneCommands_WithoutAService_ReturnNotImplemented()
    {
        // The bare dispatcher (no scene service) must answer not_implemented,
        // exactly like UnwiredCommands above; this one isolates the gating.
        string pipe = NewPipeName();
        using var server = new IpcServer(
            new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"scene.save\",\"args\":{\"name\":\"Work\"}}",
            "{\"command\":\"scene.load\",\"args\":{\"name\":\"Work\"}}",
            "{\"command\":\"scene.list\"}",
            "{\"command\":\"scene.delete\",\"args\":{\"name\":\"Work\"}}");

        foreach (string response in responses)
            Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(response));
    }

    [Fact]
    public async Task SceneSave_List_Delete_RoundTrip()
    {
        _api.AddWindow((IntPtr)42, 100, 100, 300, 200, pid: 7, title: "App");
        _api.Processes[7] = ("app.exe", @"C:\app.exe");
        _canvas.SetWindow((IntPtr)42, 100, 100, 300, 200);

        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"scene.save\",\"args\":{\"name\":\"Work\"}}",
            "{\"command\":\"scene.list\"}",
            "{\"command\":\"scene.delete\",\"args\":{\"name\":\"Work\"}}",
            "{\"command\":\"scene.list\"}",
            "{\"command\":\"scene.delete\",\"args\":{\"name\":\"Work\"}}");

        Assert.True(JsonDocument.Parse(responses[0]).RootElement.GetProperty("ok").GetBoolean());

        JsonElement rows = DataOf(responses[1]);
        JsonElement row = Assert.Single(rows.EnumerateArray().ToList());
        Assert.Equal("Work", row.GetProperty("name").GetString());
        Assert.Equal(1, row.GetProperty("windows").GetInt32());

        Assert.True(JsonDocument.Parse(responses[2]).RootElement.GetProperty("ok").GetBoolean());
        Assert.Empty(DataOf(responses[3]).EnumerateArray());
        // Deleting a name that is already gone is a miss, not a crash.
        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[4]));
    }

    [Fact]
    public async Task SceneLoad_RestoresTheSavedLayoutAndCamera()
    {
        _api.AddWindow((IntPtr)51, 100, 100, 300, 200, pid: 9, title: "Doc");
        _api.Processes[9] = ("doc.exe", @"C:\doc.exe");
        _canvas.SetWindow((IntPtr)51, 100, 100, 300, 200);
        _canvas.SetView(5, 6, 1.0);

        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] saved = await ExchangeAsync(pipe,
            "{\"command\":\"scene.save\",\"args\":{\"name\":\"Work\"}}");
        Assert.True(JsonDocument.Parse(saved[0]).RootElement.GetProperty("ok").GetBoolean());

        // Drift the layout away, then replay the scene through the pipe.
        _canvas.SetWindow((IntPtr)51, 900, 900, 300, 200);
        _canvas.SetView(-50, -60, 1.0);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"scene.load\",\"args\":{\"name\":\"Work\"}}",
            "{\"command\":\"scene.load\",\"args\":{\"name\":\"Nope\"}}");

        Assert.True(JsonDocument.Parse(responses[0]).RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[1]));

        WorldRect restored = _canvas.Windows[(IntPtr)51];
        Assert.Equal(100, restored.X);
        Assert.Equal(100, restored.Y);
        Assert.Equal(5, _canvas.CamX);
        Assert.Equal(6, _canvas.CamY);
    }

    [Fact]
    public async Task SceneCommands_BadArgs_ReturnBadRequest()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"scene.save\"}",
            "{\"command\":\"scene.save\",\"args\":{\"name\":\"   \"}}",
            "{\"command\":\"scene.load\",\"args\":{\"name\":42}}",
            "{\"command\":\"scene.delete\",\"args\":{\"name\":\"\"}}");

        foreach (string response in responses)
            Assert.Equal(IpcProtocol.BadRequest, ErrorOf(response));
    }

    [Fact]
    public async Task MalformedLine_ReturnsBadRequestAndTheConnectionSurvives()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "not json",
            "{\"command\":\"ping\"}");

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
        using JsonDocument doc = JsonDocument.Parse(responses[1]);
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
    }

    // ==================== bookmarks ====================

    [Fact]
    public async Task BookmarkSet_ThenGet_RoundTripsThroughTheStore()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"bookmark.set\",\"args\":{\"slot\":3,\"name\":\"Work\",\"x\":800,\"y\":600,\"zoom\":1.5}}",
            "{\"command\":\"bookmark.get\",\"args\":{\"slot\":3}}");

        using (JsonDocument set = JsonDocument.Parse(responses[0]))
            Assert.True(set.RootElement.GetProperty("ok").GetBoolean());
        JsonElement data = DataOf(responses[1]);
        Assert.Equal("Work", data.GetProperty("name").GetString());
        Assert.Equal(800, data.GetProperty("x").GetDouble());
        Assert.Equal(600, data.GetProperty("y").GetDouble());
        Assert.Equal(1.5, data.GetProperty("zoom").GetDouble());
    }

    [Fact]
    public async Task BookmarkGet_MissingSlot_ReturnsNotFound()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"bookmark.get\",\"args\":{\"slot\":9}}");

        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[0]));
    }

    [Fact]
    public async Task BookmarkJump_MovesTheCameraToTheBookmark()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"bookmark.set\",\"args\":{\"slot\":5,\"x\":800,\"y\":600,\"zoom\":1}}",
            "{\"command\":\"bookmark.jump\",\"args\":{\"slot\":5}}");

        using (JsonDocument set = JsonDocument.Parse(responses[0]))
            Assert.True(set.RootElement.GetProperty("ok").GetBoolean());
        using JsonDocument jump = JsonDocument.Parse(responses[1]);
        Assert.True(jump.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(800, _canvas.CamX);
        Assert.Equal(600, _canvas.CamY);
    }

    [Fact]
    public async Task BookmarkSet_WithoutCoordinates_DefaultsToTheCurrentCamera()
    {
        _canvas.SetView(40, 20, 1);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        await ExchangeAsync(pipe, "{\"command\":\"bookmark.set\",\"args\":{\"slot\":2}}");
        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"bookmark.get\",\"args\":{\"slot\":2}}");

        JsonElement data = DataOf(responses[0]);
        Assert.Equal("Bookmark 2", data.GetProperty("name").GetString());
        Assert.Equal(40, data.GetProperty("x").GetDouble());
        Assert.Equal(20, data.GetProperty("y").GetDouble());
        Assert.Equal(1, data.GetProperty("zoom").GetDouble());
    }

    [Theory]
    [InlineData("{\"command\":\"bookmark.jump\"}")]
    [InlineData("{\"command\":\"bookmark.set\",\"args\":{\"slot\":0}}")]
    [InlineData("{\"command\":\"bookmark.set\",\"args\":{\"slot\":12}}")]
    [InlineData("{\"command\":\"bookmark.set\",\"args\":{\"slot\":\"3\"}}")]
    public async Task Bookmark_CommandsWithBadSlots_AreBadRequest(string line)
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    [Fact]
    public async Task BookmarkSet_WithNonNumericCoordinates_IsBadRequest()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"bookmark.set\",\"args\":{\"slot\":1,\"x\":\"left\"}}");

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    // ==================== suspend / restore (7.2) ====================

    [Fact]
    public async Task Suspend_FrontTrackedWindow_RecordsAnEntryAndClosesIt()
    {
        _api.AddWindow((IntPtr)11, 10, 20, 300, 200, pid: 55, title: "Docs");
        _api.ExePaths[55] = @"C:\Apps\docs.exe";
        _api.ForegroundWindow = (IntPtr)11;
        _canvas.SetWindow((IntPtr)11, 0, 0, 100, 100);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"suspend\"}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains((IntPtr)11, _api.ClosedWindows);
        SuspendedWindowEntry entry = Assert.Single(_suspend.Entries);
        Assert.Equal(55, entry.Pid);
        Assert.Equal(@"C:\Apps\docs.exe", entry.ExePath);
        Assert.Equal("Docs", entry.Title);
        Assert.Equal(new WindowRect(10, 20, 300, 200), entry.Rect);
    }

    [Fact]
    public async Task Suspend_ForegroundNotTracked_ReturnsNotFound()
    {
        _api.AddWindow((IntPtr)11, 0, 0, 100, 100, title: "Untracked");
        _api.ForegroundWindow = (IntPtr)11;
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"suspend\"}");

        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[0]));
        Assert.Empty(_suspend.Entries);
    }

    [Fact]
    public async Task Restore_WithPid_RelaunchesTheExeAndRekeysTheEntry()
    {
        string exe = Path.Combine(_tempDir, "app.exe");
        File.WriteAllBytes(exe, new byte[] { 0 });
        _sessions.Add(new SuspendedWindowEntry(77, exe, "App", new WindowRect(1, 2, 3, 4)));
        _launcher.Pids.Enqueue(600u);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"restore\",\"args\":{\"pid\":77}}");

        JsonElement data = DataOf(responses[0]);
        Assert.Equal(1, data.GetProperty("restored").GetInt32());
        Assert.Equal(new[] { exe }, _launcher.Launched);
        SuspendedWindowEntry entry = Assert.Single(_suspend.Entries);
        Assert.Equal(600, entry.Pid);
    }

    [Fact]
    public async Task Restore_UnknownPid_ReturnsNotFound()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"restore\",\"args\":{\"pid\":999}}");

        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[0]));
    }

    [Theory]
    [InlineData("{\"command\":\"restore\",\"args\":{\"pid\":\"seven\"}}")]
    [InlineData("{\"command\":\"restore\",\"args\":{\"pid\":1.5}}")]
    public async Task Restore_NonIntegerPid_IsBadRequest(string line)
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    [Fact]
    public async Task Restore_WithoutPid_RestoresEveryEntryAndDropsTheUnlaunchable()
    {
        string exe = Path.Combine(_tempDir, "app.exe");
        File.WriteAllBytes(exe, new byte[] { 0 });
        _sessions.Add(new SuspendedWindowEntry(77, exe, "App", new WindowRect(0, 0, 1, 1)));
        _sessions.Add(new SuspendedWindowEntry(78, Path.Combine(_tempDir, "gone.exe"),
            "Gone", new WindowRect(0, 0, 1, 1)));
        _launcher.Pids.Enqueue(601u);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"restore\"}");

        JsonElement data = DataOf(responses[0]);
        Assert.Equal(1, data.GetProperty("restored").GetInt32());
        Assert.Equal(new[] { exe }, _launcher.Launched);
        SuspendedWindowEntry entry = Assert.Single(_suspend.Entries);
        Assert.Equal(601, entry.Pid);
    }

    // ==================== focus (step 25) ====================

    [Fact]
    public async Task Focus_ByHwnd_BringTheHandleToTheForeground()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"focus\",\"args\":{\"hwnd\":41}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(new[] { (IntPtr)41 }, _focused);
    }

    [Fact]
    public async Task Focus_ByPid_PrefersTheTrackedWindow()
    {
        _api.AddWindow((IntPtr)41, 0, 0, 100, 100, pid: 55);
        _canvas.SetWindow((IntPtr)41, 0, 0, 100, 100);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"focus\",\"args\":{\"pid\":55}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(new[] { (IntPtr)41 }, _focused);
    }

    [Fact]
    public async Task Focus_ByPid_FallsBackToTheFirstManageableWindow()
    {
        _api.AddWindow((IntPtr)8, 0, 0, 100, 100, pid: 66);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"focus\",\"args\":{\"pid\":66}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(new[] { (IntPtr)8 }, _focused);
    }

    [Fact]
    public async Task Focus_UnknownPid_ReturnsNotFound()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"focus\",\"args\":{\"pid\":77}}");

        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[0]));
        Assert.Empty(_focused);
    }

    [Theory]
    [InlineData("{\"command\":\"focus\"}")]
    [InlineData("{\"command\":\"focus\",\"args\":{\"hwnd\":0}}")]
    [InlineData("{\"command\":\"focus\",\"args\":{\"hwnd\":\"41\"}}")]
    [InlineData("{\"command\":\"focus\",\"args\":{\"pid\":-1}}")]
    [InlineData("{\"command\":\"focus\",\"args\":{\"pid\":1.5}}")]
    public async Task Focus_BadTargetShape_IsBadRequest(string line)
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    // ==================== move / resize (step 25) ====================

    [Fact]
    public async Task Move_UpdatesTheGivenCoordinatesAndKeepsTheRest()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 100, 100, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"move\",\"args\":{\"hwnd\":41,\"x\":500}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var r = _canvas.Windows[(IntPtr)41];
        Assert.Equal(500, r.X);
        Assert.Equal(100, r.Y);
        Assert.Equal(400, r.W);
        Assert.Equal(300, r.H);
    }

    [Theory]
    [InlineData("{\"command\":\"move\"}")]
    [InlineData("{\"command\":\"move\",\"args\":{\"x\":10}}")]
    [InlineData("{\"command\":\"move\",\"args\":{\"hwnd\":41,\"x\":\"left\"}}")]
    public async Task Move_WithoutAUsableTargetOrWithBadArgs_IsBadRequest(string line)
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 0, 0, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    [Fact]
    public async Task Move_UntrackedOrPinnedWindow_ReturnsNotFound()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 0, 0, 400, 300);
        _canvas.SetPinnedToScreen((IntPtr)41, true);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"move\",\"args\":{\"hwnd\":41,\"x\":10}}",
            "{\"command\":\"move\",\"args\":{\"hwnd\":99,\"x\":10}}");

        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[1]));
        var r = _canvas.Windows[(IntPtr)41];
        Assert.Equal(0, r.X);
    }

    [Fact]
    public async Task Resize_ClampsToTheCanvasMinimum()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 100, 100, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"resize\",\"args\":{\"hwnd\":41,\"w\":800,\"h\":600}}",
            "{\"command\":\"resize\",\"args\":{\"hwnd\":41,\"w\":10,\"h\":10}}");

        Assert.All(responses, r =>
        {
            using JsonDocument ok = JsonDocument.Parse(r);
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        });
        var r = _canvas.Windows[(IntPtr)41];
        Assert.Equal(100, r.X);
        Assert.Equal(100, r.Y);
        Assert.Equal(200, r.W);
        Assert.Equal(100, r.H);
    }

    [Fact]
    public async Task Resize_OmittedDimensionsKeepTheCurrentSize()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 0, 0, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"resize\",\"args\":{\"hwnd\":41,\"w\":800}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var r = _canvas.Windows[(IntPtr)41];
        Assert.Equal(800, r.W);
        Assert.Equal(300, r.H);
    }

    [Fact]
    public async Task Resize_NonNumericSize_IsBadRequest()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 0, 0, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"resize\",\"args\":{\"hwnd\":41,\"w\":\"wide\"}}");

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    // ==================== fit / fill / fullscreen (step 25) ====================

    [Fact]
    public async Task Fit_SnapsToTheWorkingAreaAndTheSecondCallRestores()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 100, 100, 800, 600);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"fit\",\"args\":{\"hwnd\":41}}");
        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var fitted = _canvas.Windows[(IntPtr)41];
        Assert.Equal(0, fitted.X);
        Assert.Equal(0, fitted.Y);
        Assert.Equal(1920, fitted.W);
        Assert.Equal(1040, fitted.H);

        string[] restore = await ExchangeAsync(pipe,
            "{\"command\":\"fit\",\"args\":{\"hwnd\":41}}");
        using (JsonDocument ok = JsonDocument.Parse(restore[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var restored = _canvas.Windows[(IntPtr)41];
        Assert.Equal(100, restored.X);
        Assert.Equal(100, restored.Y);
        Assert.Equal(800, restored.W);
        Assert.Equal(600, restored.H);
    }

    [Fact]
    public async Task Fit_WithoutTarget_UsesTheFrontMostTrackedWindow()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 0, 0, 400, 300);
        _canvas.SetWindow((IntPtr)42, 500, 500, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"fit\"}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        // 42 registered last, so it carries the higher Z-order stamp.
        Assert.Equal(1920, _canvas.Windows[(IntPtr)42].W);
        Assert.Equal(400, _canvas.Windows[(IntPtr)41].W);
    }

    [Fact]
    public async Task Fill_ExpandsIntoTheFreeRectAndTheSecondCallRestores()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 100, 100, 800, 600);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"fill\",\"args\":{\"hwnd\":41}}");
        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var filled = _canvas.Windows[(IntPtr)41];
        // No neighbours on the monitor, so the free rect is the whole
        // working area (FakeScreens: 1920x1040).
        Assert.Equal(0, filled.X);
        Assert.Equal(0, filled.Y);
        Assert.Equal(1920, filled.W);
        Assert.Equal(1040, filled.H);

        string[] restore = await ExchangeAsync(pipe,
            "{\"command\":\"fill\",\"args\":{\"hwnd\":41}}");
        using (JsonDocument ok = JsonDocument.Parse(restore[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var restored = _canvas.Windows[(IntPtr)41];
        Assert.Equal(100, restored.X);
        Assert.Equal(100, restored.Y);
        Assert.Equal(800, restored.W);
        Assert.Equal(600, restored.H);
    }

    [Fact]
    public async Task Fullscreen_IsARetiredAliasOfFit()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 100, 100, 800, 600);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"fullscreen\",\"args\":{\"hwnd\":41}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var r = _canvas.Windows[(IntPtr)41];
        Assert.Equal(0, r.X);
        Assert.Equal(1920, r.W);
        Assert.Equal(1040, r.H);
    }

    // ==================== nudge (step 25) ====================

    [Fact]
    public async Task Nudge_MovesTheWindowByTheFortyPixelStep()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 100, 100, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"nudge\",\"args\":{\"hwnd\":41,\"direction\":\"RIGHT\"}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        var r = _canvas.Windows[(IntPtr)41];
        Assert.Equal(140, r.X);
        Assert.Equal(100, r.Y);
    }

    [Fact]
    public async Task Nudge_WithoutTarget_UsesTheFrontMostTrackedWindow()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 0, 0, 400, 300);
        _canvas.SetWindow((IntPtr)42, 500, 500, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"nudge\",\"args\":{\"direction\":\"down\"}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(540, _canvas.Windows[(IntPtr)42].Y);
        Assert.Equal(0, _canvas.Windows[(IntPtr)41].Y);
    }

    [Theory]
    [InlineData("{\"command\":\"nudge\",\"args\":{\"hwnd\":41}}")]
    [InlineData("{\"command\":\"nudge\",\"args\":{\"hwnd\":41,\"direction\":\"sideways\"}}")]
    public async Task Nudge_BadDirection_IsBadRequest(string line)
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 0, 0, 400, 300);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    // ==================== zoom / camera.set (step 25) ====================

    [Fact]
    public async Task Zoom_KeepsTheViewportCentreFixed()
    {
        _canvas.SetView(0, 0, 1);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"zoom\",\"args\":{\"level\":0.5}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        // Working area 1920x1040: centre (960, 520) must stay the centre.
        Assert.Equal(-960, _canvas.CamX);
        Assert.Equal(-520, _canvas.CamY);
        Assert.Equal(0.5, _canvas.Zoom);
    }

    [Fact]
    public async Task Zoom_ClampsToTheRangeAndIgnoresTinyDeltas()
    {
        _canvas.SetView(0, 0, 1);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"zoom\",\"args\":{\"level\":2}}");

        // 2 clamps to 1.0 — the current level — so nothing moves.
        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(0, _canvas.CamX);
        Assert.Equal(0, _canvas.CamY);
        Assert.Equal(1, _canvas.Zoom);

        string[] tiny = await ExchangeAsync(pipe,
            "{\"command\":\"zoom\",\"args\":{\"level\":0.001}}");
        using (JsonDocument ok = JsonDocument.Parse(tiny[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(0.05, _canvas.Zoom);
        Assert.Equal(-18240, _canvas.CamX);
        Assert.Equal(-9880, _canvas.CamY);
    }

    [Theory]
    [InlineData("{\"command\":\"zoom\"}")]
    [InlineData("{\"command\":\"zoom\",\"args\":{\"level\":\"in\"}}")]
    public async Task Zoom_BadLevel_IsBadRequest(string line)
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    [Fact]
    public async Task CameraSet_MovesTheCameraAndDefaultsTheZoom()
    {
        _canvas.SetView(0, 0, 1);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"camera.set\",\"args\":{\"x\":300,\"y\":200}}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(300, _canvas.CamX);
        Assert.Equal(200, _canvas.CamY);
        Assert.Equal(1, _canvas.Zoom);

        string[] withZoom = await ExchangeAsync(pipe,
            "{\"command\":\"camera.set\",\"args\":{\"x\":0,\"y\":0,\"zoom\":0.5}}");
        using (JsonDocument ok = JsonDocument.Parse(withZoom[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(0, _canvas.CamX);
        Assert.Equal(0, _canvas.CamY);
        Assert.Equal(0.5, _canvas.Zoom);
    }

    [Theory]
    [InlineData("{\"command\":\"camera.set\",\"args\":{\"y\":1}}")]
    [InlineData("{\"command\":\"camera.set\",\"args\":{\"x\":\"far\",\"y\":1}}")]
    [InlineData("{\"command\":\"camera.set\",\"args\":{\"x\":1,\"y\":1,\"zoom\":\"far\"}}")]
    public async Task CameraSet_BadArgs_IsBadRequest(string line)
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    // ==================== bookmark.move (step 25) ====================

    [Fact]
    public async Task BookmarkMove_KeepsTheNameAndMovesTheCoordinates()
    {
        _canvas.SetView(40, 20, 0.5);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"bookmark.set\",\"args\":{\"slot\":3,\"name\":\"Docs\",\"x\":100,\"y\":50,\"zoom\":1}}",
            "{\"command\":\"bookmark.move\",\"args\":{\"slot\":3,\"x\":400,\"y\":350}}",
            "{\"command\":\"bookmark.get\",\"args\":{\"slot\":3}}");

        using (JsonDocument set = JsonDocument.Parse(responses[0]))
            Assert.True(set.RootElement.GetProperty("ok").GetBoolean());
        using (JsonDocument move = JsonDocument.Parse(responses[1]))
            Assert.True(move.RootElement.GetProperty("ok").GetBoolean());
        JsonElement data = DataOf(responses[2]);
        Assert.Equal("Docs", data.GetProperty("name").GetString());
        Assert.Equal(400, data.GetProperty("x").GetDouble());
        Assert.Equal(350, data.GetProperty("y").GetDouble());
        // The omitted zoom keeps the current camera level, not the old 1.
        Assert.Equal(0.5, data.GetProperty("zoom").GetDouble());
    }

    [Fact]
    public async Task BookmarkMove_MissingBookmark_ReturnsNotFound()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"bookmark.move\",\"args\":{\"slot\":4,\"x\":10,\"y\":10}}");

        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[0]));
    }

    [Theory]
    [InlineData("{\"command\":\"bookmark.move\"}")]
    [InlineData("{\"command\":\"bookmark.move\",\"args\":{\"slot\":12,\"x\":1}}")]
    [InlineData("{\"command\":\"bookmark.move\",\"args\":{\"slot\":1,\"x\":\"left\"}}")]
    public async Task BookmarkMove_BadArgs_IsBadRequest(string line)
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, line);

        Assert.Equal(IpcProtocol.BadRequest, ErrorOf(responses[0]));
    }

    // ==================== rules.reload (step 25) ====================

    [Fact]
    public async Task RulesReload_CallsTheInputRouter()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe, "{\"command\":\"rules.reload\"}");

        using (JsonDocument ok = JsonDocument.Parse(responses[0]))
            Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(1, _input.ReloadWindowRulesCalls);
    }

    // ==================== screenshot (step 25) ====================

    [Fact]
    public async Task Screenshot_WritesTheCapturedBytesNextToTheSessionSnapshots()
    {
        _canvas.SetWindow((IntPtr)41, 0, 0, 100, 100);
        _capture.Results[(IntPtr)41] = new byte[] { 1, 2, 3 };
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"screenshot\",\"args\":{\"hwnd\":41}}");

        JsonElement data = DataOf(responses[0]);
        string path = data.GetProperty("path").GetString()!;
        Assert.Equal(_tempDir, Path.GetDirectoryName(path));
        Assert.StartsWith("ipc-41-", Path.GetFileName(path));
        Assert.EndsWith(".png", path);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task Screenshot_CaptureRefuses_ReturnsNotFound()
    {
        _canvas.SetWindow((IntPtr)41, 0, 0, 100, 100);
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"screenshot\",\"args\":{\"hwnd\":41}}",
            "{\"command\":\"screenshot\",\"args\":{\"pid\":77}}");

        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.NotFound, ErrorOf(responses[1]));
    }

    // ==================== connection handling ====================

    [Fact]
    public async Task MultipleRequests_OnOneConnection_AnswerInOrder()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"ping\"}",
            "{\"command\":\"state\"}",
            "{\"command\":\"bogus\"}");

        using (JsonDocument ping = JsonDocument.Parse(responses[0]))
            Assert.True(ping.RootElement.GetProperty("ok").GetBoolean());
        using (JsonDocument state = JsonDocument.Parse(responses[1]))
            Assert.True(state.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(IpcProtocol.UnknownCommand, ErrorOf(responses[2]));
    }

    [Fact]
    public async Task Server_AcceptsSequentialConnections()
    {
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        await ExchangeAsync(pipe, "{\"command\":\"ping\"}");
        await ExchangeAsync(pipe, "{\"command\":\"ping\"}");
    }
}