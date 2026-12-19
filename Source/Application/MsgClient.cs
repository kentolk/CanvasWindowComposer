using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace CanvasDesktop;

/// <summary>
/// --msg CLI client mode (step 6.3): sends one NDJSON request to a running
/// app instance, prints the one-line JSON response to stdout, and maps the
/// outcome to an exit code — 0 when the response is ok, 1 when it is not,
/// 2 on connection or argument errors. Runs at the very start of
/// <see cref="Program.Main"/> (before UI, mutex, and tray), so a client
/// never competes with the single instance and never pops a window.
/// </summary>
internal static class MsgClient
{
    private const int PipeTimeoutMs = 2000;

    /// <summary>True when args[0] is --msg; then the exit code has been set.</summary>
    public static bool TryRun(string[] args)
    {
        if (args.Length == 0 || args[0] != "--msg") return false;
        Environment.ExitCode = Run(args, Console.Out, Console.Error);
        return true;
    }

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr,
        string pipeName = IpcServer.DefaultPipeName)
    {
        // args[1] is the command, args[2] the optional JSON args object.
        if (args.Length == 0)
        {
            stderr.WriteLine("Usage: CanvasDesktop.exe --msg <command> [jsonArgs]");
            return 2;
        }
        string[] msgArgs = args[1..];
        if (!TryBuildRequestLine(msgArgs, out string? line, out string? error))
        {
            stderr.WriteLine(error);
            return 2;
        }

        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            client.Connect(PipeTimeoutMs);

            // No read timeout: pipe streams reject ReadTimeout, and the server
            // answers every line (a hung UI degrades to ui_unavailable within
            // its own 2s), so the read ends as soon as the answer lands or the
            // pipe breaks — both are handled below.
            // leaveOpen: both wrappers must not dispose the pipe — only the
            // using-declared client does, once, after the answer is parsed.
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true);
            using var reader = new StreamReader(client, new UTF8Encoding(false), false, 1024, leaveOpen: true);

            writer.WriteLine(line);
            writer.Flush();
            string? response = reader.ReadLine();
            if (response is null)
            {
                stderr.WriteLine("The app closed the pipe without answering.");
                return 2;
            }

            stdout.WriteLine(response);
            stdout.Flush();

            try
            {
                using JsonDocument doc = JsonDocument.Parse(response);
                return doc.RootElement.ValueKind == JsonValueKind.Object &&
                       doc.RootElement.TryGetProperty("ok", out JsonElement ok) &&
                       ok.ValueKind == JsonValueKind.True
                    ? 0
                    : 1;
            }
            catch (JsonException)
            {
                stderr.WriteLine("The response was not valid JSON.");
                return 2;
            }
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
        {
            stderr.WriteLine($"Could not talk to the '{pipeName}' pipe — is Canvas Desktop running? ({ex.Message})");
            return 2;
        }
    }

    /// <summary>
    /// Builds the request line from the arguments after --msg. The command
    /// itself is not validated here — an unknown command is the server's
    /// answer (exit 1), while malformed arguments never leave the client
    /// (exit 2).
    /// </summary>
    internal static bool TryBuildRequestLine(string[] msgArgs, out string? line, out string? error)
    {
        line = null;
        switch (msgArgs.Length)
        {
            case 0:
                error = "Usage: CanvasDesktop.exe --msg <command> [jsonArgs]";
                return false;
            case > 2:
                error = "Usage: CanvasDesktop.exe --msg <command> [jsonArgs]";
                return false;
        }

        string command = msgArgs[0];
        string quotedCommand = JsonSerializer.Serialize(command);

        if (msgArgs.Length == 2)
        {
            string jsonArgs = msgArgs[1];
            try
            {
                using JsonDocument doc = JsonDocument.Parse(jsonArgs);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    error = "jsonArgs must be a JSON object, e.g. {\"dx\":100}.";
                    return false;
                }
            }
            catch (JsonException)
            {
                error = $"jsonArgs is not valid JSON: {jsonArgs}";
                return false;
            }
            line = $"{{\"command\":{quotedCommand},\"args\":{jsonArgs}}}";
        }
        else
        {
            line = $"{{\"command\":{quotedCommand}}}";
        }

        error = null;
        return true;
    }
}