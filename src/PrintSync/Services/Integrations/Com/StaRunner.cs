using System.Runtime.InteropServices;

namespace PrintSync.Services.Integrations.Com;

/// <summary>
/// Executes Office COM automation on a dedicated STA thread (never on a thread-pool MTA thread),
/// with an IOleMessageFilter registered for the thread's lifetime.
/// </summary>
public static class StaRunner
{
    /// <summary>Pure retry policy for RPC_E_CALL_REJECTED / RPC_E_SERVERCALL_RETRYLATER.</summary>
    public static int RetryDelayMs(int attempt, int maxAttempts = 50, int delayMs = 100) =>
        attempt < 0 || attempt >= maxAttempts ? -1 : delayMs;

    public static Task<T> RunAsync<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ComMessageFilter? filter = null;
            try
            {
                filter = ComMessageFilter.Register();
                tcs.SetResult(work());
            }
            catch (Exception ex) { tcs.SetException(ex); }
            finally
            {
                filter?.Revoke();
                // Let COM release RCWs on this STA before the apartment ends.
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        })
        { IsBackground = true, Name = "PrintSync-OfficeSTA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    public static Task RunAsync(Action work) => RunAsync<object?>(() => { work(); return null; });
}

/// <summary>Minimal IOleMessageFilter so Office dialogs/modal states do not reject our COM calls.</summary>
internal sealed class ComMessageFilter : IOleMessageFilter
{
    private const int ServerCallHandled = 0;
    private const int ServerCallRetryLater = 2;
    private const int PendingMsgWaitDeferred = 2;

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoRegisterMessageFilter(IOleMessageFilter lpMessageFilter, out IOleMessageFilter? lplpMessageFilter);

    public static ComMessageFilter Register()
    {
        var filter = new ComMessageFilter();
        Marshal.ThrowExceptionForHR(CoRegisterMessageFilter(filter, out _));
        return filter;
    }

    public void Revoke()
    {
        try { CoRegisterMessageFilter(null!, out _); } catch { }
    }

    public int HandleInComingCall(int dwCallType, IntPtr htaskCaller, int dwTickCount, IntPtr lpInterfaceInfo) =>
        ServerCallHandled;

    public int RetryRejectedCall(IntPtr htaskCallee, int dwTickCount, int dwRejectType) =>
        dwRejectType == ServerCallRetryLater ? StaRunner.RetryDelayMs(dwTickCount / 100, 50, 100) : -1;

    public int MessagePending(IntPtr htaskCallee, int dwTickCount, int dwPendingType) =>
        PendingMsgWaitDeferred;
}

[ComImport, Guid("00010111-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOleMessageFilter
{
    [PreserveSig] int HandleInComingCall(int dwCallType, IntPtr htaskCaller, int dwTickCount, IntPtr lpInterfaceInfo);
    [PreserveSig] int RetryRejectedCall(IntPtr htaskCallee, int dwTickCount, int dwRejectType);
    [PreserveSig] int MessagePending(IntPtr htaskCallee, int dwTickCount, int dwPendingType);
}
