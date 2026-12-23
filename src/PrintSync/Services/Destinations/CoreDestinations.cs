using System.IO;
using System.Windows;
using Microsoft.Win32;
using PrintSync.Services.Export;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Ocr;
using Application = System.Windows.Application;
using Drawing = System.Drawing;

namespace PrintSync.Services.Destinations;

internal static class DestinationSaveHelper
{
    public static ExportFormat FormatForExtension(string path, ExportFormat fallback) =>
        Path.GetExtension(path)?.ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => ExportFormat.Jpeg,
            ".webp" => ExportFormat.Webp,
            ".png" => ExportFormat.Png,
            _ => fallback
        };

    public static string NormalizeExportExtension(string path, ExportFormat fallback)
    {
        string ext = Path.GetExtension(path)?.ToLowerInvariant() ?? "";
        if (ext is ".png" or ".jpg" or ".jpeg" or ".webp") return path;
        return Path.ChangeExtension(path, "." + ImageEncoder.Extension(fallback));
    }

    public static string BuildBaseName(AppSettings settings, ExportContext ctx) =>
        settings.BuildFileName(new FilenameContext
        {
            Now = DateTime.Now,
            Title = ctx.Title,
            AppName = ctx.AppName,
            Mode = ctx.Mode,
            Width = ctx.Width,
            Height = ctx.Height,
            Counter = settings.FilenameCounter
        });

    public static SaveFileDialog CreateSaveDialog(string? initialDir, string baseFileName, ExportFormat defaultFormat)
    {
        string dir = initialDir ?? "";
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

        return new SaveFileDialog
        {
            Title = Localizer.Instance.Get("Dialog_SaveCapture"),
            Filter = "PNG image (*.png)|*.png|JPEG image (*.jpg)|*.jpg|WebP image (*.webp)|*.webp",
            FilterIndex = defaultFormat switch
            {
                ExportFormat.Jpeg => 2,
                ExportFormat.Webp => 3,
                _ => 1
            },
            DefaultExt = "." + ImageEncoder.Extension(defaultFormat),
            AddExtension = true,
            InitialDirectory = dir,
            FileName = baseFileName
        };
    }

    public static ExportFormat FormatFromFilterIndex(int index) => index switch
    {
        2 => ExportFormat.Jpeg,
        3 => ExportFormat.Webp,
        _ => ExportFormat.Png
    };

    public static void PersistAfterExport(AppSettings settings, string path)
    {
        settings.LastExportedFilePath = path;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) settings.LastExportDirectory = dir;
        if (settings.TemplateUsesCounter) settings.AdvanceFilenameCounter();
        try { settings.Save(); }
        catch (Exception ex) { AppLog.Warn("Failed to persist settings after export: " + ex.Message); }
    }

    public static bool ShowSaveDialogModal(Window? dialogOwner, SaveFileDialog dialog) =>
        dialogOwner is { IsVisible: true } ? dialog.ShowDialog(dialogOwner) == true : dialog.ShowDialog() == true;
}

public sealed class OpenEditorDestinationHandler : IDestinationHandler
{
    private readonly DestinationDependencies _deps;

    public OpenEditorDestinationHandler(DestinationDependencies deps) => _deps = deps;

    public string Id => "open_editor";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        _deps.OpenEditorAsync is not null && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        if (_deps.OpenEditorAsync is null) return DestinationResult.Fail(Id, "Editor unavailable.");
        ct.ThrowIfCancellationRequested();

        byte[]? edited = await _deps.OpenEditorAsync(ctx);
        if (edited is null || edited.Length == 0)
            return DestinationResult.Cancel(Id, Localizer.Instance.Get("Dest_Cancelled"));

        using (var ms = new MemoryStream(edited, writable: false))
        using (var bmp = new Drawing.Bitmap(ms))
        {
            ctx.UpdateImage(edited, bmp.Width, bmp.Height);
        }

        return DestinationResult.Ok(Id, Localizer.Instance.Get("Status_EditedSavedShort"), opensWindow: true);
    }
}

public sealed class SaveDirectDestinationHandler : IDestinationHandler
{
    public string Id => "save_direct";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        !string.IsNullOrWhiteSpace(settings.EffectiveOutputDirectory) && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        AppSettings settings = ctx.Settings;
        ct.ThrowIfCancellationRequested();

        string directory = settings.EffectiveOutputDirectory;
        Directory.CreateDirectory(directory);

