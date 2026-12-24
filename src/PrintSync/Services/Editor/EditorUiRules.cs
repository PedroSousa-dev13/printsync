namespace PrintSync.Services.Editor;

/// <summary>Pure UI rules for the editor (step start value and undo history labels).</summary>
public static class EditorUiRules
{
    public const int MinStepStart = 1;
    public const int MaxStepStart = 999;

    public static int NormalizeStepStart(int value) => Math.Clamp(value, MinStepStart, MaxStepStart);

    public static int NextStepNumberFor(IEnumerable<int>? existingSteps, int configuredStart, bool explicitStart)
    {
        int start = NormalizeStepStart(configuredStart);
        if (explicitStart) return start;
        int maxExisting = existingSteps?.DefaultIfEmpty(0).Max() ?? 0;
        return Math.Clamp(Math.Max(start, maxExisting + 1), MinStepStart, MaxStepStart);
    }

    /// <summary>Maps EditorDocument mutation method names to friendly label category tokens.</summary>
    public static string UndoCategory(string? methodName) => methodName switch
    {
        "AddAnnotation" or "AddImageAnnotation" or "AddAnnotations" or "AddAnnotationsWithImages" => "add",
        "DuplicateAnnotations" => "duplicate",
        "DeleteAnnotations" or "RemoveAnnotation" or "RemoveAnnotations" => "delete",
        "MoveAnnotations" or "MoveLineEndpoint" or "ResizeAnnotation" => "move",
        "UpdateAnnotation" or "UpdateTailPoint" => "edit",
        "Crop" => "crop",
        "RotateAnnotations" => "rotate",
        "BringToFront" or "BringForward" or "SendBackward" or "SendToBack" or "ReorderSelected" => "zorder",
        "ResizeBase" or "RotateBase90" or "FlipBase" or "ApplyBaseFilter" => "base",
        "TextRedaction" => "redact",
        _ => "edit"
    };
}
