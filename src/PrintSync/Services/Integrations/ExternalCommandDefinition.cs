using System.IO;
using System.Text.RegularExpressions;

namespace PrintSync.Services.Integrations;

public sealed class ExternalCommandDefinition
{
    public const string PaintPresetId = "ms-paint";
    public const string PaintNetPresetId = "paint-dotnet";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Command";
    public string ExecutablePath { get; set; } = "";
    public string ArgumentsTemplate { get; set; } = "{0}";
    public bool RunInBackground { get; set; }
    public bool ReturnEditedFile { get; set; }
    public bool RedirectOutput { get; set; } = true;
    public bool ParseUriFromOutput { get; set; }
    public bool OutputToClipboard { get; set; }
    public bool ShowInMenu { get; set; } = true;

    public ExternalCommandDefinition Clone() => (ExternalCommandDefinition)MemberwiseClone();

    public static List<ExternalCommandDefinition> NormalizeList(IEnumerable<ExternalCommandDefinition>? items)
    {
        var result = new List<ExternalCommandDefinition>();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (items is null) return result;

        foreach (ExternalCommandDefinition? raw in items)
        {
            if (raw is null || result.Count >= 100) continue;
            string id = SanitizeId(raw.Id);
            if (id.Length == 0 || !usedIds.Add(id)) continue;

            string name = (raw.Name ?? "").Trim();
            if (name.Length == 0) name = "Command";
            if (name.Length > 80) name = name[..80];

            string exe = (raw.ExecutablePath ?? "").Trim();
            result.Add(new ExternalCommandDefinition
            {
                Id = id,
                Name = name,
                ExecutablePath = exe,
                ArgumentsTemplate = raw.ArgumentsTemplate ?? "{0}",
                RunInBackground = raw.RunInBackground,
                ReturnEditedFile = raw.ReturnEditedFile,
                RedirectOutput = raw.RedirectOutput,
                ParseUriFromOutput = raw.ParseUriFromOutput,
                OutputToClipboard = raw.OutputToClipboard,
                ShowInMenu = raw.ShowInMenu
            });
        }
        return result;
    }

    private static string SanitizeId(string? raw)
    {
        string value = Regex.Replace(raw ?? "", @"[^a-zA-Z0-9_-]", "");
        if (value.Length > 64) value = value[..64];
        return value.Length == 0 ? Guid.NewGuid().ToString("N") : value;
    }

    public static List<ExternalCommandDefinition> CreateDefaultPresets()
    {
        string? paint = ExecutableResolver.ResolveMsPaint();
        return paint is null ? [] : [CreateMsPaintPreset(paint)];
    }

    public static ExternalCommandDefinition CreateMsPaintPreset(string exePath) => new()
    {
        Id = PaintPresetId,
        Name = "MS Paint",
        ExecutablePath = exePath,
        ArgumentsTemplate = "{0}",
        RunInBackground = true,
        ReturnEditedFile = false,
        RedirectOutput = false,
        ParseUriFromOutput = false,
        OutputToClipboard = false,
        ShowInMenu = true
    };

    public static List<ExternalCommandDefinition> GetAvailableBuiltInPresets()
    {
        var presets = new List<ExternalCommandDefinition>();
        string? paint = ExecutableResolver.ResolveMsPaint();
        if (paint is not null) presets.Add(CreateMsPaintPreset(paint));

        string? paintNet = ExecutableResolver.Resolve("PaintDotNet.exe")
            ?? (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "paint.net", "PaintDotNet.exe"))
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "paint.net", "PaintDotNet.exe")
                : null);
        if (paintNet is not null)
        {
            presets.Add(new ExternalCommandDefinition
            {
                Id = PaintNetPresetId,
                Name = "Paint.NET",
                ExecutablePath = paintNet,
                ArgumentsTemplate = "{0}",
                RunInBackground = true,
                RedirectOutput = false,
                ParseUriFromOutput = false,
                ShowInMenu = true
            });
        }
        return presets;
    }
}
