using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CanvasDesktop;

/// <summary>
/// One parsed NDJSON request line: the command name plus the optional
/// "args" object. Pure wire model — no pipe, no UI thread.
/// </summary>
internal sealed record IpcRequest(string Command, JsonElement? Args);

/// <summary>
/// One NDJSON response line: ok flag, optional payload, optional error code.
/// </summary>
internal sealed record IpcResponse(bool Ok, JsonElement? Data = null, string? Error = null);

/// <summary>
/// Pure JSON line protocol shared by the IPC server (6.2) and the --msg CLI
/// client (6.3): parses request lines, validates commands against the known
/// set, and serializes responses. Neither direction ever throws — a bad line
/// or a bad payload becomes an error response instead of an exception on the
/// pipe thread.
/// </summary>
internal static class IpcProtocol
{
    public const string NotImplemented = "not_implemented";
    public const string BadRequest = "bad_request";
    public const string UnknownCommand = "unknown_command";
    public const string NotFound = "not_found";

    /// <summary>The UI thread did not answer within the dispatcher's timeout (busy, hung, or gone).</summary>
    public const string UiUnavailable = "ui_unavailable";

    /// <summary>A command handler threw despite its own validation.</summary>
    public const string InternalError = "internal_error";

    private const string SerializationFailed = "serialization_failed";

    /// <summary>Every command accepted on the wire, in documentation order.</summary>
    public static readonly IReadOnlyList<string> Commands = new[]
    {
        "ping", "state", "focus", "move", "resize", "fit", "fill", "fullscreen",
        "nudge", "pan", "zoom", "camera.set",
        "bookmark.get", "bookmark.set", "bookmark.jump", "bookmark.move",
        "rules.reload", "suspend", "restore",
        "portal.add", "portal.remove", "screenshot",
        // eco.status/eco.toggle were wired in step 20 (EcoQoS throttling).
        "eco.status", "eco.toggle",
        // scene.* were wired in step 22 (workspace scenes).
        "scene.save", "scene.load", "scene.list", "scene.delete",
    };

    private static readonly HashSet<string> CommandSet = new(Commands, StringComparer.Ordinal);

    private static readonly JsonSerializerOptions ParseOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions ResponseOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static bool IsKnownCommand(string? command) =>
        command is not null && CommandSet.Contains(command);

    /// <summary>
    /// Parses one NDJSON line into a request. Property names are matched
    /// case-insensitively; command values are exact (lowercase). Fails with
    /// <see cref="UnknownCommand"/> for an unlisted command and
    /// <see cref="BadRequest"/> for everything else, never throws.
    /// </summary>
    public static bool TryParse(string? line, out IpcRequest? request, out string? error)
    {
        request = null;
        error = BadRequest;
        if (string.IsNullOrWhiteSpace(line)) return false;

        try
        {
            var dto = JsonSerializer.Deserialize<RequestDto>(line, ParseOptions);
            if (dto is null) return false;
            string? command = dto.Command;
            if (command is null) return false;
            if (!IsKnownCommand(command))
            {
                error = UnknownCommand;
                return false;
            }

            JsonElement? args = dto.Args;
            if (args.HasValue && args.Value.ValueKind != JsonValueKind.Object) return false;

            request = new IpcRequest(command, args);
            error = null;
            return true;
        }
        catch (JsonException)
        {
            // Malformed, truncated, or over-deep JSON: a bad request, not a crash.
            return false;
        }
    }

    /// <summary>JSON DTO — System.Text.Json clones <see cref="JsonElement"/> members, so
    /// <see cref="Args"/> stays readable after the parse document is gone.</summary>
    private sealed class RequestDto
    {
        public string? Command { get; set; }
        public JsonElement? Args { get; set; }
    }

    /// <summary>Convenience wrapper: null when the line is not a valid known-command request.</summary>
    public static IpcRequest? ParseRequest(string? line) =>
        TryParse(line, out IpcRequest? request, out _) ? request : null;

    public static IpcResponse Ok(JsonElement? data = null) => new(true, data);

    public static IpcResponse Fail(string error) => new(false, null, error);

    /// <summary>
    /// Serializes one response as a single NDJSON line (no trailing newline —
    /// the caller owns framing). Null data/error are omitted. A payload the
    /// serializer cannot write (e.g. an uninitialized <see cref="JsonElement"/>)
    /// degrades to a generic failure line instead of throwing.
    /// </summary>
    public static string SerializeResponse(IpcResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        try
        {
            return JsonSerializer.Serialize(
                new { ok = response.Ok, data = response.Data, error = response.Error },
                ResponseOptions);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return JsonSerializer.Serialize(new { ok = false, error = SerializationFailed });
        }
    }
}