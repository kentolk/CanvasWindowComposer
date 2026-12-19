using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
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

    public IpcServerTests()
    {
        Directory.CreateDirectory(_tempDir);
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock, _vds,
            useAsyncProjection: false);
        _positions = new WindowPositionStore(_tempDir);
        _workspaces = new WorkspaceManager(_canvas, _wm, _input, _screens, _config,
            positions: _positions);
        _sessions = new SessionStore(_tempDir);
        _suspend = new SuspendService(_canvas, _api, new TrackedWindowMetadata(), null,
            _sessions, _capture, _launcher, _config);
    }

    public void Dispose()
    {
        _workspaces.Dispose();
        _wm.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    private IpcDispatcher NewDispatcher() => new(_canvas, _workspaces, _positions, _suspend);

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
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        // suspend/restore became wired in 7.2 — the remaining not-implemented
        // commands stand in for the whole unwired set.
        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"screenshot\"}",
            "{\"command\":\"rules.reload\"}",
            "{\"command\":\"focus\"}");

        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[1]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[2]));
    }

    [Fact]
    public async Task PortalCommands_WithoutAManager_ReturnNotImplemented()
    {
        // portal.add/portal.remove are wired (step 18), but only when the
        // dispatcher was handed a PortalManager — the 4-arg construction in
        // NewDispatcher() leaves it null.
        string pipe = NewPipeName();
        using var server = new IpcServer(NewDispatcher(), pipe);

        string[] responses = await ExchangeAsync(pipe,
            "{\"command\":\"portal.add\",\"args\":{\"pid\":1}}",
            "{\"command\":\"portal.remove\"}");

        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[0]));
        Assert.Equal(IpcProtocol.NotImplemented, ErrorOf(responses[1]));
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