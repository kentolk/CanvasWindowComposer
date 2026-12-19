using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CanvasDesktop;

/// <summary>
/// Named-pipe server for the --msg CLI client (step 6.3): one server instance
/// on a configurable pipe name (default "CanvasDesktop", current-user only).
/// The accept loop and the per-connection line reads run on background threads;
/// every request line gets exactly one response line, and command execution
/// plus UI-thread marshalling belong to <see cref="IpcDispatcher"/>. A client
/// that vanishes mid-line is a closed connection, not an error.
/// </summary>
internal sealed class IpcServer : IDisposable
{
    public const string DefaultPipeName = "CanvasDesktop";

    private static readonly UTF8Encoding WireEncoding = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IpcDispatcher _dispatcher;
    private readonly string _pipeName;
    // Deliberately never disposed: the accept loop may still reference the
    // token while shutdown races with a stuck client read; GC reclaims it.
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private int _disposed;

    public IpcServer(IpcDispatcher dispatcher, string? pipeName = null)
    {
        _dispatcher = dispatcher;
        _pipeName = string.IsNullOrWhiteSpace(pipeName) ? DefaultPipeName : pipeName!;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try { _acceptLoop.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { /* the loop is unwinding; nothing to rethrow */ }
    }

    private async Task AcceptLoopAsync()
    {
        CancellationToken token = _cts.Token;
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                await ServeConnectionAsync(pipe).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { /* client vanished between accept and read */ }
            finally { pipe?.Dispose(); }
        }
    }

    private async Task ServeConnectionAsync(NamedPipeServerStream pipe)
    {
        using var reader = new StreamReader(pipe, WireEncoding,
            detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

        while (!_cts.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
            if (line is null) break; // the client closed the connection

            // A handler bug must not take the server down: answer with the
            // generic error and keep serving.
            string responseLine;
            try { responseLine = Respond(line); }
            catch (Exception)
            {
                responseLine = IpcProtocol.SerializeResponse(
                    IpcProtocol.Fail(IpcProtocol.InternalError));
            }
            byte[] response = WireEncoding.GetBytes(responseLine + "\n");
            await pipe.WriteAsync(response, _cts.Token).ConfigureAwait(false);
        }
    }

    private string Respond(string line)
    {
        if (!IpcProtocol.TryParse(line, out IpcRequest? request, out string? error))
            return IpcProtocol.SerializeResponse(IpcProtocol.Fail(error!));
        return IpcProtocol.SerializeResponse(_dispatcher.Handle(request!));
    }
}