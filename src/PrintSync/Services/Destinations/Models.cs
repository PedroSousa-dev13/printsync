using System.IO;
using System.Windows;
using Microsoft.Win32;
using PrintSync.Services.Export;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Ocr;
using Drawing = System.Drawing;

namespace PrintSync.Services.Destinations;

/// <summary>
/// Mutable capture context passed through the destination pipeline. Handlers like open_editor or
/// later image effects update PngBytes/Width/Height in place so subsequent destinations receive the
/// latest version of the image.
/// </summary>
public sealed class ExportContext
{
    private byte[]? _automaticallySavedBytes;
    private string? _automaticSavePath;
    public AppSettings Settings { get; set; } = new();
    public required byte[] PngBytes { get; set; }
    public byte[]? OriginalPngBytes { get; init; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Title { get; set; } = "";
    public string AppName { get; set; } = "";
    public string Mode { get; set; } = "";
    public long? SourceRecordId { get; set; }
    public string? LibraryFilePath { get; set; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public string? CursorInfo { get; init; }

    /// <summary>Path of the file written by save_direct/save_as during this pipeline (or pre-existing Library file).</summary>
    public string? OutputPath { get; set; }

    public string? LastOcrText { get; set; }

    public Drawing.Bitmap CreateBitmap()
    {
        using var ms = new MemoryStream(PngBytes, writable: false);
        return new Drawing.Bitmap(ms);
    }

    public void UpdateImage(byte[] newPngBytes, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(newPngBytes);
        if (!ReferenceEquals(PngBytes, newPngBytes) && !PngBytes.AsSpan().SequenceEqual(newPngBytes))
            OutputPath = null;
        PngBytes = newPngBytes;
        Width = width;
        Height = height;
    }

    internal void RecordAutomaticSave(string path, byte[] savedBytes)
    {
        _automaticSavePath = path;
        _automaticallySavedBytes = savedBytes;
        if (ReferenceEquals(PngBytes, savedBytes) || PngBytes.AsSpan().SequenceEqual(savedBytes))
            OutputPath = path;
    }

    internal string? GetCurrentAutomaticSavePath() =>
        _automaticSavePath is not null && _automaticallySavedBytes is not null
        && (ReferenceEquals(PngBytes, _automaticallySavedBytes) || PngBytes.AsSpan().SequenceEqual(_automaticallySavedBytes))
            ? _automaticSavePath
            : null;
}

public sealed class DestinationResult
{
    public bool Success { get; init; }
    public string DestinationId { get; init; } = "";
    public string Message { get; init; } = "";
    public string? OutputPath { get; init; }
    public string? Url { get; init; }
    public string? ClipboardText { get; init; }

    /// <summary>True when the user cancelled this action (stops subsequent chained steps).</summary>
    public bool Cancelled { get; init; }

    /// <summary>True when the destination itself opened a window (e.g. Editor), suppressing extra toasts/ShowMain.</summary>
    public bool OpensWindow { get; init; }

    public static DestinationResult Ok(string id, string message = "", string? outputPath = null, string? url = null, string? clipboardText = null, bool opensWindow = false) =>
        new() { Success = true, DestinationId = id, Message = message, OutputPath = outputPath, Url = url, ClipboardText = clipboardText, OpensWindow = opensWindow };

    public static DestinationResult Fail(string id, string message) =>
        new() { Success = false, DestinationId = id, Message = message };

    public static DestinationResult Cancel(string id, string message = "") =>
        new() { Success = false, DestinationId = id, Message = message, Cancelled = true };
}

public sealed class DestinationDispatchSummary
{
    public List<DestinationResult> Results { get; } = [];
    public required ExportContext Context { get; init; }
    public bool Cancelled { get; set; }

    public string? LastOutputPath { get; set; }
    public string? LastUrl { get; set; }
    public string? LastClipboardText { get; set; }
    public string? LastMessage { get; set; }
    public bool AnySucceeded => Results.Any(r => r.Success && !r.Cancelled);
    public bool AnyOpenedWindow => Results.Any(r => r.OpensWindow && !r.Cancelled);
    public List<string> Errors => Results.Where(r => !r.Success && !r.Cancelled).Select(r => r.Message).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
}

public interface IDestinationHandler
{
    string Id { get; }
    bool IsAvailable(AppSettings settings, ExportContext ctx);
    Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct);
}

/// <summary>
/// Executes destinations sequentially in the requested order. Sequential execution guarantees deterministic
/// clipboard contents. A failing destination is logged and collected in the summary but never aborts the rest.
/// Cancellation via CancellationToken (or a handler returning Cancelled) stops remaining steps cleanly.
/// </summary>
public sealed class DestinationDispatcher
{
    private readonly IReadOnlyDictionary<string, IDestinationHandler> _handlers;

