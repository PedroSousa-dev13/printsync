using System.Diagnostics;
using System.IO;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Integrations;

public sealed record ProcessRunRequest
{
    public required string ExecutablePath { get; init; }
    public IReadOnlyList<string> Arguments { get; init; } = [];
    public string? WorkingDirectory { get; init; }
    public bool CreateNoWindow { get; init; } = true;
    public bool RedirectOutput { get; init; } = true;
    public bool UseShellExecute { get; init; }
    public bool AllowShellInterpreters { get; init; }
    public bool WaitForExit { get; init; } = true;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);
}

public sealed record ProcessRunResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

public interface IProcessRunner
{
    Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Runs external executables directly through CreateProcess (no cmd.exe shell wrapping).</summary>
public sealed class ProcessRunner : IProcessRunner
{
    private static readonly HashSet<string> BlockedShellNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "rundll32"
    };

    public static bool IsShellInterpreter(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return true;
        string baseName;
        try { baseName = Path.GetFileNameWithoutExtension(executablePath.Trim()); }
        catch { return true; }
        return BlockedShellNames.Contains(baseName);
    }

    public async Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.AllowShellInterpreters && IsShellInterpreter(request.ExecutablePath))
            throw new InvalidOperationException(Localizer.Instance.Get("Error_ShellInterpreterBlocked"));

        bool canRedirect = request.RedirectOutput && request.WaitForExit && !request.UseShellExecute;
        var psi = new ProcessStartInfo
        {
            FileName = request.ExecutablePath,
            UseShellExecute = request.UseShellExecute,
            CreateNoWindow = !request.UseShellExecute && request.WaitForExit && request.CreateNoWindow,
            RedirectStandardOutput = canRedirect,
            RedirectStandardError = canRedirect,
            StandardOutputEncoding = canRedirect ? System.Text.Encoding.UTF8 : null,
            StandardErrorEncoding = canRedirect ? System.Text.Encoding.UTF8 : null
        };
        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory)) psi.WorkingDirectory = request.WorkingDirectory;
        foreach (string arg in request.Arguments) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = request.WaitForExit };
        if (!process.Start()) throw new InvalidOperationException(Localizer.Instance.Format("Error_ProcessStartFailed", request.ExecutablePath));
        if (!request.WaitForExit) return new ProcessRunResult(0, "", "", TimedOut: false);

        Task<string> stdoutTask = canRedirect ? process.StandardOutput.ReadToEndAsync() : Task.FromResult("");
        Task<string> stderrTask = canRedirect ? process.StandardError.ReadToEndAsync() : Task.FromResult("");

        using var timeoutCts = new CancellationTokenSource();
        if (request.Timeout > TimeSpan.Zero && request.Timeout != Timeout.InfiniteTimeSpan)
            timeoutCts.CancelAfter(request.Timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            await DrainQuietlyAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            return new ProcessRunResult(-1, "", "", TimedOut: true);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        // With GUI apps (e.g. MS Paint) child processes may inherit pipes; don't hang forever on stream EOF.
        string stdOut = await ReadWithLimitAsync(stdoutTask).ConfigureAwait(false);
        string stdErr = await ReadWithLimitAsync(stderrTask).ConfigureAwait(false);
        return new ProcessRunResult(process.ExitCode, stdOut, stdErr, TimedOut: false);
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception ex) { AppLog.Warn($"Could not terminate timed-out process {process.Id}: {ex.Message}"); }
    }

    private static async Task DrainQuietlyAsync(Task<string> stdoutTask, Task<string> stderrTask)
    {
        try { await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch { }
    }

    private static async Task<string> ReadWithLimitAsync(Task<string> readTask)
    {
        try { return await readTask.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch { return ""; }
    }
}