        ExportFormat defaultFormat = ImageEncoder.Parse(settings.ExportFormat);
        string baseName = DestinationSaveHelper.BuildBaseName(settings, ctx);

        string? target = OutputPathResolver.Resolve(
            directory, baseName, "." + ImageEncoder.Extension(defaultFormat), settings.OutputFileIfExists, File.Exists,
            existing =>
            {
                var dialog = DestinationSaveHelper.CreateSaveDialog(directory, Path.GetFileName(existing), defaultFormat);
                bool ok = DestinationSaveHelper.ShowSaveDialogModal(Application.Current?.MainWindow!, dialog);
                return ok ? dialog.FileName : null;
            });

        if (string.IsNullOrWhiteSpace(target))
            return DestinationResult.Cancel(Id, Localizer.Instance.Get("Dest_Cancelled"));

        target = DestinationSaveHelper.NormalizeExportExtension(target, defaultFormat);
        ExportFormat chosenFormat = DestinationSaveHelper.FormatForExtension(target, defaultFormat);
        byte[] encoded = ImageEncoder.Encode(ctx.PngBytes, chosenFormat);
        await File.WriteAllBytesAsync(target, encoded, ct);

        ctx.OutputPath = target;
        DestinationSaveHelper.PersistAfterExport(settings, target);

        string? clipText = null;
        if (settings.CopyPathToClipboardOnSave && await ClipboardHelper.CopyTextAsync(target, ct))
            clipText = target;

        string msg = Localizer.Instance.Format("Status_SavedShort", Path.GetFileName(target));
        return DestinationResult.Ok(Id, msg, outputPath: target, clipboardText: clipText);
    }
}

public sealed class SaveAsDestinationHandler : IDestinationHandler
{
    public string Id => "save_as";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) => ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        AppSettings settings = ctx.Settings;
        ct.ThrowIfCancellationRequested();

        ExportFormat defaultFormat = ImageEncoder.Parse(settings.ExportFormat);
        string baseName = DestinationSaveHelper.BuildBaseName(settings, ctx);
        string initialDir = !string.IsNullOrWhiteSpace(settings.LastExportDirectory) && Directory.Exists(settings.LastExportDirectory)
            ? settings.LastExportDirectory
            : settings.EffectiveOutputDirectory;

        var dialog = DestinationSaveHelper.CreateSaveDialog(initialDir, baseName, defaultFormat);
        if (!DestinationSaveHelper.ShowSaveDialogModal(Application.Current?.MainWindow!, dialog))
            return DestinationResult.Cancel(Id, Localizer.Instance.Get("Dest_Cancelled"));

        string path = Path.ChangeExtension(dialog.FileName, ImageEncoder.Extension(DestinationSaveHelper.FormatFromFilterIndex(dialog.FilterIndex)));
        ExportFormat format = DestinationSaveHelper.FormatForExtension(path, defaultFormat);
        byte[] encoded = ImageEncoder.Encode(ctx.PngBytes, format);
        await File.WriteAllBytesAsync(path, encoded, ct);

        ctx.OutputPath = path;
        DestinationSaveHelper.PersistAfterExport(settings, path);

        string? clipText = null;
        if (settings.CopyPathToClipboardOnSave && await ClipboardHelper.CopyTextAsync(path, ct))
            clipText = path;

        return DestinationResult.Ok(Id, Localizer.Instance.Format("Status_SavedShort", Path.GetFileName(path)), outputPath: path, clipboardText: clipText);
    }
}

public sealed class CopyImageDestinationHandler : IDestinationHandler
{
    public string Id => "copy_image";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) => ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        bool copied = await ClipboardHelper.CopyImageAsync(ctx.PngBytes, ctx.Settings.ClipboardFormats, ct);
        return copied
            ? DestinationResult.Ok(Id, Localizer.Instance.Get("Status_ImageCopied"))
            : DestinationResult.Fail(Id, Localizer.Instance.Get("Status_ClipboardCopyFailed"));
    }
}

public sealed class CopyOcrDestinationHandler : IDestinationHandler
{
    private readonly DestinationDependencies _deps;

    public CopyOcrDestinationHandler(DestinationDependencies deps) => _deps = deps;

