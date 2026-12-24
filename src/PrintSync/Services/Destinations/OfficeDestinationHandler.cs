using System.IO;
using PrintSync.Services.Integrations.Com;
using PrintSync.Services.Integrations.Office;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Destinations;

public sealed class OfficeDestinationHandler : IDestinationHandler
{
    private static readonly Dictionary<string, string> ProgIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["office_word"] = "Word.Application",
        ["office_excel"] = "Excel.Application",
        ["office_powerpoint"] = "PowerPoint.Application",
        ["office_outlook"] = "Outlook.Application",
        ["office_onenote"] = "OneNote.Application"
    };

    private readonly string _destinationId;
    private readonly string _progId;

    public OfficeDestinationHandler(string destinationId)
    {
        if (!ProgIds.TryGetValue(destinationId, out string? progId))
            throw new ArgumentException($"Unknown Office destination '{destinationId}'.", nameof(destinationId));
        _destinationId = destinationId;
        _progId = progId;
    }

    public string Id => _destinationId;

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        DestinationRegistry.IsDestinationEnabled(settings, Id)
        && ComAppFactory.IsProgIdAvailable(_progId)
        && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        AppSettings settings = ctx.Settings;
        string tempPng = Path.Combine(Path.GetTempPath(), $"PrintSync-office-{Guid.NewGuid():N}.png");
        await File.WriteAllBytesAsync(tempPng, ctx.PngBytes, ct);
        try
        {
            await StaRunner.RunAsync(() =>
            {
                switch (_destinationId)
                {
                    case "office_word": OfficeExportService.ExportToWord(tempPng, ctx, settings); break;
                    case "office_excel": OfficeExportService.ExportToExcel(tempPng, ctx, settings); break;
                    case "office_powerpoint": OfficeExportService.ExportToPowerPoint(tempPng, ctx, settings); break;
                    case "office_outlook": OfficeExportService.ExportToOutlook(tempPng, ctx, settings); break;
                    case "office_onenote": OfficeExportService.ExportToOneNote(tempPng, ctx, settings); break;
                }
            });
            return DestinationResult.Ok(Id, Localizer.Instance.Format("Dest_OfficeSent", DestinationCatalog.LabelFor(Id, settings)));
        }
        catch (Exception ex)
        {
            AppLog.Error($"Office destination '{Id}' failed", ex);
            return DestinationResult.Fail(Id, Localizer.Instance.Format("Dest_OfficeFailed", DestinationCatalog.LabelFor(Id, settings), ex.Message));
        }
        finally
        {
            // Delay cleanup slightly in case Outlook/Word still reads the temp file.
            _ = Task.Run(async () =>
            {
                await Task.Delay(3000);
                try { if (File.Exists(tempPng)) File.Delete(tempPng); } catch { }
            });
        }
    }

    public static List<OfficeDestinationHandler> CreateHandlers() =>
        ProgIds.Keys.Select(id => new OfficeDestinationHandler(id)).ToList();
}
