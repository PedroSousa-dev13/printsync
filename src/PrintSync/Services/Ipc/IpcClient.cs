using System.IO.Pipes;

namespace PrintSync.Services.Ipc;

public static class IpcClient
{
    public static async Task<IpcResponse> SendAsync(
        string pipeName,
        string cmd,
        object? args = null,
        int timeoutMs = 3000,
        CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeoutMs);

        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(cts.Token).WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), cts.Token).ConfigureAwait(false);
            string id = Guid.NewGuid().ToString("N");
            byte[] request = InstanceProtocol.EncodeRequest(id, cmd, args);
            await InstanceProtocol.WriteFrameAsync(pipe, request, cts.Token).ConfigureAwait(false);

            byte[]? responseBytes = await InstanceProtocol.ReadFrameAsync(pipe, InstanceProtocol.MaxPayloadBytes, cts.Token)
                .WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), cts.Token)
                .ConfigureAwait(false);
            if (responseBytes is null)
                return new IpcResponse(id, false, null, "Server closed the IPC connection without responding.");

            IpcResponse? response = InstanceProtocol.DecodeResponse(responseBytes);
            return response ?? new IpcResponse(id, false, null, "Invalid IPC response.");
        }
        // Let timeout (TimeoutException) and connection (IOException) failures propagate so control
        // callers can distinguish "instance not running" from a valid response.
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"IPC '{cmd}' timed out after {timeoutMs} ms.");
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"IPC '{cmd}' timed out after {timeoutMs} ms.");
        }
        finally
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }
}
