using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// --msg client mode: pure request-line building plus end-to-end runs
/// against a real IpcServer on a unique pipe, with stdout/stderr captured —
/// exactly how Program.Main drives it.
/// </summary>
public sealed class MsgClientTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "msg_client_tests_" + Guid.NewGuid().ToString("N"));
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
    private readonly SuspendService _suspend;
    private readonly CanvasNavigator _navigator;
    private readonly List<IntPtr> _focused = new();

    public MsgClientTests()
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
            _sessions, new FakeSnapshotCapture(), new FakeProcessLauncher(), _config);
    }

    public void Dispose()
    {
        _workspaces.Dispose();
        _navigator.Dispose();
        _wm.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    // Step-25 wiring, minus the snapshot capture: the existing
    // Run_UnwiredCommand test relies on screenshot staying unwired here.
    private IpcDispatcher NewDispatcher() => new(_canvas, _workspaces, _positions, _suspend,
        windows: _wm, navigator: _navigator, api: _api, input: _input,
        setForeground: h => _focused.Add(h), snapshotsDir: _tempDir);

    private static (string Stdout, string Stderr, int ExitCode) Run(string pipeName, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        int code = MsgClient.Run(args, stdout, stderr, pipeName);
        return (stdout.ToString(), stderr.ToString(), code);
    }

    // ==================== TryRun gating ====================

    [Fact]
    public void TryRun_OnlyFiresOnTheMsgFlag()
    {
        Assert.False(MsgClient.TryRun(Array.Empty<string>()));
        Assert.False(MsgClient.TryRun(new[] { "--other" }));
        Assert.False(MsgClient.TryRun(new[] { "ping" }));
    }

    // ==================== Request-line building ====================

    [Fact]
    public void TryBuildRequestLine_CommandOnly()
    {
        Assert.True(MsgClient.TryBuildRequestLine(new[] { "ping" }, out string? line, out string? error));
        Assert.Null(error);
        Assert.Equal("{\"command\":\"ping\"}", line);
    }

    [Fact]
    public void TryBuildRequestLine_WithJsonArgs()
    {
        bool ok = MsgClient.TryBuildRequestLine(
            new[] { "pan", "{\"dx\":100,\"dy\":50}" }, out string? line, out _);

        Assert.True(ok);
        Assert.Equal("{\"command\":\"pan\",\"args\":{\"dx\":100,\"dy\":50}}", line);
    }

    [Theory]
    [InlineData("{bad json")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData("5")]
    public void TryBuildRequestLine_MalformedOrNonObjectArgs_Fails(string jsonArgs)
    {
        Assert.False(MsgClient.TryBuildRequestLine(new[] { "pan", jsonArgs }, out string? line, out string? error));
        Assert.Null(line);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void TryBuildRequestLine_WrongArgumentCount_Fails()
    {
        Assert.False(MsgClient.TryBuildRequestLine(Array.Empty<string>(),
            out string? line, out string? error));
        Assert.Null(line);
        Assert.Contains("Usage", error);

        Assert.False(MsgClient.TryBuildRequestLine(new[] { "pan", "{}", "extra" },
            out line, out error));
        Assert.Null(line);
        Assert.Contains("Usage", error);
    }

    // ==================== End-to-end through a real pipe ====================

    [Fact]
    public void Run_Ping_PrintsOkAndExitsZero()
    {
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        (string stdout, string stderr, int code) = Run(pipe, "--msg", "ping");

        Assert.Equal(0, code);
        Assert.Contains("\"ok\":true", stdout);
        Assert.Equal("", stderr);
    }

    [Fact]
    public void Run_UnknownCommand_PrintsServerErrorAndExitsOne()
    {
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        (string stdout, _, int code) = Run(pipe, "--msg", "bogus");

        Assert.Equal(1, code);
        Assert.Contains(IpcProtocol.UnknownCommand, stdout);
    }

    [Fact]
    public void Run_UnwiredCommand_ExitsOne()
    {
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        (_, _, int code) = Run(pipe, "--msg", "screenshot");

        Assert.Equal(1, code);
    }

    [Fact]
    public void Run_PanWithArgs_MovesTheCanvasAndExitsZero()
    {
        _canvas.SetView(0, 0, 1);
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        (_, _, int code) = Run(pipe, "--msg", "pan", "{\"dx\":100,\"dy\":50}");

        Assert.Equal(0, code);
        Assert.Equal(-100, _canvas.CamX);
        Assert.Equal(-50, _canvas.CamY);
    }

    [Fact]
    public void Run_BookmarkSetThenJump_MovesTheCameraAndExitsZero()
    {
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(new IpcDispatcher(_canvas, _workspaces, _positions, _suspend), pipe);

        (_, _, int setCode) = Run(pipe, "--msg", "bookmark.set",
            "{\"slot\":7,\"name\":\"Docs\",\"x\":300,\"y\":200,\"zoom\":1}");
        (_, _, int jumpCode) = Run(pipe, "--msg", "bookmark.jump", "{\"slot\":7}");

        Assert.Equal(0, setCode);
        Assert.Equal(0, jumpCode);
        Assert.Equal(300, _canvas.CamX);
        Assert.Equal(200, _canvas.CamY);
    }

    [Fact]
    public void Run_NoServerRunning_ExitsTwo()
    {
        string pipe = "CWC_Msg_Missing_" + Guid.NewGuid().ToString("N");

        (string stdout, string stderr, int code) = Run(pipe, "--msg", "ping");

        Assert.Equal(2, code);
        Assert.Equal("", stdout);
        Assert.Contains(pipe, stderr);
    }

    [Fact]
    public void Run_ArgumentErrors_ExitsTwoWithoutConnecting()
    {
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");

        foreach (string[] args in new[]
        {
            new[] { "--msg" },
            new[] { "--msg", "pan", "{bad" },
            new[] { "--msg", "pan", "[1]" },
        })
        {
            (string stdout, string stderr, int code) = Run(pipe, args);
            Assert.Equal(2, code);
            Assert.Equal("", stdout);
            Assert.NotEqual("", stderr);
        }
    }

    // ==================== step-25 commands through the CLI ====================

    [Fact]
    public void Run_MoveWithValidArgs_ExitsZeroAndMovesTheWindow()
    {
        _canvas.SetView(0, 0, 1);
        _canvas.SetWindow((IntPtr)41, 100, 100, 400, 300);
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(NewDispatcher(), pipe);

        (string stdout, string stderr, int code) = Run(pipe, "--msg", "move",
            "{\"hwnd\":41,\"x\":500,\"y\":250}");

        Assert.Equal(0, code);
        Assert.Contains("\"ok\":true", stdout);
        Assert.Equal("", stderr);
        Assert.Equal(500, _canvas.Windows[(IntPtr)41].X);
        Assert.Equal(250, _canvas.Windows[(IntPtr)41].Y);
    }

    [Fact]
    public void Run_NudgeWithBadDirection_PrintsServerErrorAndExitsOne()
    {
        string pipe = "CWC_Msg_" + Guid.NewGuid().ToString("N");
        using var server = new IpcServer(NewDispatcher(), pipe);

        (string stdout, string stderr, int code) = Run(pipe, "--msg", "nudge",
            "{\"direction\":\"sideways\"}");

        Assert.Equal(1, code);
        Assert.Contains(IpcProtocol.BadRequest, stdout);
        Assert.Equal("", stderr);
    }
}