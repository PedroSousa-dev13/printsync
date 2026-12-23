using System.IO;
using System.Text.Json;

namespace PrintSync.Services;

/// <summary>User settings persisted as JSON in %LocalAppData%\PrintSync\settings.json.</summary>
public sealed class AppSettings
{
    public const string PrintScreenRegion = "region";
    public const string PrintScreenFullscreen = "fullscreen";
    public const string PrintScreenWindow = "window";

    public int DelaySeconds { get; set; }
    public string FilenameTemplate { get; set; } = "PrintSync_{yyyy-MM-dd_HH-mm-ss}";
    public int MaxHistory { get; set; } = 100;
    public bool HideToTray { get; set; } = true;

    /// <summary>True when PrintSync should own the Print Screen key.</summary>
    public bool UsePrintScreenKey { get; set; }

    /// <summary>Capture mode triggered by Print Screen: region (default), fullscreen or window.</summary>
    public string PrintScreenAction { get; set; } = PrintScreenRegion;

    /// <summary>Original Windows setting saved when the Print Screen takeover was enabled.</summary>
    public bool PrintScreenBackupPending { get; set; }
    public bool PrintScreenOriginalExists { get; set; }
    public int PrintScreenOriginalValue { get; set; }

    public static readonly int[] DelayChoices = [0, 2, 5, 10];

    public static string NormalizePrintScreenAction(string? action) => action switch
    {
        PrintScreenFullscreen => PrintScreenFullscreen,
        PrintScreenWindow => PrintScreenWindow,
        _ => PrintScreenRegion
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrintSync");

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (loaded is not null)
                {
                    if (!DelayChoices.Contains(loaded.DelaySeconds)) loaded.DelaySeconds = 0;
                    if (string.IsNullOrWhiteSpace(loaded.FilenameTemplate)) loaded.FilenameTemplate = "PrintSync_{yyyy-MM-dd_HH-mm-ss}";
                    if (loaded.MaxHistory < 1) loaded.MaxHistory = 100;
                    loaded.PrintScreenAction = NormalizePrintScreenAction(loaded.PrintScreenAction);
                    return loaded;
                }
            }
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDirectory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOptions));
    }

    /// <summary>Expands the filename template into a concrete file name without extension.</summary>
    public string BuildFileName(DateTime now)
    {
        string name = FilenameTemplate
            .Replace("{yyyy-MM-dd_HH-mm-ss}", now.ToString("yyyy-MM-dd_HH-mm-ss"))
            .Replace("{yyyy-MM-dd}", now.ToString("yyyy-MM-dd"))
            .Replace("{HH-mm-ss}", now.ToString("HH-mm-ss"))
            .Replace("{yyyy}", now.ToString("yyyy"))
            .Replace("{counter}", "1");
        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? $"PrintSync_{now:yyyy-MM-dd_HH-mm-ss}" : name;
    }
}
