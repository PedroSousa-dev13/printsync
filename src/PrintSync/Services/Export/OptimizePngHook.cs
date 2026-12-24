using System.IO;
using PrintSync.Services.Integrations;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Export;

/// <summary>Optional external PNG optimizer hook (optipng, pngquant, etc.) with safe fallback to the input PNG.</summary>
public static class OptimizePngHook
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static async Task<byte[]> ApplyAsync(
        byte[] pngBytes,
        string? commandPath,
        string? argumentsTemplate,
        IProcessRunner processRunner,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(commandPath)) return pngBytes;
        string executable = ExecutableResolver.Resolve(commandPath) ?? commandPath.Trim();

        string tempDir = Path.Combine(Path.GetTempPath(), "PrintSyncOptimize");
        string tempPath = Path.Combine(tempDir, $"opt-{Guid.NewGuid():N}.png");
        try
        {
            Directory.CreateDirectory(tempDir);
            await File.WriteAllBytesAsync(tempPath, pngBytes, cancellationToken).ConfigureAwait(false);

            List<string> args = CommandLineTokenizer.BuildArguments(argumentsTemplate ?? "{0}", tempPath);
            var request = new ProcessRunRequest
            {
                ExecutablePath = executable,
                Arguments = args,
                WorkingDirectory = tempDir,
                CreateNoWindow = true,
                RedirectOutput = true,
                Timeout = TimeSpan.FromSeconds(15)
            };

            ProcessRunResult result = await processRunner.RunAsync(request, cancellationToken).ConfigureAwait(false);
            if (result.TimedOut || result.ExitCode != 0)
            {
                AppLog.Warn($"OptimizePngCommand failed (exit={result.ExitCode}, timeout={result.TimedOut}); keeping original PNG.");
                return pngBytes;
            }

            if (!File.Exists(tempPath)) return pngBytes;
            byte[] candidate = await File.ReadAllBytesAsync(tempPath, cancellationToken).ConfigureAwait(false);
            if (!IsValidPng(candidate))
            {
                AppLog.Warn("OptimizePngCommand produced an invalid PNG; keeping original PNG.");
                return pngBytes;
            }

            byte[] sanitized = PngSanitizer.Strip(candidate);
            return sanitized.Length >= 33 ? sanitized : pngBytes;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Warn("OptimizePngCommand error; keeping original PNG: " + ex.Message);
            return pngBytes;
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private static bool IsValidPng(byte[] bytes)
    {
        if (bytes.Length < 45 || !bytes.AsSpan(0, 8).SequenceEqual(PngSignature)) return false;
        // Must contain IHDR at offset 12 and a terminating IEND chunk trailer.
        if (System.Text.Encoding.ASCII.GetString(bytes, 12, 4) != "IHDR") return false;
        ReadOnlySpan<byte> tail = bytes.AsSpan(bytes.Length - 12);
        return System.Text.Encoding.ASCII.GetString(tail[4..8]) == "IEND";
    }
}
