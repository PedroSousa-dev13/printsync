using PrintSync.Services.Editor;
using PrintSync.Services.Ocr;

namespace PrintSync.Services.Capture;

/// <summary>
/// One linear step of a v2 recipe. Flat properties keep JSON settings simple and backward compatible.
/// </summary>
public sealed class RecipeStep
{
    public const string TypeCapture = "Capture";
    public const string TypeDelay = "Delay";
    public const string TypeRedact = "Redact";
    public const string TypeAnnotate = "Annotate";
    public const string TypeEffect = "Effect";
    public const string TypeOcr = "Ocr";
    public const string TypeDestination = "Destination";
    public const string TypeUserPrompt = "UserPrompt";
    public const string TypePost = "Post";

    public static readonly string[] KnownTypes =
        [TypeCapture, TypeDelay, TypeRedact, TypeAnnotate, TypeEffect, TypeOcr, TypeDestination, TypeUserPrompt, TypePost];

    public static readonly string[] KnownModes = ["region", "fullscreen", "window", "last_region", "clipboard"];
    public static readonly string[] KnownEffectNames = ["Border", "DropShadow", "Grayscale", "Resize"];
    public static readonly string[] KnownAnchors =
        ["", "top_left", "top_center", "top_right", "center_left", "center", "center_right", "bottom_left", "bottom_center", "bottom_right"];

    public string Type { get; set; } = TypeCapture;
    public string OnError { get; set; } = "abort";

    // Capture
    public string Mode { get; set; } = "region";
    public int DelayMs { get; set; }

    // Redact
    public string Pattern { get; set; } = "";
    public bool UseRegex { get; set; }
    public string PresetName { get; set; } = "";
    public string Effect { get; set; } = "Blackout";
    public int PaddingPx { get; set; } = 3;
    public bool FailIfNoMatches { get; set; }