    public DestinationDispatcher(IEnumerable<IDestinationHandler> handlers)
    {
        var dict = new Dictionary<string, IDestinationHandler>(StringComparer.OrdinalIgnoreCase);
        foreach (IDestinationHandler h in handlers)
            dict[h.Id] = h;
        _handlers = dict;
    }

    public IDestinationHandler? Find(string id) =>
        _handlers.TryGetValue(id, out IDestinationHandler? h) ? h : null;

    public List<IDestinationHandler> GetAvailableInOrder(AppSettings settings, ExportContext ctx, IEnumerable<string> orderedIds)
    {
        var list = new List<IDestinationHandler>();
        foreach (string id in orderedIds)
        {
            if (!_handlers.TryGetValue(id, out IDestinationHandler? h)) continue;
            bool available;
            try { available = h.IsAvailable(settings, ctx); }
            catch { available = false; }
            if (available) list.Add(h);
        }
        return list;
    }

    public async Task<DestinationDispatchSummary> RunAsync(
        AppSettings settings,
        ExportContext ctx,
        IEnumerable<string> destinationIds,
        CancellationToken ct = default)
    {
        ctx.Settings = settings;
        var summary = new DestinationDispatchSummary { Context = ctx };

        foreach (string rawId in destinationIds ?? Enumerable.Empty<string>())
        {
            if (ct.IsCancellationRequested)
            {
                summary.Cancelled = true;
                break;
            }

            string id = rawId.Trim().ToLowerInvariant();
            if (!DestinationRegistry.IsDestinationEnabled(settings, id)) continue;
            if (!_handlers.TryGetValue(id, out IDestinationHandler? handler))
            {
                AppLog.Warn($"Unknown destination '{id}' skipped.");
                continue;
            }

            bool available;
            try { available = handler.IsAvailable(settings, ctx); }
            catch (Exception ex)
            {
                AppLog.Warn($"Destination '{id}' availability check failed: {ex.Message}");
                available = false;
            }
            if (!available) continue;

            DestinationResult result;
            try
            {
                AppLog.Info($"Running destination '{id}' ({ctx.Width}x{ctx.Height}).");
                result = await handler.ExecuteAsync(ctx, ct); // Keep SynchronizationContext for UI handlers.
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                summary.Cancelled = true;
                break;
            }
            catch (Exception ex)
            {
                AppLog.Error($"Destination '{id}' failed; continuing remaining destinations.", ex);
                result = DestinationResult.Fail(id, ex.Message);
            }

            summary.Results.Add(result);
            if (!string.IsNullOrWhiteSpace(result.OutputPath)) summary.LastOutputPath = result.OutputPath;
            if (!string.IsNullOrWhiteSpace(result.Url)) summary.LastUrl = result.Url;
            if (!string.IsNullOrWhiteSpace(result.ClipboardText)) summary.LastClipboardText = result.ClipboardText;
            if (!string.IsNullOrWhiteSpace(result.Message)) summary.LastMessage = result.Message;

            if (result.Cancelled)
            {
                summary.Cancelled = true;
                break;
            }
        }

        return summary;
    }
}

/// <summary>Shared services and callbacks used by the built-in M12 destination handlers.</summary>
public sealed record DestinationDependencies
{
    public Func<AppSettings> SettingsProvider { get; init; } = () => new AppSettings();
    public HistoryStore? History { get; init; }
    public OcrService? Ocr { get; init; }
    public UploadService? Upload { get; init; }

