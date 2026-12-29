using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Windows.Threading;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Ipc;

/// <summary>
/// Local Named Pipe JSON-RPC-ish command server (length-prefixed JSON envelopes).
/// User-restricted via PipeOptions.CurrentUserOnly and dispatches command handlers to the WPF Dispatcher.
/// </summary>
public sealed class IpcServer : IDisposable
{
    private readonly string _pipeName;
    private readonly Dispatcher _dispatcher;
    private readonly Func<IpcRequest, Task<IpcResponse>> _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentDictionary<int, NamedPipeServerStream> _activePipes = new();
    private Task? _acceptTask;
    private int _nextConnectionId;
    private bool _disposed;

    public IpcServer(string pipeName, Dispatcher dispatcher, Func<IpcRequest, Task<IpcResponse>> handler)
    {
        _pipeName = pipeName;
        _dispatcher = dispatcher;
        _handler = handler;
    }

    public void Start()
    {
        if (_acceptTask is null) _acceptTask = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    maxNumberOfServerInstances: 32,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                int connectionId = Interlocked.Increment(ref _nextConnectionId);
                _activePipes[connectionId] = pipe;
                NamedPipeServerStream accepted = pipe;
                pipe = null; // ownership transferred to HandleConnectionAsync
                _ = Task.Run(() => HandleConnectionAsync(accepted, connectionId));
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested)
            {
                pipe?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                pipe?.Dispose();
                if (!_cts.IsCancellationRequested)
                {
                    AppLog.Warn("IPC accept loop error", ex);
                    await Task.Delay(200).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, int connectionId)
    {
        try
        {
            while (!_cts.IsCancellationRequested && pipe.IsConnected)
            {
                byte[]? payload;
                using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
                {
                    payload = await InstanceProtocol.ReadFrameAsync(pipe, InstanceProtocol.MaxPayloadBytes, readCts.Token).ConfigureAwait(false);
                }
                if (payload is null) break; // clean client disconnect

                IpcRequest? request = InstanceProtocol.DecodeRequest(payload);
                string responseId = request?.Id ?? Guid.NewGuid().ToString("N");
                byte[] responseBytes;
                if (request is null)
                {
                    responseBytes = InstanceProtocol.EncodeResponse(responseId, false, null, "Invalid IPC request envelope.");
                }
                else
                {
                    IpcResponse response;
                    try
                    {
                        response = await _dispatcher.InvokeAsync(() => _handler(request)).Task.Unwrap().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Error($"IPC handler failed for '{request.Cmd}'", ex);
                        response = new IpcResponse(request.Id, false, null, ex.Message);
                    }
                    responseBytes = InstanceProtocol.EncodeResponse(response.Id, response.Ok, response.Data, response.Error);
                }

                await InstanceProtocol.WriteFrameAsync(pipe, responseBytes, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidDataException or TimeoutException)
        {
            if (!_cts.IsCancellationRequested)
                AppLog.Info($"IPC connection {connectionId} ended: {ex.Message}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Unexpected IPC connection error ({connectionId})", ex);
        }
        finally
        {
            _activePipes.TryRemove(connectionId, out _);
            try { pipe.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        foreach (NamedPipeServerStream pipe in _activePipes.Values)
        {
            try { pipe.Dispose(); } catch { }
        }
        _activePipes.Clear();
        // Never block the UI thread (ExitApp/OnClosed): cancelling wakes the accept loop, and the
        // token source is left to GC because connection handlers may still observe IsCancellationRequested.
    }
}
