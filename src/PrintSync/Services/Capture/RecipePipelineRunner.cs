using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services.Destinations;
using PrintSync.Services.Editor;
using PrintSync.Services.Export;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Ocr;

namespace PrintSync.Services.Capture;

public sealed class RecipeStepLog
{
    public int Index { get; init; }
    public string Type { get; init; } = "";
    public string Status { get; init; } = "ok"; // ok | failed | skipped | cancelled
    public string Message { get; init; } = "";
    public long ElapsedMs { get; init; }
}

public sealed class RecipeRunResult
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }
    public byte[]? ImagePng { get; init; }
    public string? SavedPath { get; init; }
    public string? Url { get; init; }
    public string? TextResult { get; init; }
    public IReadOnlyList<RecipeStepLog> StepsLog { get; init; } = [];
    public bool EmergencySaved { get; init; }
}

public sealed class RecipePipelineDependencies
{
    public OcrService? Ocr { get; init; }
    /// <summary>Captures a new image for a Capture step; return null when the user cancelled the capture.</summary>
    public Func<RecipeStep, CancellationToken, Task<Bitmap?>>? CaptureAsync { get; init; }
    public Func<AppSettings> SettingsProvider { get; init; } = () => new AppSettings();
    public DestinationDependencies DestinationDeps { get; init; } = new();
    /// <summary>Optional override of destination handlers (tests); default uses CoreDestinationFactory with DestinationDeps.</summary>
    public IReadOnlyList<IDestinationHandler>? Handlers { get; init; }
    /// <summary>Emergency save of the current image when a recipe aborts on error (never lose the capture).</summary>
    public Action<byte[], string>? EmergencySave { get; init; }
    /// <summary>Interactive confirmation for UserPrompt steps when Headless=false. Null falls back to AutoConfirmInHeadless.</summary>
    public Func<RecipeStep, bool>? ConfirmPrompt { get; init; }
    public bool Headless { get; init; } = true;
}

/// <summary>
/// Executes linear recipe steps (Capture, Delay, Redact, Annotate, Effect, Ocr, Destination, Post, UserPrompt)
/// sequentially, honouring per-step OnError (abort with emergency Library save vs continue).
/// </summary>
public static class RecipePipelineRunner
{
    private sealed class RecipeCancelledException : Exception
    {
        public RecipeCancelledException(string? message = null) : base(message ?? Localizer.Instance.Get("Recipe_Log_Cancelled")) { }
    }

