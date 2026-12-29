using System.IO;
using System.Windows;
using Microsoft.Win32;
using PrintSync.Services.Export;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Ocr;
using Application = System.Windows.Application;
using Drawing = System.Drawing;

namespace PrintSync.Services.Destinations;

internal static class DestinationSaveHelper
{
    public static ExportFormat FormatForExtension(string path, ExportFormat fallback) =>
        SaveDialogFormats.FormatForExtension(path, fallback);

    public static string NormalizeExportExtension(string path, ExportFormat fallback) =>
        SaveDialogFormats.NormalizePath(path, fallback);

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
        {
            dir = AppSettings.DefaultOutputDirectory;
            try { Directory.CreateDirectory(dir); }
            catch { dir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop); }
        }

        return new SaveFileDialog
        {
            Title = Localizer.Instance.Get("Dialog_SaveCapture"),
            Filter = SaveDialogFormats.BuildFilter(),
            FilterIndex = SaveDialogFormats.GetFilterIndex(defaultFormat),
            DefaultExt = "." + ImageEncoder.Extension(defaultFormat),
            AddExtension = true,
            InitialDirectory = dir,
            FileName = baseFileName
        };
    }

    public static ExportFormat FormatFromFilterIndex(int index) => SaveDialogFormats.GetFormatAtFilterIndex(index);

    public static void RecordAfterExport(AppSettings settings, string path)
    {
        settings.LastExportedFilePath = path;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir)) settings.LastExportDirectory = dir;
        if (settings.TemplateUsesCounter) settings.AdvanceFilenameCounter();
    }

    public static void PersistAfterExport(AppSettings settings, string path)
    {
        RecordAfterExport(settings, path);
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
        if (_deps.OpenEditorAsync is null) return DestinationResult.Fail(Id, Localizer.Instance.Get("Error_EditorUnavailable"));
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
    private readonly Action<AppSettings, string> _persistAfterSave;

    public SaveDirectDestinationHandler() : this(DestinationSaveHelper.PersistAfterExport) { }

    internal SaveDirectDestinationHandler(Action<AppSettings, string> persistAfterSave) =>
        _persistAfterSave = persistAfterSave ?? throw new ArgumentNullException(nameof(persistAfterSave));

    public string Id => "save_direct";

    public bool IsAvailable(AppSettings settings, ExportContext ctx) =>
        !string.IsNullOrWhiteSpace(settings.EffectiveOutputDirectory) && ctx.PngBytes.Length > 0;

    public async Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
    {
        AppSettings settings = ctx.Settings;
        ct.ThrowIfCancellationRequested();

        ExportFormat defaultFormat = ImageEncoder.Parse(settings.ExportFormat);
        string? automaticPath = ctx.GetCurrentAutomaticSavePath();
        if (!string.IsNullOrWhiteSpace(automaticPath) && File.Exists(automaticPath)
            && DestinationSaveHelper.FormatForExtension(automaticPath, defaultFormat) == defaultFormat)
        {
            ctx.OutputPath = automaticPath;
            string? existingClipboard = null;
            if (settings.CopyPathToClipboardOnSave && await ClipboardHelper.CopyTextAsync(automaticPath, ct))
                existingClipboard = automaticPath;
            return DestinationResult.Ok(Id, Localizer.Instance.Format("Status_SavedShort", Path.GetFileName(automaticPath)),
                outputPath: automaticPath, clipboardText: existingClipboard);
        }

        string directory = settings.EffectiveOutputDirectory;
        Directory.CreateDirectory(directory);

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
        byte[] encoded = await ImageEncoder.EncodeAsync(ctx.PngBytes, chosenFormat, ImageEncodeOptions.FromSettings(settings), new ProcessRunner(), ct);
        await File.WriteAllBytesAsync(target, encoded, ct);

        ctx.OutputPath = target;
        _persistAfterSave(settings, target);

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

        string path = SaveDialogFormats.NormalizePath(dialog.FileName, DestinationSaveHelper.FormatFromFilterIndex(dialog.FilterIndex));
        ExportFormat format = DestinationSaveHelper.FormatForExtension(path, defaultFormat);
        ImageEncodeOptions? encodeOptions = QualityPromptHelper.ApplyInteractiveQuality(settings, format, Application.Current?.MainWindow);
        if (encodeOptions is null)
            return DestinationResult.Cancel(Id, Localizer.Instance.Get("Dest_Cancelled"));
        byte[] encoded = await ImageEncoder.EncodeAsync(ctx.PngBytes, format, encodeOptions, new ProcessRunner(), ct);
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
        if (_deps.Ocr is null) return DestinationResult.Fail(Id, Localizer.Instance.Get("Error_OcrUnavailable"));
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
        if (_deps.Upload is null) return DestinationResult.Fail(Id, Localizer.Instance.Get("Error_UploadUnavailable"));

        ExportFormat format = ImageEncoder.Parse(settings.ExportFormat);
        byte[] data = await ImageEncoder.EncodeAsync(ctx.PngBytes, format, options: null, cancellationToken: ct);
        string fileName = DestinationSaveHelper.BuildBaseName(settings, ctx) + "." + ImageEncoder.Extension(format);
        var request = new UploadRequest(data, fileName, ImageEncoder.MimeType(format), format.ToString().ToLowerInvariant(), ctx.Width, ctx.Height);

        UploadResult result = await _deps.Upload.UploadAsync(settings, request, ct);
        if (settings.TemplateUsesCounter)
        {
            settings.AdvanceFilenameCounter();
            try { settings.Save(); }
            catch (Exception ex) { AppLog.Warn("Could not save settings after advancing the filename counter", ex); }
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
            _deps.History?.TrimUploads(settings.MaxUploadHistory);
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
    public static List<IDestinationHandler> CreateHandlers(DestinationDependencies deps)
    {
        var handlers = new List<IDestinationHandler>
        {
            new OpenEditorDestinationHandler(deps),
            new SaveDirectDestinationHandler(),
            new SaveAsDestinationHandler(),
            new CopyImageDestinationHandler(),
            new CopyOcrDestinationHandler(deps),
            new CopyPathDestinationHandler(),
            new PrintDestinationHandler(),
            new UploadDestinationHandler(deps)
        };

        AppSettings settings;
        try { settings = deps.SettingsProvider() ?? new AppSettings(); }
        catch { settings = new AppSettings(); }

        if (DestinationRegistry.IsDestinationEnabled(settings, "win_share"))
            handlers.Add(new WindowsShareDestinationHandler());
        if (DestinationRegistry.IsDestinationEnabled(settings, "email"))
            handlers.Add(new EmailDestinationHandler());
        if (DestinationRegistry.IsDestinationEnabled(settings, "imgur"))
            handlers.Add(new ImgurDestinationHandler(deps));
        if (DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.Office))
            handlers.AddRange(OfficeDestinationHandler.CreateHandlers()
                .Where(h => DestinationRegistry.IsDestinationEnabled(settings, h.Id)));

        if (DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.ExternalCommands)
            && settings.ExternalCommands is not null)
            foreach (ExternalCommandDefinition definition in settings.ExternalCommands)
                if (DestinationRegistry.IsDestinationEnabled(settings, ExternalCommandDestinationHandler.DestinationIdFor(definition.Id)))
                    handlers.Add(new ExternalCommandDestinationHandler(definition));

        return handlers;
    }
}
