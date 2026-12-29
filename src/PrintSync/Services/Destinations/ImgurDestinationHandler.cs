using PrintSync.Services.Export;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Destinations;

public sealed class ImgurDestinationHandler : IDestinationHandler
{
    private readonly DestinationDependencies _deps;
    private readonly ImgurClient? _client;

    public ImgurDestinationHandler(DestinationDependencies deps, ImgurClient? client = null)
    {
        _deps = deps;
        _client = client;
    }

    public string Id => "imgur";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        DestinationRegistry.IsDestinationEnabled(settings, Id)
        && ImgurClient.IsConfigured(settings) && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        AppSettings settings = ctx.Settings;
        ImgurClient client = _client ?? new ImgurClient();
        ExportFormat format = ImageEncoder.Parse(settings.ImgurUploadFormat);
        ImageEncodeOptions options = ImageEncodeOptions.FromSettings(settings) with
        {
            JpegQuality = settings.ImgurUploadJpegQuality,
            ReduceColorsTo256 = settings.ImgurReduceColors
        };
        byte[] data = await ImageEncoder.EncodeAsync(ctx.PngBytes, format, options, new ProcessRunner(), ct);
        string baseName = DestinationSaveHelper.BuildBaseName(settings, ctx);
        string fileName = baseName + "." + ImageEncoder.Extension(format);
        var request = new UploadRequest(data, fileName, ImageEncoder.MimeType(format), format.ToString().ToLowerInvariant(), ctx.Width, ctx.Height);

        string? title = null;
        if (settings.ImgurAddTitle)
            title = FilenameTemplate.Expand(settings.ImgurTitlePattern, new FilenameContext
            {
                Now = DateTime.Now, Title = ctx.Title, AppName = ctx.AppName, Mode = ctx.Mode,
                Width = ctx.Width, Height = ctx.Height, Counter = settings.FilenameCounter
            }, settings.TitleFixRules, settings.CleanWindowTitles);

        ImgurUploadResult result = await client.UploadAsync(request, ImgurClient.ConfigFrom(settings),
            settings.ImgurUsePageLink, title, settings.ImgurAddFilename ? fileName : null, ct);

        bool copied = false;
        if (settings.ImgurCopyLinkToClipboard && !string.IsNullOrWhiteSpace(result.Url))
            copied = await ClipboardHelper.CopyTextAsync(result.Url, ct);

        try
        {
            _deps.History?.AddUpload(new UploadRecord
            {
                CaptureId = ctx.SourceRecordId,
                Provider = "Imgur",
                Url = result.Url,
                DirectUrl = result.DirectUrl,
                RemoteId = result.Id,
                DeleteToken = result.DeleteHash,
                FileName = fileName,
                Timestamp = DateTimeOffset.Now
            });
            _deps.History?.TrimUploads(settings.MaxUploadHistory);
        }
        catch (Exception ex) { AppLog.Warn("Failed to record Imgur upload in HistoryStore: " + ex.Message); }

        return new DestinationResult
        {
            Success = true,
            DestinationId = Id,
            Message = Localizer.Instance.Get("Dest_LinkCopied"),
            Url = result.Url,
            ClipboardText = copied ? result.Url : null
        };
    }
}
