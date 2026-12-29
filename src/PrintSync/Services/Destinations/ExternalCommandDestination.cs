using System.Drawing;
using System.IO;
using Microsoft.Win32;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Destinations;

public readonly record struct ExternalCommandOutputDecision(string? Url, string? TextToCopy);

public static class ExternalCommandOutcomeProcessor
{
    /// <summary>Pure decision on URL vs raw stdout clipboard priority (URL wins when enabled and found).</summary>
    public static ExternalCommandOutputDecision DecideOutput(ExternalCommandDefinition def, ProcessRunResult run)
    {
        if (def.ParseUriFromOutput)
        {
            string? url = CommandLineTokenizer.ExtractFirstHttpUrl(run.StdOut);
            if (url is not null) return new ExternalCommandOutputDecision(url, null);
        }
        if (def.OutputToClipboard && !string.IsNullOrWhiteSpace(run.StdOut))
        {
            string text = run.StdOut.Trim();
            if (text.Length > 0) return new ExternalCommandOutputDecision(null, text);
        }
        return new ExternalCommandOutputDecision(null, null);
    }

    /// <summary>Returns true and PNG bytes when the external tool rewrote a valid, non-empty image different from the input.</summary>
    public static bool TryReadEditedPng(string path, byte[] originalPng, out byte[]? png, out int width, out int height)
    {
        png = null;
        width = height = 0;
        try
        {
            if (!File.Exists(path)) return false;
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || (bytes.AsSpan().SequenceEqual(originalPng))) return false;

            using var ms = new MemoryStream(bytes, writable: false);
            using var bmp = new Bitmap(ms);
            width = bmp.Width;
            height = bmp.Height;
            if (width <= 0 || height <= 0) return false;
            png = bytes;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void CleanupOldTempFiles(string directory, TimeSpan? maxAge = null)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            DateTime cutoff = DateTime.UtcNow - (maxAge ?? TimeSpan.FromHours(24));
            foreach (string file in Directory.EnumerateFiles(directory, "cmd-*.png", SearchOption.TopDirectoryOnly).Take(200))
            {
                try { if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file); }
                catch (Exception ex) { AppLog.Warn($"Could not delete old external-command temp file '{file}': {ex.Message}"); }
            }
        }
        catch (Exception ex) { AppLog.Warn($"Could not clean up external-command temp directory '{directory}': {ex.Message}"); }
    }
}

public sealed class ExternalCommandDestinationHandler : IDestinationHandler
{
    public const string Prefix = "external:";
    private readonly ExternalCommandDefinition _definition;
    private readonly IProcessRunner _runner;

    public ExternalCommandDestinationHandler(ExternalCommandDefinition definition, IProcessRunner? processRunner = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        _definition = definition.Clone();
        _runner = processRunner ?? new ProcessRunner();
    }

    public ExternalCommandDefinition Definition => _definition.Clone();
    public string Id => DestinationIdFor(_definition.Id);

    public static string DestinationIdFor(string definitionId) => Prefix + definitionId.Trim().ToLowerInvariant();

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        ctx.PngBytes.Length > 0 && !string.IsNullOrWhiteSpace(_definition.ExecutablePath);

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        AppSettings settings = ctx.Settings;
        var loc = Localizer.Instance;

        if (!settings.AllowShellInterpreters && ProcessRunner.IsShellInterpreter(_definition.ExecutablePath))
            return DestinationResult.Fail(Id, loc.Get("ExtCmd_ShellBlocked"));

        string? resolved = ExecutableResolver.Resolve(_definition.ExecutablePath);
        if (resolved is null)
            return DestinationResult.Fail(Id, loc.Format("ExtCmd_NotFound", _definition.ExecutablePath));

        string tempDir = Path.Combine(Path.GetTempPath(), "PrintSync", "ExternalCommands");
        Directory.CreateDirectory(tempDir);
        ExternalCommandOutcomeProcessor.CleanupOldTempFiles(tempDir);