    /// <summary>Shows EditorWindow for ctx.PngBytes; returns edited PNG bytes (or null on cancel) and updates Library.</summary>
    public Func<ExportContext, Task<byte[]?>>? OpenEditorAsync { get; init; }
}

public static class DestinationCatalog
{
    /// <summary>Picker display order includes the available print and upload destinations.</summary>
    public static readonly string[] PickerOrder =
        ["open_editor", "save_direct", "save_as", "copy_image", "copy_ocr", "print", "upload", "copy_path"];

    public static List<string> BuildPickerOrder(AppSettings settings) =>
        DestinationRegistry.FilterAvailableIds(settings,
            PickerOrder.Concat(VisibleExternalIds(settings)).Concat(VisibleM16Ids(settings)));

    public static List<string> BuildEditorOrder(AppSettings settings) =>
        DestinationRegistry.FilterAvailableIds(settings,
            ["save_direct", "save_as", "copy_image", "copy_ocr", "print", "upload", "copy_path",
             .. VisibleExternalIds(settings), .. VisibleM16Ids(settings)]);

    private static IEnumerable<string> VisibleExternalIds(AppSettings? settings) =>
        settings?.ExternalCommands.Where(c => c.ShowInMenu).Select(c => ExternalCommandDestinationHandler.DestinationIdFor(c.Id))
        ?? Enumerable.Empty<string>();

    private static IEnumerable<string> VisibleM16Ids(AppSettings? settings)
    {
        if (DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.Win10Extras) && WindowsShareService.IsSupported())
            yield return "win_share";
        if (DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.Email)) yield return "email";
        if (DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.Imgur)) yield return "imgur";
        if (DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.Office))
            foreach (string id in DestinationRegistry.Modules.First(m => m.PluginId == DestinationRegistry.Office).DestinationIds)
                yield return id;
    }

    public static string LabelFor(string id, AppSettings? settings = null)
    {
        if (id.StartsWith(ExternalCommandDestinationHandler.Prefix, StringComparison.OrdinalIgnoreCase))
        {
            string? name = settings?.ExternalCommands
                .FirstOrDefault(c => ExternalCommandDestinationHandler.DestinationIdFor(c.Id).Equals(id, StringComparison.OrdinalIgnoreCase))
                ?.Name;
            return name ?? id;
        }

        return id switch
        {
            "open_editor" => Localizer.Instance.Get("Dest_OpenEditor"),
            "save_direct" => Localizer.Instance.Get("Dest_SaveDirect"),
            "save_as" => Localizer.Instance.Get("Dest_SaveAs"),
            "copy_image" => Localizer.Instance.Get("Dest_CopyImage"),
            "copy_ocr" => Localizer.Instance.Get("Dest_CopyOcr"),
            "copy_path" => Localizer.Instance.Get("Dest_CopyPath"),
            "print" => Localizer.Instance.Get("Dest_Print"),
            "upload" => Localizer.Instance.Get("Dest_Upload"),
            "imgur" => Localizer.Instance.Get("Dest_Imgur"),
            "win_share" => Localizer.Instance.Get("Dest_WinShare"),
            "email" => Localizer.Instance.Get("Dest_Email"),
            "office_word" => Localizer.Instance.Get("Dest_OfficeWord"),
            "office_excel" => Localizer.Instance.Get("Dest_OfficeExcel"),
            "office_powerpoint" => Localizer.Instance.Get("Dest_OfficePowerpoint"),
            "office_outlook" => Localizer.Instance.Get("Dest_OfficeOutlook"),
            "office_onenote" => Localizer.Instance.Get("Dest_OfficeOneNote"),
            _ => id
        };
    }

    public static string ShortGlyphFor(string id) => id.StartsWith(ExternalCommandDestinationHandler.Prefix, StringComparison.OrdinalIgnoreCase) ? "↗" : id switch
    {
        "open_editor" => "✎",
        "save_direct" => "↓",
        "save_as" => "▤",
        "copy_image" => "⧉",
        "copy_ocr" => "T",
        "copy_path" => "🔗",
        "upload" => "⇧",
        "print" => "P",
        "imgur" => "I",
        "win_share" => "⇗",
        "email" => "@",
        "office_word" => "W",
        "office_excel" => "X",
        "office_powerpoint" => "P",
        "office_outlook" => "O",
        "office_onenote" => "N",
        _ => "•"
    };
}