    public string Id => "copy_ocr";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) => _deps.Ocr is not null && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        if (_deps.Ocr is null) return DestinationResult.Fail(Id, "OCR unavailable.");
        OcrResult result = await _deps.Ocr.RecognizeAsync(ctx.PngBytes, ct);
        string text = result.Text.Trim();
        ctx.LastOcrText = text;

        if (text.Length == 0)
            return DestinationResult.Fail(Id, Localizer.Instance.Format("Status_OcrNoText", result.ProviderName));

        if (_deps.History is not null && ctx.SourceRecordId is long id)
        {
            try { _deps.History.SetOcrText(id, text); }
            catch (Exception ex) { AppLog.Warn("Failed to store OCR text in Library: " + ex.Message); }
        }

        bool copied = await ClipboardHelper.CopyTextAsync(text, ct);
        return copied
            ? DestinationResult.Ok(Id, Localizer.Instance.Get("Dest_TextCopied"), clipboardText: text)
            : DestinationResult.Fail(Id, Localizer.Instance.Get("Status_ClipboardCopyFailed"));
    }
}

public sealed class CopyPathDestinationHandler : IDestinationHandler
{
    public string Id => "copy_path";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) => ctx.PngBytes.Length > 0 || ctx.OutputPath is not null;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        string? path = ctx.OutputPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            var saveDirect = new SaveDirectDestinationHandler();
            DestinationResult saved = await saveDirect.ExecuteAsync(ctx, ct);
            if (!saved.Success || string.IsNullOrWhiteSpace(ctx.OutputPath))
                return DestinationResult.Cancel(Id, Localizer.Instance.Get("Dest_Cancelled"));
            path = ctx.OutputPath;
        }

        bool copied = await ClipboardHelper.CopyTextAsync(path!, ct);
        return copied
            ? DestinationResult.Ok(Id, Localizer.Instance.Get("Dest_PathCopied"), outputPath: path, clipboardText: path)
            : DestinationResult.Fail(Id, Localizer.Instance.Get("Status_ClipboardCopyFailed"));
    }
}

public sealed class UploadDestinationHandler : IDestinationHandler
{
    private readonly DestinationDependencies _deps;

    public UploadDestinationHandler(DestinationDependencies deps) => _deps = deps;

    public string Id => "upload";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        _deps.Upload is not null && UploadService.IsConfigured(settings) && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        AppSettings settings = ctx.Settings;
        if (_deps.Upload is null) return DestinationResult.Fail(Id, "Upload service unavailable.");

        ExportFormat format = ImageEncoder.Parse(settings.ExportFormat);
        byte[] data = ImageEncoder.Encode(ctx.PngBytes, format);
        string fileName = DestinationSaveHelper.BuildBaseName(settings, ctx) + "." + ImageEncoder.Extension(format);
        var request = new UploadRequest(data, fileName, ImageEncoder.MimeType(format), format.ToString().ToLowerInvariant(), ctx.Width, ctx.Height);

        UploadResult result = await _deps.Upload.UploadAsync(settings, request, ct);
        if (settings.TemplateUsesCounter)
        {
            settings.AdvanceFilenameCounter();
            try { settings.Save(); } catch { }
        }

        bool copied = false;
        if (!string.IsNullOrWhiteSpace(result.Url))
            copied = await ClipboardHelper.CopyTextAsync(result.Url, ct);

        try
        {
            _deps.History?.AddUpload(new UploadRecord
            {
                CaptureId = ctx.SourceRecordId,
                Provider = result.ProviderName,
                Url = result.Url ?? "",
                DirectUrl = result.Url ?? "",
                FileName = fileName,
                Timestamp = DateTimeOffset.Now
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to record upload in HistoryStore: " + ex.Message);
        }

        string message = !string.IsNullOrWhiteSpace(result.Url)
            ? Localizer.Instance.Get("Dest_LinkCopied")
            : Localizer.Instance.Format("Status_UploadedNoLink", result.ProviderName);

        return new DestinationResult
        {
            Success = true,
            DestinationId = Id,
            Message = message,
            Url = result.Url,
            ClipboardText = copied ? result.Url : null
        };
    }
}

public static class CoreDestinationFactory
{
    public static List<IDestinationHandler> CreateHandlers(DestinationDependencies deps) =>
    [
        new OpenEditorDestinationHandler(deps),
        new SaveDirectDestinationHandler(),
        new SaveAsDestinationHandler(),
        new CopyImageDestinationHandler(),
        new CopyOcrDestinationHandler(deps),
        new CopyPathDestinationHandler(),
        new UploadDestinationHandler(deps)
    ];
}
