using System.IO;
using System.Text.Json;

namespace PrintSync.Services;

/// <summary>User settings persisted as JSON in %LocalAppData%\PrintSync\settings.json.</summary>
public sealed class AppSettings
{
    public const string PrintScreenRegion = "region";
    public const string PrintScreenFullscreen = "fullscreen";
    public const string PrintScreenWindow = "window";

    public const string ExportPng = "png";
    public const string ExportJpeg = "jpg";
    public const string ExportWebp = "webp";

    public const string UploadHttp = "http";
    public const string UploadWebhook = "webhook";
    public const string UploadS3 = "s3";

    public int DelaySeconds { get; set; }
    public string FilenameTemplate { get; set; } = "PrintSync_{yyyy-MM-dd_HH-mm-ss}";

    /// <summary>Default export/upload image format: png, jpg or webp.</summary>
    public string ExportFormat { get; set; } = ExportPng;

    /// <summary>Selected upload destination: http, webhook or s3.</summary>
    public string UploadType { get; set; } = UploadHttp;

    public string HttpUploadUrl { get; set; } = "";
    public string HttpFieldName { get; set; } = "file";
    public string HttpTokenProtected { get; set; } = "";

    public string WebhookUrl { get; set; } = "";
    public string WebhookTokenProtected { get; set; } = "";

    public string S3Endpoint { get; set; } = "https://s3.amazonaws.com";
    public string S3Region { get; set; } = "us-east-1";
    public string S3Bucket { get; set; } = "";
    public string S3AccessKey { get; set; } = "";
    public string S3SecretKeyProtected { get; set; } = "";
    public string S3KeyPrefix { get; set; } = "";
    public string S3PublicBaseUrl { get; set; } = "";
    public int MaxHistory { get; set; } = 100;
    public bool HideToTray { get; set; } = true;

    /// <summary>UI language preference: system (default), en or pt-PT.</summary>
    public string Language { get; set; } = "system";

    /// <summary>Set once the first-run welcome guide has been shown/completed.</summary>
    public bool OnboardingCompleted { get; set; }

    /// <summary>User-defined capture recipes (mode + delay + post-capture action).</summary>
    public List<Capture.CaptureRecipe> Recipes { get; set; } = [];

    /// <summary>Configurable global hotkeys for region / full screen / window capture.</summary>
    public HotkeySettings Hotkeys { get; set; } = new();

    /// <summary>Duration in seconds for animated GIF screen recordings (3, 5 or 8).</summary>
    public int GifDurationSeconds { get; set; } = 5;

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

    public static string NormalizeExportFormat(string? format) => format?.ToLowerInvariant() switch
    {
        ExportJpeg or "jpeg" => ExportJpeg,
        ExportWebp => ExportWebp,
        _ => ExportPng
    };

    public static string NormalizeUploadType(string? type) => type?.ToLowerInvariant() switch
    {
        UploadWebhook => UploadWebhook,
        UploadS3 => UploadS3,
        _ => UploadHttp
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
                    if (loaded.MaxHistory > 1000) loaded.MaxHistory = 1000;
                    loaded.Language = Localization.Localizer.NormalizePreference(loaded.Language);
                    loaded.Recipes = Capture.CaptureRecipe.NormalizeList(loaded.Recipes);
                    loaded.Hotkeys = (loaded.Hotkeys ?? new HotkeySettings()).Normalize();
                    if (!Capture.GifRecorder.DurationChoices.Contains(loaded.GifDurationSeconds)) loaded.GifDurationSeconds = 5;
                    loaded.PrintScreenAction = NormalizePrintScreenAction(loaded.PrintScreenAction);
                    loaded.ExportFormat = NormalizeExportFormat(loaded.ExportFormat);
                    loaded.UploadType = NormalizeUploadType(loaded.UploadType);
                    if (string.IsNullOrWhiteSpace(loaded.HttpFieldName)) loaded.HttpFieldName = "file";
                    if (string.IsNullOrWhiteSpace(loaded.S3Endpoint)) loaded.S3Endpoint = "https://s3.amazonaws.com";
                    if (string.IsNullOrWhiteSpace(loaded.S3Region)) loaded.S3Region = "us-east-1";
                    loaded.HttpUploadUrl ??= "";
                    loaded.WebhookUrl ??= "";
                    loaded.HttpTokenProtected ??= "";
                    loaded.WebhookTokenProtected ??= "";
                    loaded.S3Bucket ??= "";
                    loaded.S3AccessKey ??= "";
                    loaded.S3SecretKeyProtected ??= "";
                    loaded.S3KeyPrefix ??= "";
                    loaded.S3PublicBaseUrl ??= "";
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