        string tempPath = Path.Combine(tempDir, $"cmd-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPath, ctx.PngBytes, ct).ConfigureAwait(false);

        bool isWindowsAppsAlias = resolved.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
        bool useShellExecute = UsesShellExecute(_definition, isWindowsAppsAlias);
        bool redirect = !useShellExecute && !_definition.RunInBackground
            && (_definition.RedirectOutput || _definition.ParseUriFromOutput || _definition.OutputToClipboard);
        int timeoutSeconds = Math.Clamp(settings.ExternalCommandTimeoutSeconds, 5, 3600);

        try
        {
            var request = new ProcessRunRequest
            {
                ExecutablePath = resolved,
                Arguments = CommandLineTokenizer.BuildArguments(_definition.ArgumentsTemplate, tempPath),
                WorkingDirectory = useShellExecute ? null : Path.GetFullPath(tempDir),
                CreateNoWindow = !_definition.RunInBackground,
                RedirectOutput = redirect,
                UseShellExecute = useShellExecute,
                AllowShellInterpreters = settings.AllowShellInterpreters,
                WaitForExit = !_definition.RunInBackground,
                Timeout = TimeSpan.FromSeconds(timeoutSeconds)
            };

            ProcessRunResult run = await _runner.RunAsync(request, ct).ConfigureAwait(false);
            if (run.TimedOut)
                return DestinationResult.Fail(Id, loc.Format("ExtCmd_Timeout", timeoutSeconds));
            if (!_definition.RunInBackground && run.ExitCode != 0)
            {
                string detail = (run.StdErr.Length > 0 ? run.StdErr : run.StdOut).Trim();
                if (detail.Length > 180) detail = detail[..180];
                return DestinationResult.Fail(Id, loc.Format("ExtCmd_ExitCode", run.ExitCode, detail));
            }

            bool returnedEdited = false;
            if (_definition.ReturnEditedFile && !_definition.RunInBackground
                && ExternalCommandOutcomeProcessor.TryReadEditedPng(tempPath, ctx.PngBytes, out byte[]? editedPng, out int w, out int h)
                && editedPng is not null)
            {
                ctx.UpdateImage(editedPng, w, h);
                returnedEdited = true;
            }

            ExternalCommandOutputDecision decision = (!redirect || _definition.RunInBackground)
                ? new ExternalCommandOutputDecision(null, null)
                : ExternalCommandOutcomeProcessor.DecideOutput(_definition, run);

            if (decision.Url is { Length: > 0 } url)
            {
                bool copied = await ClipboardHelper.CopyTextAsync(url, ct).ConfigureAwait(false);
                string msg = loc.Format("ExtCmd_UrlCopied", url);
                return DestinationResult.Ok(Id, msg, url: url, clipboardText: copied ? url : null);
            }

            if (decision.TextToCopy is { Length: > 0 } text)
            {
                await ClipboardHelper.CopyTextAsync(text, ct).ConfigureAwait(false);
                return DestinationResult.Ok(Id, loc.Get("ExtCmd_OutputCopied"), clipboardText: text);
            }

            string okMessage = returnedEdited
                ? loc.Get("ExtCmd_ReturnedEdited")
                : loc.Format("ExtCmd_Ran", _definition.Name);
            return DestinationResult.Ok(Id, okMessage, opensWindow: _definition.RunInBackground);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Error($"External command '{_definition.Name}' failed", ex);
            return DestinationResult.Fail(Id, loc.Format("ExtCmd_Failed", ex.Message));
        }
        finally
        {
            // Background GUI apps (e.g. MS Paint) may still read the temp file after Start(); 24h sweeper cleans it.
            if (!_definition.RunInBackground)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            }
        }
    }

    private static bool UsesShellExecute(ExternalCommandDefinition def, bool isWindowsAppsAlias) =>
        isWindowsAppsAlias
        && def.RunInBackground
        && !def.RedirectOutput
        && !def.ParseUriFromOutput;

    /// <summary>One-off "open in another app" without creating a saved command definition.</summary>
    public static async Task<bool> OpenOnceInChosenAppAsync(byte[] pngBytes, System.Windows.Window? owner, CancellationToken ct = default)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Instance.Get("ExtCmd_PickEditorTitle"),
            Filter = Localizer.Instance.Get("ExtCmd_PickEditorFilter"),
            CheckFileExists = true,
            Multiselect = false
        };
        bool ok = owner is { IsVisible: true } ? dialog.ShowDialog(owner) == true : dialog.ShowDialog() == true;
        if (!ok) return false;

        string tempDir = Path.Combine(Path.GetTempPath(), "PrintSync", "ExternalCommands");
        Directory.CreateDirectory(tempDir);
        ExternalCommandOutcomeProcessor.CleanupOldTempFiles(tempDir);
        string tempPath = Path.Combine(tempDir, $"cmd-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPath, pngBytes, ct).ConfigureAwait(false);

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = dialog.FileName,
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(dialog.FileName) ?? ""
        };
        psi.ArgumentList.Add(tempPath);
        try
        {
            System.Diagnostics.Process.Start(psi);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("OpenOnceInChosenApp failed", ex);
            return false;
        }
    }
}
