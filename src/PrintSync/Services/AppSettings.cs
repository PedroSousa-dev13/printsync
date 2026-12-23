using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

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

    /// <summary>
    /// Optional sub-second or custom delay in milliseconds. When 0, falls back to DelaySeconds * 1000.
    /// </summary>
    public int DelayMilliseconds { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int EffectiveDelayMilliseconds =>
        Math.Clamp(DelayMilliseconds > 0 ? DelayMilliseconds : DelaySeconds * 1000, 0, 60000);

    /// <summary>Last confirmed region capture in absolute physical screen pixels, formatted as "x,y,w,h".</summary>
    public string LastCapturedRegion { get; set; } = "";

    /// <summary>Monitor topology signature when LastCapturedRegion was recorded (detects monitor layout changes).</summary>
    public string LastCapturedMonitorDevice { get; set; } = "";

    /// <summary>When true, releasing the mouse on a valid region immediately confirms; otherwise enters Adjusting with handles.</summary>
    public bool SelectionImmediateOnMouseUp { get; set; }

    /// <summary>"auto" (whole virtual screen) or "fixed" (FixedMonitorIndex monitor).</summary>
    public string ScreenCaptureMode { get; set; } = "auto";
    public int FixedMonitorIndex { get; set; }

    /// <summary>Draw the mouse cursor onto captured screenshots (default false; Greenshot preset sets true).</summary>
    public bool CaptureMousepointer { get; set; }

    /// <summary>Window capture mode: "auto" (PrintWindow w/ fallback), "screen" (as displayed) or "printwindow".</summary>
    public string WindowCaptureMode { get; set; } = "auto";
    public bool WindowTransparentCorners { get; set; }
    public int WindowCornerRadiusPx { get; set; } = Capture.RoundedCornerMask.DefaultCornerRadiusForCurrentOs();
    public int WindowCornerMaskFlags { get; set; } = (int)Capture.CornerMask.All;
    public int WindowCropLeft { get; set; }
    public int WindowCropTop { get; set; }
    public int WindowCropRight { get; set; }
    public int WindowCropBottom { get; set; }
    public List<Capture.WindowCaptureRule> WindowCaptureRules { get; set; } = [];

    /// <summary>Load window thumbnails asynchronously in the Window picker menus.</summary>
    public bool ShowWindowThumbnails { get; set; } = true;

    // ----- M12: post-capture pipeline, smart names, clipboard, toast and tray -----

    public const string PostModePreview = "preview";
    public const string PostModePicker = "picker";
    public const string PostModeAuto = "auto";

    public const string FilePolicyAutoRename = "auto_rename";
    public const string FilePolicyOverwrite = "overwrite";
    public const string FilePolicyAsk = "ask";

    public static readonly string[] KnownPostDestinationIds =
        ["open_editor", "save_direct", "save_as", "copy_image", "copy_ocr", "copy_path", "upload"];

    public static readonly string[] SupportedTrayActions =
        ["context_menu", "show_main", "capture_region", "capture_last_region", "capture_window_pick",
         "capture_fullscreen", "capture_clipboard", "open_last_in_explorer", "open_last_in_editor",
         "open_settings", "none"];

    /// <summary>Post-capture behavior: "preview" (main window), "picker" (popup near cursor) or "auto" (AutoPostDestinations).</summary>
    public string PostCaptureMode { get; set; } = PostModePreview;

    /// <summary>Ordered destination IDs executed sequentially when PostCaptureMode is "auto".</summary>
    public List<string> AutoPostDestinations { get; set; } = ["copy_image", "save_direct"];

    /// <summary>Keep a safety copy in the local Library regardless of post-capture destination (independent of Desktop saves).</summary>
    public bool SaveToLibrary { get; set; } = true;

    /// <summary>User's export directory for SaveDirect and default SaveAs folder. Empty falls back to Desktop.</summary>
    public string OutputDirectory { get; set; } = "";

    public string LastExportDirectory { get; set; } = "";
    public string LastExportedFilePath { get; set; } = "";
    public bool CopyPathToClipboardOnSave { get; set; }

    /// <summary>Existing file policy for SaveDirect: "auto_rename" (default), "overwrite" or "ask".</summary>
    public string OutputFileIfExists { get; set; } = FilePolicyAutoRename;

    public bool CleanWindowTitles { get; set; } = true;
    public List<TitleFixRule> TitleFixRules { get; set; } = PrintSync.Services.TitleFixRules.Defaults();

    /// <summary>Formats placed on the clipboard by copy_image: subset of "PNG", "DIB", "HTML".</summary>
    public List<string> ClipboardFormats { get; set; } = ["PNG", "DIB"];

    public bool ShowToastNotifications { get; set; } = true;
    public int NotificationTimeoutSeconds { get; set; } = 6;
    public string NotificationClickAction { get; set; } = "open_in_explorer";
    public bool PlayCameraSound { get; set; }

    /// <summary>"" or "default" uses a soft system sound; otherwise a path to a .wav file.</summary>
    public string NotificationSoundPath { get; set; } = "";

    public string TrayLeftClickAction { get; set; } = "show_main";
    public string TrayDoubleClickAction { get; set; } = "none";
    public int WindowMenuMaxTitleLength { get; set; } = 56;

    /// <summary>Fixed size presets as "WxH" strings (up to 9, selectable with keys 1-9).</summary>
    public List<string> FixedSizes { get; set; } = Capture.FixedSizePreset.Defaults.ToList();
    public List<string> RecentColors { get; set; } = [];
    public Dictionary<string, Editor.EditorToolStyle> EditorStyles { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveOutputDirectory =>
        string.IsNullOrWhiteSpace(OutputDirectory)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
            : OutputDirectory;

    public string FilenameTemplate { get; set; } = "PrintSync_{yyyy-MM-dd_HH-mm-ss}";

    /// <summary>Persisted value used for the {counter} token in filename templates (always &gt;= 1).</summary>
    public int FilenameCounter { get; set; } = 1;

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
    public static readonly int[] TrayDelayChoices = [0, 1, 2, 3, 5, 10];

    public static string NormalizePostCaptureMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        PostModePicker => PostModePicker,
        PostModeAuto => PostModeAuto,
        _ => PostModePreview
    };

    public static string NormalizeTrayAction(string? action, string fallback = "none") =>
        !string.IsNullOrWhiteSpace(action) && SupportedTrayActions.Contains(action.Trim().ToLowerInvariant(), StringComparer.Ordinal)
            ? action.Trim().ToLowerInvariant()
            : fallback;

    public static string NormalizeNotificationClickAction(string? action) => action?.Trim().ToLowerInvariant() switch
    {
        "open_in_editor" => "open_in_editor",
        "none" => "none",
        _ => "open_in_explorer"
    };

    public static string NormalizeFilePolicy(string? policy) => OutputPathResolver.NormalizePolicy(policy);

    public static List<string> NormalizeClipboardFormats(IEnumerable<string>? formats)
    {
        var result = new List<string>();
        if (formats is not null)
        {
            foreach (string? f in formats)
            {
                string? mapped = f?.Trim().ToUpperInvariant() switch
                {
                    "PNG" => "PNG",
                    "DIB" or "BITMAP" => "DIB",
                    "HTML" or "HTMLDATAURL" => "HTML",
                    _ => null
                };
                if (mapped is not null && !result.Contains(mapped)) result.Add(mapped);
            }
        }
        return result.Count > 0 ? result : ["PNG", "DIB"];
    }

    public static List<string> NormalizeAutoPostDestinations(IEnumerable<string>? ids)
    {
        var result = new List<string>();
        if (ids is not null)
        {
            foreach (string? id in ids)
            {
                string? clean = id?.Trim().ToLowerInvariant();
                if (clean is not null && KnownPostDestinationIds.Contains(clean) && !result.Contains(clean))
                    result.Add(clean);
                if (result.Count >= 16) break;
            }
        }
        return result;
    }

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

    public static string NormalizeScreenCaptureMode(string? mode) =>
        mode?.Trim().ToLowerInvariant() == "fixed" ? "fixed" : "auto";

    public static string NormalizeWindowCaptureMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "screen" => "screen",
        "printwindow" => "printwindow",
        _ => "auto"
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string? _dataDirectoryOverride;

    /// <summary>Optional base directory override (set from --data-dir before app startup).</summary>
    public static string? DataDirectoryOverride
    {
        get => _dataDirectoryOverride;
        set => _dataDirectoryOverride = string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value);
    }

    public static string DataDirectory =>
        _dataDirectoryOverride ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrintSync");

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public static AppSettings Load(string? path = null)
    {
        string settingsFile = string.IsNullOrWhiteSpace(path) ? SettingsPath : path;
        try
        {
            if (File.Exists(settingsFile))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settingsFile));
                if (loaded is not null)
                {
                    if (loaded.DelaySeconds < 0 || loaded.DelaySeconds > 60) loaded.DelaySeconds = 0;
                    if (loaded.DelayMilliseconds < 0 || loaded.DelayMilliseconds > 60000) loaded.DelayMilliseconds = 0;
                    loaded.LastCapturedRegion ??= "";
                    loaded.LastCapturedMonitorDevice ??= "";
                    loaded.ScreenCaptureMode = NormalizeScreenCaptureMode(loaded.ScreenCaptureMode);
                    if (loaded.FixedMonitorIndex < 0) loaded.FixedMonitorIndex = 0;
                    loaded.WindowCaptureMode = NormalizeWindowCaptureMode(loaded.WindowCaptureMode);
                    loaded.WindowCornerRadiusPx = Math.Clamp(loaded.WindowCornerRadiusPx, 0, 200);
                    loaded.WindowCornerMaskFlags &= (int)Capture.CornerMask.All;
                    loaded.WindowCropLeft = Math.Clamp(loaded.WindowCropLeft, 0, 500);
                    loaded.WindowCropTop = Math.Clamp(loaded.WindowCropTop, 0, 500);
                    loaded.WindowCropRight = Math.Clamp(loaded.WindowCropRight, 0, 500);
                    loaded.WindowCropBottom = Math.Clamp(loaded.WindowCropBottom, 0, 500);
                    loaded.WindowCaptureRules = Capture.WindowCaptureRules.NormalizeList(loaded.WindowCaptureRules);
                    if (string.IsNullOrWhiteSpace(loaded.FilenameTemplate)) loaded.FilenameTemplate = "PrintSync_{yyyy-MM-dd_HH-mm-ss}";
                    if (loaded.FilenameCounter < 1) loaded.FilenameCounter = 1;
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
                    loaded.PostCaptureMode = NormalizePostCaptureMode(loaded.PostCaptureMode);
                    loaded.AutoPostDestinations = NormalizeAutoPostDestinations(loaded.AutoPostDestinations);
                    loaded.OutputDirectory ??= "";
                    loaded.LastExportDirectory ??= "";
                    loaded.LastExportedFilePath ??= "";
                    loaded.OutputFileIfExists = NormalizeFilePolicy(loaded.OutputFileIfExists);
                    loaded.TitleFixRules = global::PrintSync.Services.TitleFixRules.NormalizeList(loaded.TitleFixRules);
                    loaded.ClipboardFormats = NormalizeClipboardFormats(loaded.ClipboardFormats);
                    loaded.NotificationTimeoutSeconds = Math.Clamp(loaded.NotificationTimeoutSeconds, 2, 60);
                    loaded.NotificationClickAction = NormalizeNotificationClickAction(loaded.NotificationClickAction);
                    loaded.NotificationSoundPath ??= "";
                    loaded.TrayLeftClickAction = NormalizeTrayAction(loaded.TrayLeftClickAction, "show_main");
                    loaded.TrayDoubleClickAction = NormalizeTrayAction(loaded.TrayDoubleClickAction, "none");
                    loaded.WindowMenuMaxTitleLength = Math.Clamp(loaded.WindowMenuMaxTitleLength, 20, 200);
                    loaded.FixedSizes = Capture.FixedSizePreset.NormalizeStrings(loaded.FixedSizes);
                    loaded.RecentColors = Editor.EditorStyleStore.NormalizeRecentColors(loaded.RecentColors);
                    loaded.EditorStyles = Editor.EditorStyleStore.NormalizeEditorStyles(loaded.EditorStyles);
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

    public void Save(string? path = null)
    {
        string targetPath = string.IsNullOrWhiteSpace(path) ? SettingsPath : path;
        string? directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        // Write to a sibling temp file first and atomically move it into place so an
        // interrupted write can never truncate or corrupt settings.json.
        string tempPath = targetPath + ".tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    /// <summary>
    /// Expands the filename template into a concrete file name without extension.
    /// Uses <see cref="FilenameCounter"/> for {counter} (or {counter:000}). When advanceCounter
    /// is true, increments FilenameCounter in memory only — callers persist with Save() after
    /// the file has actually been written so cancelled dialogs never burn counter numbers.
    /// </summary>
    public string BuildFileName(DateTime now, bool advanceCounter = false) =>
        BuildFileName(new FilenameContext { Now = now, Counter = Math.Max(1, FilenameCounter) }, advanceCounter);

    public string BuildFileName(FilenameContext ctx, bool advanceCounter = false)
    {
        int currentCounter = Math.Max(1, ctx.Counter);
        string name = PrintSync.Services.FilenameTemplate.Expand(
            FilenameTemplate, ctx with { Counter = currentCounter }, TitleFixRules, CleanWindowTitles);
        if (advanceCounter) FilenameCounter = currentCounter + 1;
        return name;
    }

    /// <summary>Increments FilenameCounter in memory after a file using the template was written.</summary>
    public void AdvanceFilenameCounter()
    {
        FilenameCounter = Math.Max(1, FilenameCounter) + 1;
    }

    /// <summary>True when the configured template includes a counter token ({counter}, {counter:000}, ${NUM}).</summary>
    public bool TemplateUsesCounter => PrintSync.Services.FilenameTemplate.UsesCounter(FilenameTemplate);
}
