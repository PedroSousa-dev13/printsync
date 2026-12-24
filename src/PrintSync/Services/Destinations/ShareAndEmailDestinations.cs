using System.Windows;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Destinations;

public sealed class WindowsShareDestinationHandler : IDestinationHandler
{
    private readonly Func<byte[], string, CancellationToken, Task> _shareFunc;

    public WindowsShareDestinationHandler(Func<byte[], string, CancellationToken, Task>? shareFunc = null) =>
        _shareFunc = shareFunc ?? ((bytes, title, ct) => new WindowsShareService().ShareAsync(bytes, title, ct));

    public string Id => "win_share";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        DestinationRegistry.IsDestinationEnabled(settings, Id)
        && WindowsShareService.IsSupported() && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        try
        {
            await _shareFunc(ctx.PngBytes, ctx.Title, ct);
            return DestinationResult.Ok(Id, Localizer.Instance.Get("Status_ShareOpened"), opensWindow: true);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Windows Share failed; returning error to caller for picker fallback: " + ex.Message);
            return DestinationResult.Fail(Id, Localizer.Instance.Format("Status_ShareFailed", ex.Message));
        }
    }
}

public sealed class EmailDestinationHandler : IDestinationHandler
{
    private readonly EmailService _email;

    public EmailDestinationHandler(EmailService? email = null) => _email = email ?? new EmailService();

    public string Id => "email";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        DestinationRegistry.IsDestinationEnabled(settings, Id)
        && OperatingSystem.IsWindows() && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        EmailOutcome outcome = await _email.SendAsync(ctx, ctx.Settings, ct);
        if (outcome.Cancelled) return DestinationResult.Cancel(Id, Localizer.Instance.Get("Email_Cancelled"));
        if (!outcome.Success) return DestinationResult.Fail(Id, outcome.Message);

        string message = string.IsNullOrWhiteSpace(outcome.Message)
            ? Localizer.Instance.Get("Email_Composed")
            : outcome.Message;
        return DestinationResult.Ok(Id, message, opensWindow: true);
    }
}
