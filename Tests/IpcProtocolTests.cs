using System.Text.Json;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

public class IpcProtocolTests
{
    // ==================== ParseRequest: valid lines ====================

    [Fact]
    public void ParseRequest_MinimalCommand_ParsesWithNullArgs()
    {
        IpcRequest? request = IpcProtocol.ParseRequest("{\"command\":\"ping\"}");

        Assert.NotNull(request);
        Assert.Equal("ping", request!.Command);
        Assert.Null(request.Args);
    }

    [Fact]
    public void ParseRequest_WithArgs_PreservesTheArgObject()
    {
        IpcRequest? request = IpcProtocol.ParseRequest("{\"command\":\"pan\",\"args\":{\"dx\":10,\"dy\":-5}}");

        Assert.NotNull(request);
        Assert.Equal("pan", request!.Command);
        Assert.True(request.Args.HasValue);
        Assert.Equal(10, request.Args!.Value.GetProperty("dx").GetInt32());
        Assert.Equal(-5, request.Args.Value.GetProperty("dy").GetInt32());
    }

    [Fact]
    public void ParseRequest_NdjsonLineWithTrailingNewline_IsAccepted()
    {
        IpcRequest? request = IpcProtocol.ParseRequest("{\"command\":\"state\"}\n");

        Assert.NotNull(request);
        Assert.Equal("state", request!.Command);
    }

    [Fact]
    public void ParseRequest_PropertyNamesAreCaseInsensitive()
    {
        IpcRequest? request = IpcProtocol.ParseRequest("{\"Command\":\"focus\",\"Args\":{\"hwnd\":42}}");

        Assert.NotNull(request);
        Assert.Equal("focus", request!.Command);
        Assert.Equal(42, request.Args!.Value.GetProperty("hwnd").GetInt32());
    }

    [Fact]
    public void ParseRequest_UnknownPropertyNames_AreIgnored()
    {
        IpcRequest? request = IpcProtocol.ParseRequest("{\"command\":\"ping\",\"id\":7}");

        Assert.NotNull(request);
        Assert.Equal("ping", request!.Command);
    }

