using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using PrintSync.Services.Destinations;
using PrintSync.Services.Integrations;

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
    public const string ExportBmp = "bmp";
    public const string ExportTiff = "tiff";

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
        ["open_editor", "save_direct", "save_as", "copy_image", "copy_ocr", "copy_path", "print", "upload"];

    public static readonly string[] SupportedTrayActions =
        ["context_menu", "show_main", "capture_region", "capture_last_region", "capture_window_pick",
         "capture_fullscreen", "capture_clipboard", "capture_text_mode", "open_last_in_explorer", "open_last_in_editor",
         "open_settings", "none"];

    /// <summary>Post-capture behavior: "preview" (main window), "picker" (popup near cursor) or "auto" (AutoPostDestinations).</summary>
    public string PostCaptureMode { get; set; } = PostModePreview;

    /// <summary>Ordered destination IDs executed sequentially when PostCaptureMode is "auto".</summary>
    public List<string> AutoPostDestinations { get; set; } = ["copy_image", "save_direct"];

    /// <summary>Keep a safety copy in the local Library regardless of post-capture destination (independent of exported files).</summary>
    public bool SaveToLibrary { get; set; } = true;

    /// <summary>Store editable .psync project sidecars next to Library captures.</summary>
    public bool SaveEditableProjectsInLibrary { get; set; } = true;

    // ----- M15.1 printing -----

    public bool PrintPromptOptions { get; set; } = true;
    public string PrintPrinterName { get; set; } = "";
    public bool PrintAllowRotate { get; set; }
    public bool PrintAllowEnlarge { get; set; }
    public bool PrintAllowShrink { get; set; } = true;
    public bool PrintCenter { get; set; } = true;
    public bool PrintInvert { get; set; }
    public bool PrintGrayscale { get; set; }
    public bool PrintMonochrome { get; set; }
    public int PrintMonochromeThreshold { get; set; } = 127;
    public bool PrintFooter { get; set; } = true;
    public string PrintFooterPattern { get; set; } = "{date:D} {date:T} - {title}";

    /// <summary>User's export directory for SaveDirect and default SaveAs folder. Empty falls back to Pictures\PrintSync-Captures.</summary>
    public string OutputDirectory { get; set; } = "";

    /// <summary>Save every new capture to the configured output folder, independently of the post-capture mode.</summary>
    public bool AutoSaveCapturesToFolder { get; set; } = true;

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
    public int EditorStepStart { get; set; } = 1;
    public int EditorBorderWidth { get; set; } = 12;
    public string EditorBorderColor { get; set; } = "#FFFFFFFF";
    public int EditorShadowOffsetX { get; set; } = 6;
    public int EditorShadowOffsetY { get; set; } = 6;
    public int EditorShadowBlurRadius { get; set; } = 12;
    public int EditorShadowDarknessPercent { get; set; } = 50;
    public int EditorTornToothHeight { get; set; } = 12;
    public int EditorTornHorizontalRange { get; set; } = 20;
    public int EditorTornVerticalRange { get; set; } = 20;
    public bool EditorTornLeft { get; set; } = true;
    public bool EditorTornRight { get; set; } = true;
    public bool EditorTornTop { get; set; } = true;
    public bool EditorTornBottom { get; set; } = true;
    public bool EditorTornGenerateShadow { get; set; } = true;

    public static string DefaultOutputDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PrintSync-Captures");

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveOutputDirectory =>
        string.IsNullOrWhiteSpace(OutputDirectory)
            ? DefaultOutputDirectory
            : OutputDirectory;

    public string FilenameTemplate { get; set; } = "PrintSync_{yyyy-MM-dd_HH-mm-ss}";

    /// <summary>Persisted value used for the {counter} token in filename templates (always &gt;= 1).</summary>
    public int FilenameCounter { get; set; } = 1;

    /// <summary>Default export/upload image format: png, jpg, webp, bmp or tiff.</summary>
    public string ExportFormat { get; set; } = ExportPng;

    public int JpegQuality { get; set; } = 90;
    public int WebpQuality { get; set; } = 90;
    public bool PromptQualityOnSave { get; set; }
    public int PngCompression { get; set; } = 6;
    public bool ReduceColorsTo256 { get; set; }
    public bool AutoReduceColors { get; set; }
    public string OptimizePngCommand { get; set; } = "";
    public string OptimizePngCommandArguments { get; set; } = "{0}";

    // ----- M17.4 screen text mode -----
    public const string TextModeCopyAndClose = "copy_and_close";
    public const string TextModeCopyAndShow = "copy_and_show";
    public string TextModePostAction { get; set; } = TextModeCopyAndClose;
    public static string NormalizeTextModePostAction(string? value) =>
        string.Equals(value?.Trim(), TextModeCopyAndShow, StringComparison.OrdinalIgnoreCase)
            ? TextModeCopyAndShow : TextModeCopyAndClose;

    // ----- M18.2 MCP & AI privacy -----
    public bool McpEnabled { get; set; } = true;
    public bool McpAllowInteractiveRecipes { get; set; }
    public bool NotifyOnMcpCapture { get; set; } = true;

    // ----- M17.2 automatic OCR indexing & privacy -----
    public bool AutoOcrIndexing { get; set; } = true;
    public bool ExcludeSensitiveFromOcr { get; set; } = true;

    /// <summary>
    /// When true, Copy text immediately copies all recognised text from the selected area.
    /// When false (default), the selected area stays displayed with selectable OCR lines so the user can copy only what they want.
    /// </summary>
    public bool AutoCopyOcrText { get; set; }
    public List<string> PrivacyExcludedProcesses { get; set; } = DefaultPrivacyExcludedProcesses();

    public static List<string> DefaultPrivacyExcludedProcesses() =>
        ["KeePass", "KeePassXC", "1Password", "Bitwarden", "Dashlane", "LastPass"];

    public static List<string> NormalizePrivacyExcludedProcesses(IEnumerable<string>? items, bool useDefaultsWhenNull = true)
    {
        if (items is null) return useDefaultsWhenNull ? DefaultPrivacyExcludedProcesses() : [];
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? raw in items)
        {
            string value = (raw ?? "").Trim();
            if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
            if (value.Length == 0 || value.Length > 80 || !seen.Add(value)) continue;
            result.Add(value);
            if (result.Count >= 100) break;
        }
        return result;
    }

    // ----- M15.4 external commands -----
    public List<ExternalCommandDefinition> ExternalCommands { get; set; } = [];
    public int ExternalCommandTimeoutSeconds { get; set; } = 60;
    public bool AllowShellInterpreters { get; set; }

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

    /// <summary>UI theme: system (follows Windows), dark or light.</summary>
    public string UiTheme { get; set; } = Theme.ThemeService.System;

    /// <summary>Master switch for global hotkeys (temporarily suspend without deleting bindings).</summary>
    public bool HotkeysEnabled { get; set; } = true;

    // ----- M19.3 performance, RDP and CaptureWait -----
    /// <summary>RDP rendering optimization: "auto" (follows Terminal Services session), "on" or "off".</summary>
    public string OptimizeForRdp { get; set; } = Performance.PerformanceTuning.Auto;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool EffectiveOptimizeForRdp => Performance.PerformanceTuning.EffectiveOptimizeForRdp(OptimizeForRdp);

    /// <summary>Trim the process working set after the main window has been hidden for a while (performance penalty on next capture).</summary>
    public bool MinimizeWorkingSetSize { get; set; }

    /// <summary>Preload OCR ONNX models shortly after startup when AutoOcrIndexing is enabled.</summary>
    public bool PrewarmOcr { get; set; } = true;

    /// <summary>Wait for the screen to stabilize before capturing (menus, slow-painting apps).</summary>
    public bool CaptureWaitEnabled { get; set; }
    public int CaptureWaitTimeoutMs { get; set; } = 3000;
    public int CaptureWaitStableMs { get; set; } = 400;

    // ----- M19.4 UI Automation snapping -----
    /// <summary>Snap window-picker overlays to UI Automation child controls (off by default).</summary>
    public bool UiSnappingEnabled { get; set; }
    public List<string> UiAutomationExcludedProcesses { get; set; } = [];

    public static List<string> NormalizeUiAutomationExcludedProcesses(IEnumerable<string>? items)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (items is null) return result;
        foreach (string? raw in items)
        {
            string value = (raw ?? "").Trim();
            if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) value = value[..^4];
            if (value.Length == 0 || value.Length > 80 || !seen.Add(value)) continue;
            result.Add(value);
            if (result.Count >= 100) break;
        }
        return result;
    }

    // ----- M15.3 Email -----
    public string MailTo { get; set; } = "";
    public string MailCc { get; set; } = "";
    public string MailBcc { get; set; } = "";
    public string EmailSubjectPattern { get; set; } = "{title}";
    public string EmailMethod { get; set; } = "outlook";
    public bool PreferOutlookForEmail { get; set; } = true;
    public string MailFormat { get; set; } = "Html";

    public static string NormalizeEmailMethod(string? value) =>
        string.Equals(value?.Trim(), "mapi", StringComparison.OrdinalIgnoreCase) ? "mapi" : "outlook";

    public static string NormalizeMailFormat(string? value) =>
        string.Equals(value?.Trim(), "Text", StringComparison.OrdinalIgnoreCase) ? "Text" : "Html";

    // ----- M16.1 destination modules -----
    public List<string> DisabledDestinationModules { get; set; } = [];
    public List<string> ExcludedDestinations { get; set; } = [];

    // ----- M16.3 Imgur -----
    public string ImgurClientId { get; set; } = "";
    public string ImgurAccessTokenProtected { get; set; } = "";
    public bool ImgurAnonymousAccess { get; set; } = true;
    public string ImgurUploadFormat { get; set; } = "png";
    public int ImgurUploadJpegQuality { get; set; } = 90;
    public bool ImgurReduceColors { get; set; }
    public bool ImgurCopyLinkToClipboard { get; set; } = true;
    public bool ImgurUsePageLink { get; set; }
    public bool ImgurAddTitle { get; set; }
    public bool ImgurAddFilename { get; set; }
    public string ImgurTitlePattern { get; set; } = "{yyyyMMdd-HHmm}";
    public string ImgurApiBaseUrl { get; set; } = "https://api.imgur.com/3";

    // ----- M16.4 Office -----
    public string OfficeOutlookEmailFormat { get; set; } = "Html";
    public string OfficeEmailSubjectPattern { get; set; } = "{title}";
    public string OfficeEmailTo { get; set; } = "";
    public string OfficeEmailCc { get; set; } = "";
    public string OfficeEmailBcc { get; set; } = "";
    public bool OfficeOutlookAllowExportInMeetings { get; set; }
    public bool OfficeWordLockAspectRatio { get; set; } = true;
    public bool OfficePowerpointLockAspectRatio { get; set; } = true;
    public string OfficePowerpointSlideLayout { get; set; } = "ppLayoutPictureWithCaption";
    public string OfficeTargetDocument { get; set; } = "new";
    public int MaxUploadHistory { get; set; } = 500;

    public static string NormalizeOfficeEmailFormat(string? value) =>
        string.Equals(value?.Trim(), "Text", StringComparison.OrdinalIgnoreCase) ? "Text" : "Html";

    public static string NormalizeOfficeTargetDocument(string? value) =>
        string.Equals(value?.Trim(), "active", StringComparison.OrdinalIgnoreCase) ? "active" : "new";

    public static string NormalizeImgurUploadFormat(string? value) =>
        string.Equals(value?.Trim(), "jpg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";

    public static List<string> NormalizeIdList(IEnumerable<string>? items)
    {
        var result = new List<string>();
        if (items is null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? raw in items)
        {
            string value = (raw ?? "").Trim().ToLowerInvariant();
            if (value.Length == 0 || value.Length > 80 || !seen.Add(value)) continue;
            result.Add(value);
            if (result.Count >= 100) break;
        }
        return result;
    }

    // ----- v2.x MP4 video recording -----
    public int VideoFps { get; set; } = 15;
    public int VideoBitrateMbps { get; set; } = 4;
    public bool VideoIncludeCursor { get; set; } = true;
    public bool VideoCaptureSystemAudio { get; set; } = true;
    public bool VideoCaptureMic { get; set; }

    // ----- M20.1 QR / barcode scanning -----
    /// <summary>Opt-in: decode QR codes on capture, store their text in the Library and show a discreet banner.</summary>
    public bool ScanQrOnCapture { get; set; }
    /// <summary>"qr" (default, faster) or "all" (all ZXing formats).</summary>
    public string ScanQrFormats { get; set; } = Scan.BarcodeService.FormatQr;
    public static string NormalizeScanQrFormats(string? value) => Scan.BarcodeService.NormalizeFormats(value);

    // ----- M19.5 profile restrictions -----
    /// <summary>Hide the system tray icon; re-running PrintSync.exe shows the existing instance via IPC.</summary>
    public bool HideTrayIcon { get; set; }

    /// <summary>Block opening Settings / Quick Preferences from the UI (editable in settings.json with the app closed).</summary>
    public bool DisableSettings { get; set; }

    /// <summary>Configurable global hotkeys for region / full screen / window capture.</summary>
    public HotkeySettings Hotkeys { get; set; } = new();

    /// <summary>Duration in seconds for animated GIF screen recordings (3, 5 or 8).</summary>
    public int GifDurationSeconds { get; set; } = 5;

    /// <summary>Launch PrintSync automatically when signing in to Windows (enabled by default).</summary>
    public bool RunAtStartup { get; set; } = true;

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
                    "HTML" => "HTML",
                    "HTMLDATAURL" => "HTMLDATAURL",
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
                bool isExternal = clean is not null
                    && clean.StartsWith(ExternalCommandDestinationHandler.Prefix, StringComparison.Ordinal)
                    && clean.Length > ExternalCommandDestinationHandler.Prefix.Length + 1
                    && clean.Length <= ExternalCommandDestinationHandler.Prefix.Length + 64;
                if (clean is not null && (KnownPostDestinationIds.Contains(clean) || isExternal) && !result.Contains(clean))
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

    public static string NormalizeExportFormat(string? format) => format?.Trim().ToLowerInvariant() switch
    {
        ExportJpeg or "jpeg" => ExportJpeg,
        ExportWebp => ExportWebp,
        ExportBmp => ExportBmp,
        ExportTiff or "tif" => ExportTiff,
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
        bool isDefaultPath = string.IsNullOrWhiteSpace(path);
        string settingsFile = isDefaultPath ? SettingsPath : path!;
        bool settingsFileExisted = File.Exists(settingsFile);
        // Never consult machine-wide installer registry from isolated/test data directories.
        bool allowInstallerRegistry = isDefaultPath && DataDirectoryOverride is null;
        try
        {
            if (File.Exists(settingsFile))
            {
                string rawJson = File.ReadAllText(settingsFile);
                var loaded = JsonSerializer.Deserialize<AppSettings>(rawJson);
                if (loaded is not null)
                {
                    // One-time migration for existing profiles that predate ExternalCommands: pre-populate MS Paint if detected.
                    if (!rawJson.Contains("\"ExternalCommands\"", StringComparison.OrdinalIgnoreCase))
                        loaded.ExternalCommands = ExternalCommandDefinition.CreateDefaultPresets();
                    loaded.ExternalCommands = ExternalCommandDefinition.NormalizeList(loaded.ExternalCommands);
                    loaded.ExternalCommandTimeoutSeconds = Math.Clamp(loaded.ExternalCommandTimeoutSeconds, 5, 3600);
                    loaded.PrivacyExcludedProcesses = NormalizePrivacyExcludedProcesses(loaded.PrivacyExcludedProcesses, useDefaultsWhenNull: true);
                    loaded.TextModePostAction = NormalizeTextModePostAction(loaded.TextModePostAction);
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
                    loaded.UiTheme = Theme.ThemeService.NormalizeTheme(loaded.UiTheme);
                    loaded.ScanQrFormats = NormalizeScanQrFormats(loaded.ScanQrFormats);
                    loaded.DisabledDestinationModules = NormalizeIdList(loaded.DisabledDestinationModules);
                    loaded.ExcludedDestinations = NormalizeIdList(loaded.ExcludedDestinations);
                    loaded.ImgurUploadFormat = NormalizeImgurUploadFormat(loaded.ImgurUploadFormat);
                    loaded.EmailMethod = NormalizeEmailMethod(loaded.EmailMethod);
                    loaded.MailFormat = NormalizeMailFormat(loaded.MailFormat);
                    loaded.ImgurUploadJpegQuality = Math.Clamp(loaded.ImgurUploadJpegQuality, 1, 100);
                    loaded.OfficeOutlookEmailFormat = NormalizeOfficeEmailFormat(loaded.OfficeOutlookEmailFormat);
                    loaded.OfficeTargetDocument = NormalizeOfficeTargetDocument(loaded.OfficeTargetDocument);
                    loaded.MaxUploadHistory = Math.Clamp(loaded.MaxUploadHistory, 10, 5000);
                    loaded.VideoFps = Math.Clamp(loaded.VideoFps, 5, 30);
                    loaded.VideoBitrateMbps = Math.Clamp(loaded.VideoBitrateMbps, 1, 20);
                    loaded.OptimizeForRdp = Performance.PerformanceTuning.NormalizeRdpMode(loaded.OptimizeForRdp);
                    loaded.CaptureWaitTimeoutMs = Math.Clamp(loaded.CaptureWaitTimeoutMs, 100, 30000);
                    loaded.CaptureWaitStableMs = Math.Clamp(loaded.CaptureWaitStableMs, 50, 5000);
                    loaded.UiAutomationExcludedProcesses = NormalizeUiAutomationExcludedProcesses(loaded.UiAutomationExcludedProcesses);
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
                    loaded.AutoPostDestinations = NormalizeAutoPostDestinations(loaded.AutoPostDestinations)
                        .Where(id => !id.StartsWith(ExternalCommandDestinationHandler.Prefix, StringComparison.OrdinalIgnoreCase)
                            || loaded.ExternalCommands.Any(c => ExternalCommandDestinationHandler.DestinationIdFor(c.Id)
                                .Equals(id, StringComparison.OrdinalIgnoreCase)))
                        .ToList();
                    loaded.OutputDirectory ??= "";
                    loaded.LastExportDirectory ??= "";
                    loaded.LastExportedFilePath ??= "";
                    loaded.OutputFileIfExists = NormalizeFilePolicy(loaded.OutputFileIfExists);
                    loaded.PrintPrinterName ??= "";
                    loaded.PrintMonochromeThreshold = Math.Clamp(loaded.PrintMonochromeThreshold, 0, 255);
                    loaded.PrintFooterPattern = string.IsNullOrWhiteSpace(loaded.PrintFooterPattern)
                        ? "{date:D} {date:T} - {title}"
                        : loaded.PrintFooterPattern;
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
                    loaded.EditorStepStart = Math.Clamp(loaded.EditorStepStart, 1, 999);
                    loaded.EditorBorderWidth = Math.Clamp(loaded.EditorBorderWidth, 1, 40);
                    loaded.EditorBorderColor = NormalizeEditorEffectColor(loaded.EditorBorderColor);
                    loaded.EditorShadowOffsetX = Math.Clamp(loaded.EditorShadowOffsetX, -30, 30);
                    loaded.EditorShadowOffsetY = Math.Clamp(loaded.EditorShadowOffsetY, -30, 30);
                    loaded.EditorShadowBlurRadius = Math.Clamp(loaded.EditorShadowBlurRadius, 2, 50);
                    loaded.EditorShadowDarknessPercent = Math.Clamp(loaded.EditorShadowDarknessPercent, 0, 100);
                    loaded.EditorTornToothHeight = Math.Clamp(loaded.EditorTornToothHeight, 1, 500);
                    loaded.EditorTornHorizontalRange = Math.Clamp(loaded.EditorTornHorizontalRange, 4, 100);
                    loaded.EditorTornVerticalRange = Math.Clamp(loaded.EditorTornVerticalRange, 4, 100);
                    loaded.JpegQuality = Math.Clamp(loaded.JpegQuality, 1, 100);
                    loaded.WebpQuality = Math.Clamp(loaded.WebpQuality, 1, 100);
                    loaded.PngCompression = Math.Clamp(loaded.PngCompression, 0, 9);
                    loaded.OptimizePngCommand ??= "";
                    loaded.OptimizePngCommandArguments = string.IsNullOrWhiteSpace(loaded.OptimizePngCommandArguments)
                        ? "{0}" : loaded.OptimizePngCommandArguments;
                    ApplyInstallerLanguage(loaded, settingsFileExisted, allowInstallerRegistry);
                    return loaded;
                }
            }
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }
        var fresh = new AppSettings();
        ApplyInstallerLanguage(fresh, fileExisted: false, allowRegistry: allowInstallerRegistry);
        return fresh;
    }

    /// <summary>
    /// Maps Inno Setup's internal {language} name to a PrintSync UI language preference.
    /// </summary>
    public static string? MapInstallerLanguage(string? installerLanguage) =>
        installerLanguage?.Trim().ToLowerInvariant() switch
        {
            "portuguese" or "portugues" or "pt" or "pt-pt" or "pt-br" => Localization.Localizer.Portuguese,
            "english" or "en" or "en-us" or "en-gb" => Localization.Localizer.English,
            _ => null
        };

    /// <summary>
    /// Installer language applies on a fresh profile or while the app language is still "system";
    /// an explicit user language choice in settings.json is never overridden by a reinstall.
    /// </summary>
    public static string ResolveInitialLanguagePreference(string? currentLanguage, bool fileExisted, string? installerLanguage)
    {
        string normalized = Localization.Localizer.NormalizePreference(currentLanguage);
        if (fileExisted && normalized != Localization.Localizer.SystemPreference)
            return normalized;
        return MapInstallerLanguage(installerLanguage) ?? normalized;
    }

    private static void ApplyInstallerLanguage(AppSettings target, bool fileExisted, bool allowRegistry)
    {
        if (fileExisted && target.Language != Localization.Localizer.SystemPreference) return;
        string next = ResolveInitialLanguagePreference(
            target.Language, fileExisted, allowRegistry ? ReadInstallerLanguageFromRegistry() : null);
        if (string.Equals(target.Language, next, StringComparison.Ordinal)) return;
        target.Language = next;
        if (allowRegistry)
        {
            try { target.Save(); }
            catch { /* Persisted on the next regular settings save. */ }
        }
    }

    private static string? ReadInstallerLanguageFromRegistry()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\PrintSync", writable: false);
            return key?.GetValue("InstallerLanguage") as string;
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeEditorEffectColor(string? color)
    {
        string value = string.IsNullOrWhiteSpace(color) ? "#FFFFFFFF" : color.Trim();
        if (value.Length is 7 or 9 && value[0] == '#'
            && value.AsSpan(1).ToString().All(Uri.IsHexDigit))
            return value.ToUpperInvariant();
        return "#FFFFFFFF";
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