    public static async Task<RecipeRunResult> RunAsync(CaptureRecipe recipe, RecipePipelineDependencies deps, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(deps);
        List<RecipeStep> steps = RecipeMigrator.ToSteps(recipe);
        var logs = new List<RecipeStepLog>();
        byte[]? png = null;
        int width = 0, height = 0;
        string? savedPath = null, url = null, textResult = null;

        for (int index = 0; index < steps.Count; index++)
        {
            RecipeStep step = steps[index];
            var sw = Stopwatch.StartNew();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (step.Type)
                {
                    case RecipeStep.TypeCapture:
                    {
                        if (deps.CaptureAsync is null) throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_CaptureUnavailable"));
                        if (step.DelayMs > 0) await Task.Delay(step.DelayMs, cancellationToken).ConfigureAwait(false);
                        using Bitmap? captured = await deps.CaptureAsync(step, cancellationToken).ConfigureAwait(false);
                        if (captured is null) throw new RecipeCancelledException(Localizer.Instance.Get("Recipe_Error_CaptureCancelled"));
                        png = ScreenCapture.ToPng(captured);
                        width = captured.Width;
                        height = captured.Height;
                        break;
                    }
                    case RecipeStep.TypeDelay:
                        if (step.DelayMs > 0) await Task.Delay(step.DelayMs, cancellationToken).ConfigureAwait(false);
                        break;
                    case RecipeStep.TypeRedact:
                        (png, width, height) = await ApplyRedactAsync(step, png, width, height, deps, cancellationToken).ConfigureAwait(false);
                        break;
                    case RecipeStep.TypeAnnotate:
                        (png, width, height) = ApplyAnnotate(step, png, width, height);
                        break;
                    case RecipeStep.TypeEffect:
                        (png, width, height) = ApplyEffect(step, png);
                        break;
                    case RecipeStep.TypeOcr:
                    {
                        EnsureImage(png);
                        if (deps.Ocr is null) throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_OcrUnavailable"));
                        OcrResult ocr = await deps.Ocr.RecognizeAsync(png!, cancellationToken).ConfigureAwait(false);
                        textResult = ocr.Text ?? "";
                        if (step.Target == "clipboard")
                            await ClipboardHelper.CopyTextAsync(textResult, cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    case RecipeStep.TypeDestination:
                    case RecipeStep.TypePost:
                    {
                        EnsureImage(png);
                        string destinationId = step.Type == RecipeStep.TypePost ? PostToDestinationId(step.PostAction) : step.DestinationId;
                        if (string.IsNullOrWhiteSpace(destinationId))
                        {
                            sw.Stop();
                            logs.Add(new RecipeStepLog { Index = index, Type = step.Type, Status = "skipped", Message = Localizer.Instance.Get("Recipe_Log_NotApplicable"), ElapsedMs = sw.ElapsedMilliseconds });
                            continue;
                        }
                        AppSettings settings = deps.SettingsProvider() ?? new AppSettings();
                        var ctx = new ExportContext
                        {
                            Settings = settings,
                            PngBytes = png!,
                            Width = width,
                            Height = height,
                            Title = recipe.Name,
                            Mode = "recipe"
                        };
                        IReadOnlyList<IDestinationHandler> handlers = deps.Handlers ?? CoreDestinationFactory.CreateHandlers(deps.DestinationDeps);
                        var dispatcher = new DestinationDispatcher(handlers);
                        DestinationDispatchSummary summary = await dispatcher.RunAsync(settings, ctx, [destinationId], cancellationToken).ConfigureAwait(false);
                        if (summary.Cancelled) throw new RecipeCancelledException(Localizer.Instance.Get("Recipe_Error_DestinationCancelled"));
                        if (summary.Errors.Count > 0 || !summary.AnySucceeded)
                            throw new InvalidOperationException(summary.Errors.FirstOrDefault()
                                ?? Localizer.Instance.Format("Recipe_Error_DestinationFailed", destinationId));
                        png = ctx.PngBytes;
                        width = ctx.Width;
                        height = ctx.Height;
                        if (!string.IsNullOrWhiteSpace(summary.LastOutputPath)) savedPath = summary.LastOutputPath;
                        if (!string.IsNullOrWhiteSpace(summary.LastUrl)) url = summary.LastUrl;
                        break;
                    }
                    case RecipeStep.TypeUserPrompt:
                    {
                        bool proceed = deps.Headless
                            ? step.AutoConfirmInHeadless
                            : deps.ConfirmPrompt?.Invoke(step) ?? step.AutoConfirmInHeadless;
                        if (!proceed) throw new RecipeCancelledException(Localizer.Instance.Get("Recipe_Error_UserDeclined"));
                        break;
                    }
                    default:
                        throw new InvalidOperationException(Localizer.Instance.Format("Recipe_Error_UnsupportedStep", step.Type));
                }

                sw.Stop();
                logs.Add(new RecipeStepLog { Index = index, Type = step.Type, Status = "ok", Message = step.Describe(), ElapsedMs = sw.ElapsedMilliseconds });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                sw.Stop();
                logs.Add(new RecipeStepLog { Index = index, Type = step.Type, Status = "cancelled", Message = Localizer.Instance.Get("Recipe_Log_Cancelled"), ElapsedMs = sw.ElapsedMilliseconds });
                return BuildResult(false, true, null, png, savedPath, url, textResult, logs, false);
            }
            catch (RecipeCancelledException ex)
            {
                sw.Stop();
                logs.Add(new RecipeStepLog { Index = index, Type = step.Type, Status = "cancelled", Message = ex.Message, ElapsedMs = sw.ElapsedMilliseconds });
                return BuildResult(false, true, ex.Message, png, savedPath, url, textResult, logs, false);
            }
            catch (Exception ex)
            {
                sw.Stop();
                logs.Add(new RecipeStepLog { Index = index, Type = step.Type, Status = "failed", Message = ex.Message, ElapsedMs = sw.ElapsedMilliseconds });
                AppLog.Warn($"Recipe '{recipe.Name}' step {index + 1} ({step.Type}) failed: {ex.Message}");
                if (step.OnError == "continue") continue;

                bool emergencySaved = false;
                if (png is not null && deps.EmergencySave is not null)
                {
                    try
                    {
                        deps.EmergencySave(png, recipe.Name);
                        emergencySaved = true;
                    }
                    catch (Exception saveEx)
                    {
                        AppLog.Error("Emergency Library save after recipe failure also failed", saveEx);
                    }
                }
                return BuildResult(false, false, ex.Message, png, savedPath, url, textResult, logs, emergencySaved);
            }
        }

        return BuildResult(true, false, null, png, savedPath, url, textResult, logs, false);
    }

    private static RecipeRunResult BuildResult(bool success, bool cancelled, string? error, byte[]? png, string? savedPath, string? url,
        string? textResult, List<RecipeStepLog> logs, bool emergencySaved) => new()
    {
        Success = success,
        Cancelled = cancelled,
        Error = error,
        ImagePng = png,
        SavedPath = savedPath,
        Url = url,
        TextResult = textResult,
        StepsLog = logs,
        EmergencySaved = emergencySaved
    };

    private static string PostToDestinationId(string? postAction) => postAction switch
    {
        CaptureRecipe.PostCopy => "copy_image",
        CaptureRecipe.PostEdit => "open_editor",
        CaptureRecipe.PostSaveDirect => "save_direct",
        CaptureRecipe.PostUpload => "upload",
        _ => ""
    };

    private static void EnsureImage(byte[]? png)
    {
        if (png is null || png.Length == 0) throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_NoImage"));
    }

    private static async Task<(byte[] Png, int Width, int Height)> ApplyRedactAsync(RecipeStep step, byte[]? png, int width, int height,
        RecipePipelineDependencies deps, CancellationToken ct)
    {
        EnsureImage(png);
        if (deps.Ocr is null) throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_OcrRequired"));
        OcrResult ocr = await deps.Ocr.RecognizeAsync(png!, ct).ConfigureAwait(false);
        RedactionRequest request;
        string? presetName = step.PresetName switch
        {
            RedactionPresets.EmailName => RedactionPresets.EmailName,
            RedactionPresets.PhoneName => RedactionPresets.PhoneName,
            RedactionPresets.IbanName => RedactionPresets.IbanName,
            RedactionPresets.CardName => RedactionPresets.CardName,
            _ => null
        };
        if (presetName is not null)
        {
            RedactionPreset preset = RedactionPresets.All.First(p => p.Name == presetName);
            request = preset.Request with { Effect = step.Effect, PaddingPx = step.PaddingPx };
        }
        else
        {
            request = new RedactionRequest
            {
                Pattern = step.Pattern ?? "",
                UseRegex = step.UseRegex,
                Effect = step.Effect,
                PaddingPx = step.PaddingPx
            };
        }

        RedactionSearchResult search = TextRedactionService.FindMatches(ocr, request);
        if (search.Warning is not null) throw new InvalidOperationException(Localizer.Instance.Format("Recipe_Error_PatternProblem", search.Warning));
        if (search.Matches.Count == 0)
        {
            if (step.FailIfNoMatches) throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_NoRedactionMatches"));
            return (png!, width, height);
        }

        using var doc = new EditorDocument(png!);
        foreach (RedactionMatch match in search.Matches)
            doc.AddAnnotation(TextRedactionService.CreateAnnotation(match, request, doc.Width, doc.Height));
        using Bitmap rendered = doc.Render();
        return (ScreenCapture.ToPng(rendered), rendered.Width, rendered.Height);
    }

    private static (byte[] Png, int Width, int Height) ApplyAnnotate(RecipeStep step, byte[]? png, int width, int height)
    {
        EnsureImage(png);
        if (step.Annotations is null || step.Annotations.Count == 0) return (png!, width, height);
        using var doc = new EditorDocument(png!);
        foreach (Annotation annotation in step.Annotations)
        {
            Annotation positioned = RecipeAnchorResolver.Position(annotation, step.RelativeAnchor, step.OffsetX, step.OffsetY, doc.Width, doc.Height);
            doc.AddAnnotation(positioned);
        }
        using Bitmap rendered = doc.Render();
        return (ScreenCapture.ToPng(rendered), rendered.Width, rendered.Height);
    }

    private static (byte[] Png, int Width, int Height) ApplyEffect(RecipeStep step, byte[]? png)
    {
        EnsureImage(png);
        using var input = new MemoryStream(png!, writable: false);
        using var source = new Bitmap(input);
        Bitmap result;
        switch (step.EffectName)
        {
            case "Border":
                result = EditorImageTransforms.AddBorder(source, step.EffectParam1 > 0 ? step.EffectParam1 : 12,
                    ColorParser.Parse(step.EffectColor, Color.White));
                break;
            case "DropShadow":
                result = EditorImageTransforms.AddDropShadow(source,
                    step.EffectParam1 > 0 ? step.EffectParam1 : 6,
                    step.EffectParam2 > 0 ? step.EffectParam2 : 6);
                break;
            case "Resize":
                result = ResizeBitmap(source, step.EffectParam1, step.EffectParam2);
                break;
            case "Grayscale":
            default:
            {
                result = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(result))
                    g.DrawImage(source, new Rectangle(0, 0, result.Width, result.Height), new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
                ImageEffects.Grayscale(result, new Rectangle(0, 0, result.Width, result.Height));
                break;
            }
        }
        try
        {
            return (ScreenCapture.ToPng(result), result.Width, result.Height);
        }
        finally { result.Dispose(); }
    }

    private static Bitmap ResizeBitmap(Bitmap source, int targetWidth, int targetHeight)
    {
        if (targetWidth <= 0 && targetHeight <= 0) throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_ResizeRequired"));
        double aspect = source.Width / (double)Math.Max(1, source.Height);
        int w = targetWidth > 0 ? targetWidth : (int)Math.Round(targetHeight * aspect);
        int h = targetHeight > 0 ? targetHeight : (int)Math.Round(targetWidth / aspect);
        w = Math.Clamp(w, 1, 16_384);
        h = Math.Clamp(h, 1, 16_384);
        var output = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(output))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(0, 0, w, h), new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
        }
        return output;
    }
}