    // ==================== ParseRequest: validation failures ====================

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ParseRequest_MissingLine_FailsWithBadRequest(string? line)
    {
        Assert.False(IpcProtocol.TryParse(line, out IpcRequest? request, out string? error));
        Assert.Null(request);
        Assert.Equal(IpcProtocol.BadRequest, error);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{")]
    [InlineData("[1,2]")]
    [InlineData("\"str\"")]
    [InlineData("123")]
    [InlineData("{\"command\":\"ping\",\"args\":")]
    public void ParseRequest_MalformedLine_NeverThrowsAndFailsWithBadRequest(string line)
    {
        Assert.False(IpcProtocol.TryParse(line, out IpcRequest? request, out string? error));
        Assert.Null(request);
        Assert.Equal(IpcProtocol.BadRequest, error);
    }

    [Fact]
    public void ParseRequest_MissingCommand_FailsWithBadRequest()
    {
        Assert.False(IpcProtocol.TryParse("{\"args\":{}}", out _, out string? error));
        Assert.Equal(IpcProtocol.BadRequest, error);
    }

    [Fact]
    public void ParseRequest_NonStringCommand_FailsWithBadRequest()
    {
        Assert.False(IpcProtocol.TryParse("{\"command\":5}", out _, out string? error));
        Assert.Equal(IpcProtocol.BadRequest, error);
    }

    [Theory]
    [InlineData("{\"command\":\"ping\",\"args\":[1]}")]
    [InlineData("{\"command\":\"ping\",\"args\":5}")]
    [InlineData("{\"command\":\"ping\",\"args\":\"x\"}")]
    public void ParseRequest_NonObjectArgs_FailsWithBadRequest(string line)
    {
        Assert.False(IpcProtocol.TryParse(line, out _, out string? error));
        Assert.Equal(IpcProtocol.BadRequest, error);
    }

    [Fact]
    public void ParseRequest_UnknownCommand_FailsWithUnknownCommandError()
    {
        Assert.False(IpcProtocol.TryParse("{\"command\":\"bogus\"}", out IpcRequest? request, out string? error));
        Assert.Null(request);
        Assert.Equal(IpcProtocol.UnknownCommand, error);
    }

    [Theory]
    [InlineData("PING")]
    [InlineData("Ping")]
    [InlineData("pan ")]
    public void ParseRequest_CommandValuesAreCaseAndWhitespaceExact(string command)
    {
        string line = JsonSerializer.Serialize(new { command });
        Assert.False(IpcProtocol.TryParse(line, out _, out string? error));
        Assert.Equal(IpcProtocol.UnknownCommand, error);
    }

    // ==================== Command set ====================

    [Fact]
    public void Commands_MatchesTheSpecifiedCommandSet()
    {
        string[] expected =
        {
            "ping", "state", "focus", "move", "resize", "fit", "fill", "fullscreen",
            "nudge", "pan", "zoom", "camera.set",
            "bookmark.get", "bookmark.set", "bookmark.jump", "bookmark.move",
            "rules.reload", "suspend", "restore",
            // portal.add/portal.remove were wired in step 18 (live DWM PiP portals).
            "portal.add", "portal.remove", "screenshot",
            // eco.status/eco.toggle were wired in step 20 (EcoQoS throttling).
            "eco.status", "eco.toggle",
            // scene.* were wired in step 22 (workspace scenes).
            "scene.save", "scene.load", "scene.list", "scene.delete",
        };

        Assert.Equal(expected, IpcProtocol.Commands);
    }

    [Fact]
    public void IsKnownCommand_AcceptsEverySpecifiedCommandAndRejectsOthers()
    {
        foreach (string command in IpcProtocol.Commands)
            Assert.True(IpcProtocol.IsKnownCommand(command));

        Assert.False(IpcProtocol.IsKnownCommand(null));
        Assert.False(IpcProtocol.IsKnownCommand(""));
        Assert.False(IpcProtocol.IsKnownCommand("bogus"));
    }

    [Fact]
    public void ErrorCodes_HaveTheSpecifiedWireValues()
    {
        Assert.Equal("bad_request", IpcProtocol.BadRequest);
        Assert.Equal("unknown_command", IpcProtocol.UnknownCommand);
        Assert.Equal("not_implemented", IpcProtocol.NotImplemented);
        Assert.Equal("not_found", IpcProtocol.NotFound);
        Assert.Equal("ui_unavailable", IpcProtocol.UiUnavailable);
        Assert.Equal("internal_error", IpcProtocol.InternalError);
    }

    // ==================== SerializeResponse ====================

    [Fact]
    public void SerializeResponse_OkWithoutData_WritesOnlyTheOkFlag()
    {
        Assert.Equal("{\"ok\":true}", IpcProtocol.SerializeResponse(IpcProtocol.Ok()));
    }

    [Fact]
    public void SerializeResponse_OkWithData_WritesThePayload()
    {
        using JsonDocument payload = JsonDocument.Parse("{\"zoom\":1.5}");
        string line = IpcProtocol.SerializeResponse(IpcProtocol.Ok(payload.RootElement.Clone()));

        using JsonDocument parsed = JsonDocument.Parse(line);
        Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
        Assert.True(parsed.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(1.5, parsed.RootElement.GetProperty("data").GetProperty("zoom").GetDouble());
        Assert.False(parsed.RootElement.TryGetProperty("error", out _));
    }

    [Fact]
    public void SerializeResponse_Fail_WritesTheErrorCode()
    {
        Assert.Equal("{\"ok\":false,\"error\":\"not_implemented\"}",
            IpcProtocol.SerializeResponse(IpcProtocol.Fail(IpcProtocol.NotImplemented)));
    }

    [Fact]
    public void SerializeResponse_IsASingleLineWithoutTrailingNewline()
    {
        string line = IpcProtocol.SerializeResponse(IpcProtocol.Fail(IpcProtocol.BadRequest));

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
    }

    [Fact]
    public void SerializeResponse_UnserializablePayload_DegradesToAFailureLineInsteadOfThrowing()
    {
        // A default (uninitialized) JsonElement carries no value for the
        // serializer to write; the protocol must not throw on the pipe thread.
        string line = IpcProtocol.SerializeResponse(new IpcResponse(true, new JsonElement()));

        using JsonDocument parsed = JsonDocument.Parse(line);
        Assert.False(parsed.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("serialization_failed", parsed.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void SerializeResponse_DisposedDocumentElement_DoesNotThrow()
    {
        JsonElement stale;
        using (JsonDocument document = JsonDocument.Parse("{\"a\":1}"))
            stale = document.RootElement.Clone();

        // Cloned elements outlive their document; serializing them is safe.
        string line = IpcProtocol.SerializeResponse(new IpcResponse(true, stale));
        Assert.Contains("\"a\":1", line);
    }

    // ==================== Round trip through the wire ====================

    [Fact]
    public void Response_SerializedThenRead_PreservesOkAndError()
    {
        string failLine = IpcProtocol.SerializeResponse(IpcProtocol.Fail(IpcProtocol.UnknownCommand));
        using JsonDocument fail = JsonDocument.Parse(failLine);
        Assert.False(fail.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("unknown_command", fail.RootElement.GetProperty("error").GetString());

        string okLine = IpcProtocol.SerializeResponse(IpcProtocol.Ok());
        using JsonDocument ok = JsonDocument.Parse(okLine);
        Assert.True(ok.RootElement.GetProperty("ok").GetBoolean());
    }
}