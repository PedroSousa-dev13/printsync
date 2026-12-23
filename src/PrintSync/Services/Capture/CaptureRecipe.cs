namespace PrintSync.Services.Capture;

/// <summary>A saved capture shortcut: mode, optional delay and post-capture action.</summary>
public sealed class CaptureRecipe
{
    public const string ModeRegion = "region";
    public const string ModeFullscreen = "fullscreen";
    public const string ModeWindow = "window";

    public const string PostPreview = "preview";
    public const string PostCopy = "copy";
    public const string PostEdit = "edit";
    public const string PostPicker = "picker";
    public const string PostSaveDirect = "save_direct";
    public const string PostUpload = "upload";

    public string Name { get; set; } = "Recipe";
    public string Mode { get; set; } = ModeRegion;
    public int DelaySeconds { get; set; }
    public string PostAction { get; set; } = PostPreview;

    public CaptureRecipe Clone() => new()
    {
        Name = Name,
        Mode = Mode,
        DelaySeconds = DelaySeconds,
        PostAction = PostAction
    };

    public static CaptureRecipe? Sanitize(CaptureRecipe? recipe)
    {
        if (recipe is null || string.IsNullOrWhiteSpace(recipe.Name)) return null;
        return new CaptureRecipe
        {
            Name = recipe.Name.Trim().Length > 40 ? recipe.Name.Trim()[..40] : recipe.Name.Trim(),
            Mode = recipe.Mode switch
            {
                ModeFullscreen => ModeFullscreen,
                ModeWindow => ModeWindow,
                _ => ModeRegion
            },
            DelaySeconds = AppSettings.TrayDelayChoices.Contains(recipe.DelaySeconds) ? recipe.DelaySeconds : 0,
            PostAction = recipe.PostAction switch
            {
                PostCopy => PostCopy,
                PostEdit => PostEdit,
                PostPicker => PostPicker,
                PostSaveDirect => PostSaveDirect,
                PostUpload => PostUpload,
                _ => PostPreview
            }
        };
    }

    public static List<CaptureRecipe> NormalizeList(IEnumerable<CaptureRecipe>? recipes)
    {
        var result = new List<CaptureRecipe>();
        if (recipes is null) return result;
        foreach (CaptureRecipe r in recipes.Take(20))
        {
            CaptureRecipe? clean = Sanitize(r);
            if (clean is not null && !result.Any(existing => existing.Name.Equals(clean.Name, StringComparison.OrdinalIgnoreCase)))
                result.Add(clean);
        }
        return result;
    }

    public string Describe(string modeLabel, string postLabel) =>
        $"{Name} — {modeLabel}" + (DelaySeconds > 0 ? $" · {DelaySeconds} s" : "") + $" · {postLabel}";
}