    // Annotate
    public List<Annotation> Annotations { get; set; } = [];
    public string RelativeAnchor { get; set; } = "";
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }

    // Effect
    public string EffectName { get; set; } = "Grayscale";
    public int EffectParam1 { get; set; }
    public int EffectParam2 { get; set; }
    public string EffectColor { get; set; } = "#FFFFFFFF";

    // Ocr
    public string Target { get; set; } = "clipboard";

    // Destination / Post
    public string DestinationId { get; set; } = "copy_image";
    public string PostAction { get; set; } = CaptureRecipe.PostCopy;

    // UserPrompt
    public string PromptText { get; set; } = "";
    public bool AutoConfirmInHeadless { get; set; } = true;

    public RecipeStep Clone() => new()
    {
        Type = Type,
        OnError = OnError,
        Mode = Mode,
        DelayMs = DelayMs,
        Pattern = Pattern,
        UseRegex = UseRegex,
        PresetName = PresetName,
        Effect = Effect,
        PaddingPx = PaddingPx,
        FailIfNoMatches = FailIfNoMatches,
        Annotations = Annotations?.Select(AnnotationComparer.Clone).ToList() ?? [],
        RelativeAnchor = RelativeAnchor,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
        EffectName = EffectName,
        EffectParam1 = EffectParam1,
        EffectParam2 = EffectParam2,
        EffectColor = EffectColor,
        Target = Target,
        DestinationId = DestinationId,
        PostAction = PostAction,
        PromptText = PromptText,
        AutoConfirmInHeadless = AutoConfirmInHeadless
    };

    public static RecipeStep? Sanitize(RecipeStep? step)
    {
        if (step is null) return null;
        string? type = KnownTypes.FirstOrDefault(t => t.Equals(step.Type?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (type is null) return null;

        string mode = KnownModes.FirstOrDefault(m => m.Equals(step.Mode?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "region";
        string effectName = KnownEffectNames.FirstOrDefault(e => e.Equals(step.EffectName?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "Grayscale";
        string anchor = (step.RelativeAnchor ?? "").Trim().ToLowerInvariant();
        if (!KnownAnchors.Contains(anchor)) anchor = "";
        string preset = step.PresetName?.Trim() switch
        {
            string p when p.Equals(RedactionPresets.EmailName, StringComparison.OrdinalIgnoreCase) => RedactionPresets.EmailName,
            string p when p.Equals(RedactionPresets.PhoneName, StringComparison.OrdinalIgnoreCase) => RedactionPresets.PhoneName,
            string p when p.Equals(RedactionPresets.IbanName, StringComparison.OrdinalIgnoreCase) => RedactionPresets.IbanName,
            string p when p.Equals(RedactionPresets.CardName, StringComparison.OrdinalIgnoreCase) => RedactionPresets.CardName,
            _ => ""
        };
        string target = string.Equals(step.Target?.Trim(), "status", StringComparison.OrdinalIgnoreCase) ? "status" : "clipboard";
        string destinationId = (step.DestinationId ?? "").Trim().ToLowerInvariant();
        if (destinationId.Length > 80) destinationId = destinationId[..80];
        string post = step.PostAction switch
        {
            CaptureRecipe.PostEdit => CaptureRecipe.PostEdit,
            CaptureRecipe.PostPicker => CaptureRecipe.PostPicker,
            CaptureRecipe.PostSaveDirect => CaptureRecipe.PostSaveDirect,
            CaptureRecipe.PostUpload => CaptureRecipe.PostUpload,
            CaptureRecipe.PostPreview => CaptureRecipe.PostPreview,
            _ => CaptureRecipe.PostCopy
        };
        string prompt = (step.PromptText ?? "").Trim();
        if (prompt.Length > 300) prompt = prompt[..300];
        string color = string.IsNullOrWhiteSpace(step.EffectColor) ? "#FFFFFFFF" : step.EffectColor.Trim();
        if (!(color.Length is 7 or 9 && color[0] == '#')) color = "#FFFFFFFF";

        var annotations = new List<Annotation>();
        if (step.Annotations is not null)
        {
            foreach (Annotation a in step.Annotations.Take(100))
            {
                if (a is null) continue;
                annotations.Add(EditorDocument.Sanitize(AnnotationComparer.Clone(a)));
            }
        }

        return new RecipeStep
        {
            Type = type,
            OnError = string.Equals(step.OnError?.Trim(), "continue", StringComparison.OrdinalIgnoreCase) ? "continue" : "abort",
            Mode = mode,
            DelayMs = Math.Clamp(step.DelayMs, 0, 600_000),
            Pattern = step.Pattern ?? "",
            UseRegex = step.UseRegex,
            PresetName = preset,
            Effect = TextRedactionService.NormalizeEffect(step.Effect),
            PaddingPx = Math.Clamp(step.PaddingPx, 0, 50),
            FailIfNoMatches = step.FailIfNoMatches,
            Annotations = annotations,
            RelativeAnchor = anchor,
            OffsetX = Math.Clamp(step.OffsetX, -100_000, 100_000),
            OffsetY = Math.Clamp(step.OffsetY, -100_000, 100_000),
            EffectName = effectName,
            EffectParam1 = Math.Clamp(step.EffectParam1, 0, 16_384),
            EffectParam2 = Math.Clamp(step.EffectParam2, 0, 16_384),
            EffectColor = color.ToUpperInvariant(),
            Target = target,
            DestinationId = destinationId,
            PostAction = post,
            PromptText = prompt,
            AutoConfirmInHeadless = step.AutoConfirmInHeadless
        };
    }

    public string Describe() => Type switch
    {
        TypeCapture => $"Capture ({Mode}" + (DelayMs > 0 ? $", {DelayMs} ms" : "") + ")",
        TypeDelay => $"Delay ({DelayMs} ms)",
        TypeRedact => $"Redact ({(PresetName.Length > 0 ? PresetName : Pattern)}, {Effect})",
        TypeAnnotate => $"Annotate ({Annotations?.Count ?? 0}" + (RelativeAnchor.Length > 0 ? $", {RelativeAnchor}" : "") + ")",
        TypeEffect => $"Effect ({EffectName})",
        TypeOcr => $"OCR (→ {Target})",
        TypeDestination => $"Destination ({DestinationId})",
        TypePost => $"Post ({PostAction})",
        TypeUserPrompt => $"Prompt ({(PromptText.Length > 0 ? PromptText : "Continue?")})",
        _ => Type
    };
}

/// <summary>Converts legacy v1 recipes (Mode/DelaySeconds/PostAction) into equivalent linear steps.</summary>
public static class RecipeMigrator
{
    public static List<RecipeStep> ToSteps(CaptureRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (recipe.Steps is { Count: > 0 })
            return recipe.Steps.Select(s => s.Clone()).ToList();

        return
        [
            new RecipeStep
            {
                Type = RecipeStep.TypeCapture,
                Mode = recipe.Mode,
                DelayMs = Math.Clamp(recipe.DelaySeconds, 0, 600) * 1000
            },
            new RecipeStep
            {
                Type = RecipeStep.TypePost,
                PostAction = recipe.PostAction
            }
        ];
    }
}

/// <summary>Positions a static annotation using relative anchors (e.g. watermark in bottom_right) plus pixel offsets.</summary>
public static class RecipeAnchorResolver
{
    public static Annotation Position(Annotation annotation, string? anchor, int offsetX, int offsetY, int imageWidth, int imageHeight)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        string key = (anchor ?? "").Trim().ToLowerInvariant();
        if (key.Length == 0) return EditorDocument.Sanitize(annotation);

        int w = Math.Max(0, annotation.Width);
        int h = Math.Max(0, annotation.Height);
        double baseX = key switch
        {
            "top_center" or "center" or "bottom_center" => (imageWidth - w) / 2.0,
            "top_right" or "center_right" or "bottom_right" => imageWidth - w,
            _ => 0
        };
        double baseY = key switch
        {
            "center_left" or "center" or "center_right" => (imageHeight - h) / 2.0,
            "bottom_left" or "bottom_center" or "bottom_right" => imageHeight - h,
            _ => 0
        };
        int x = (int)Math.Round(baseX + offsetX);
        int y = (int)Math.Round(baseY + offsetY);
        return EditorDocument.Sanitize(annotation with { X = x, Y = y });
    }
}
