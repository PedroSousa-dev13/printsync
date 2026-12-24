using System.Text.RegularExpressions;

namespace PrintSync.Services.Capture;

/// <summary>A saved capture recipe: legacy mode/delay/post fields plus optional v2 linear steps and hotkey.</summary>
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

    /// <summary>Stable identifier used for per-recipe hotkeys and recipe references (assigned automatically to legacy recipes).</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "Recipe";
    public string Mode { get; set; } = ModeRegion;
    public int DelaySeconds { get; set; }
    public string PostAction { get; set; } = PostPreview;

    /// <summary>Optional global hotkey (canonical text, e.g. "Ctrl+Alt+R"). Empty = disabled.</summary>
    public string Hotkey { get; set; } = "";
    public bool ShowInTrayMenu { get; set; } = true;
    public bool McpEnabled { get; set; }
    public List<RecipeStep> Steps { get; set; } = [];

    public bool HasCustomSteps => Steps is { Count: > 0 };

    public CaptureRecipe Clone() => new()
    {
        Id = Id,
        Name = Name,
        Mode = Mode,
        DelaySeconds = DelaySeconds,
        PostAction = PostAction,
        Hotkey = Hotkey,
        ShowInTrayMenu = ShowInTrayMenu,
        McpEnabled = McpEnabled,
        Steps = Steps?.Select(s => s.Clone()).ToList() ?? []
    };

    public static CaptureRecipe? Sanitize(CaptureRecipe? recipe)
    {
        if (recipe is null || string.IsNullOrWhiteSpace(recipe.Name)) return null;

        string id = Regex.Replace(recipe.Id ?? "", @"[^a-zA-Z0-9]", "");
        if (id.Length > 32) id = id[..32];
        if (id.Length == 0) id = Guid.NewGuid().ToString("N");

        string hotkey = "";
        if (!string.IsNullOrWhiteSpace(recipe.Hotkey) && HotkeyBinding.TryParse(recipe.Hotkey, out HotkeyBinding binding) && binding.IsValid)
            hotkey = binding.ToString();

        var steps = new List<RecipeStep>();
        if (recipe.Steps is not null)
        {
            foreach (RecipeStep step in recipe.Steps)
            {
                RecipeStep? cleanStep = RecipeStep.Sanitize(step);
                if (cleanStep is not null) steps.Add(cleanStep);
            }
        }

        return new CaptureRecipe
        {
            Id = id,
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
            },
            Hotkey = hotkey,
            ShowInTrayMenu = recipe.ShowInTrayMenu,
            McpEnabled = recipe.McpEnabled,
            Steps = steps
        };
    }

    public static List<CaptureRecipe> NormalizeList(IEnumerable<CaptureRecipe>? recipes)
    {
        var result = new List<CaptureRecipe>();
        if (recipes is null) return result;
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CaptureRecipe r in recipes.Take(20))
        {
            CaptureRecipe? clean = Sanitize(r);
            if (clean is null || result.Any(existing => existing.Name.Equals(clean.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!usedIds.Add(clean.Id))
            {
                clean.Id = Guid.NewGuid().ToString("N");
                usedIds.Add(clean.Id);
            }
            result.Add(clean);
        }
        return result;
    }

    public string Describe(string modeLabel, string postLabel) =>
        HasCustomSteps
            ? $"{Name} — " + string.Join(" → ", Steps.Select(s => s.Describe()))
            : $"{Name} — {modeLabel}" + (DelaySeconds > 0 ? $" · {DelaySeconds} s" : "") + $" · {postLabel}";
}
