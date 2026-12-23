using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Diagnostics;
using PrintSync.Services.Export;
using PrintSync.Services.Localization;

namespace PrintSync.Views;

/// <summary>Modal settings dialog: language, capture, filename, library, export format, upload and Print Screen takeover.</summary>
public partial class SettingsWindow : Window
{
    public int DelaySeconds { get; private set; }
    public int DelayMilliseconds { get; private set; }
    public string FilenameTemplate { get; private set; } = "";
    public bool UsePrintScreenKey { get; private set; }
    public string PrintScreenAction { get; private set; } = AppSettings.PrintScreenRegion;
    public string ExportFormat { get; private set; } = AppSettings.ExportPng;
    public string UploadType { get; private set; } = AppSettings.UploadHttp;
    public string UiLanguage { get; private set; } = Localizer.SystemPreference;
    public int MaxHistory { get; private set; } = 100;
    public bool ShowOnboardingRequested { get; private set; }
    public int GifDurationSeconds { get; private set; } = 5;
    public List<CaptureRecipe> Recipes { get; private set; } = [];
    public bool? RunAtStartup { get; private set; }
    public HotkeySettings Hotkeys { get; private set; } = new();

    public bool SelectionImmediateOnMouseUp { get; private set; }
    public string ScreenCaptureMode { get; private set; } = "auto";
    public int FixedMonitorIndex { get; private set; }
    public bool CaptureMousepointer { get; private set; }
    public string WindowCaptureMode { get; private set; } = "auto";
    public bool WindowTransparentCorners { get; private set; }
    public int WindowCornerRadiusPx { get; private set; }
    public int WindowCropLeft { get; private set; }
    public int WindowCropTop { get; private set; }
    public int WindowCropRight { get; private set; }
    public int WindowCropBottom { get; private set; }
    public bool ShowWindowThumbnails { get; private set; } = true;
    public List<WindowCaptureRule> WindowRules { get; private set; } = [];

    private readonly List<CaptureRecipe> _recipes = [];
    private readonly List<WindowCaptureRule> _windowRules = [];
    private readonly StartupService _startup = new();

    private readonly string _httpTokenProtected;
    private readonly string _webhookTokenProtected;
    private readonly string _s3SecretProtected;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        DelaySeconds = settings.DelaySeconds;
        DelayMilliseconds = settings.DelayMilliseconds;
        FilenameTemplate = settings.FilenameTemplate;
        UsePrintScreenKey = settings.UsePrintScreenKey;
        PrintScreenAction = AppSettings.NormalizePrintScreenAction(settings.PrintScreenAction);
        ExportFormat = AppSettings.NormalizeExportFormat(settings.ExportFormat);
        UploadType = AppSettings.NormalizeUploadType(settings.UploadType);
        UiLanguage = Localizer.NormalizePreference(settings.Language);
        _originalLanguage = UiLanguage;
        MaxHistory = settings.MaxHistory;
        _httpTokenProtected = settings.HttpTokenProtected;
        _webhookTokenProtected = settings.WebhookTokenProtected;
        _s3SecretProtected = settings.S3SecretKeyProtected;

        TemplateBox.Text = settings.FilenameTemplate;
        Hotkeys = (settings.Hotkeys ?? new HotkeySettings()).Normalize();
        HotkeyRegionBox.Text = Hotkeys.Region;
        HotkeyFullscreenBox.Text = Hotkeys.Fullscreen;
        HotkeyWindowBox.Text = Hotkeys.Window;
        HotkeyLastRegionBox.Text = Hotkeys.Additional.TryGetValue(HotkeySettings.ActionLastRegion, out string? hkLast) ? hkLast : "";
        HotkeyActiveWindowBox.Text = Hotkeys.Additional.TryGetValue(HotkeySettings.ActionActiveWindow, out string? hkActive) ? hkActive : "";
        HotkeyClipboardBox.Text = Hotkeys.Additional.TryGetValue(HotkeySettings.ActionClipboardImage, out string? hkClip) ? hkClip : "";

        (UiLanguage switch
        {
            Localizer.English => LangEn,
            Localizer.Portuguese => LangPt,
            _ => LangSystem
        }).IsChecked = true;

        MaxHistoryBox.Text = settings.MaxHistory.ToString(System.Globalization.CultureInfo.InvariantCulture);

        (settings.GifDurationSeconds switch { 3 => Gif3, 8 => Gif8, _ => Gif5 }).IsChecked = true;
        RModeRegion.IsChecked = true;
        PostPreview.IsChecked = true;
        _recipes.AddRange(CaptureRecipe.NormalizeList(settings.Recipes));
        RefreshRecipesList();

        var target = settings.DelaySeconds switch
        {
            1 => Delay1,
            2 => Delay2,
            3 => Delay3,
            5 => Delay5,
            10 => Delay10,
            _ => Delay0
        };
        target.IsChecked = true;

        var actionTarget = PrintScreenAction switch
        {
            AppSettings.PrintScreenFullscreen => PrintScreenFullscreen,
            AppSettings.PrintScreenWindow => PrintScreenWindow,
            _ => PrintScreenRegion
        };
        actionTarget.IsChecked = true;

        // M11 capture settings
        SelectionImmediateOnMouseUp = settings.SelectionImmediateOnMouseUp;
        CaptureMousepointer = settings.CaptureMousepointer;
        ScreenCaptureMode = AppSettings.NormalizeScreenCaptureMode(settings.ScreenCaptureMode);
        WindowCaptureMode = AppSettings.NormalizeWindowCaptureMode(settings.WindowCaptureMode);
        WindowTransparentCorners = settings.WindowTransparentCorners;
        WindowCornerRadiusPx = settings.WindowCornerRadiusPx;
        WindowCropLeft = settings.WindowCropLeft;
        WindowCropTop = settings.WindowCropTop;
        WindowCropRight = settings.WindowCropRight;
        WindowCropBottom = settings.WindowCropBottom;
        ShowWindowThumbnails = settings.ShowWindowThumbnails;
        FixedMonitorIndex = Math.Max(0, settings.FixedMonitorIndex);

        CaptureCursorToggle.IsChecked = CaptureMousepointer;
        SelectionImmediateToggle.IsChecked = SelectionImmediateOnMouseUp;
        ShowThumbnailsToggle.IsChecked = ShowWindowThumbnails;
        WindowTransparentCornersToggle.IsChecked = WindowTransparentCorners;
        CornerRadiusBox.Text = WindowCornerRadiusPx.ToString(System.Globalization.CultureInfo.InvariantCulture);
        WinCropLeftBox.Text = WindowCropLeft.ToString(System.Globalization.CultureInfo.InvariantCulture);
        WinCropTopBox.Text = WindowCropTop.ToString(System.Globalization.CultureInfo.InvariantCulture);
        WinCropRightBox.Text = WindowCropRight.ToString(System.Globalization.CultureInfo.InvariantCulture);
        WinCropBottomBox.Text = WindowCropBottom.ToString(System.Globalization.CultureInfo.InvariantCulture);
        (ScreenCaptureMode == "fixed" ? ScreenModeFixed : ScreenModeAuto).IsChecked = true;

        WindowModeBox.SelectedIndex = WindowCaptureMode switch
        {
            "screen" => 1,
            "printwindow" => 2,
            _ => 0
        };
        WinModeAuto.Content = Localizer.Instance.Get("WindowMode_Auto");
        WinModeScreen.Content = Localizer.Instance.Get("WindowMode_Screen");
        WinModePrint.Content = Localizer.Instance.Get("WindowMode_PrintWindow");

        try
        {
            var monitors = Monitors.GetMonitors();
            FixedMonitorBox.ItemsSource = monitors.Select(m => m.DisplayName).ToList();
            FixedMonitorBox.SelectedIndex = monitors.Count > 0 ? Math.Clamp(FixedMonitorIndex, 0, monitors.Count - 1) : 0;
        }
        catch
        {
            FixedMonitorBox.ItemsSource = new[] { "Monitor 1" };
            FixedMonitorBox.SelectedIndex = 0;
        }

        _windowRules.AddRange(PrintSync.Services.Capture.WindowCaptureRules.NormalizeList(settings.WindowCaptureRules));
        RefreshWindowRulesList();

        (ExportFormat switch
        {
            AppSettings.ExportJpeg => FormatJpeg,
            AppSettings.ExportWebp => FormatWebp,
            _ => FormatPng
        }).IsChecked = true;

        (UploadType switch
        {
            AppSettings.UploadWebhook => UploadWebhook,
            AppSettings.UploadS3 => UploadS3,
            _ => UploadHttp
        }).IsChecked = true;

        HttpUrlBox.Text = settings.HttpUploadUrl;
        HttpFieldBox.Text = string.IsNullOrWhiteSpace(settings.HttpFieldName) ? "file" : settings.HttpFieldName;
        HttpTokenBox.Password = SecretProtector.TryUnprotect(settings.HttpTokenProtected);

        WebhookUrlBox.Text = settings.WebhookUrl;
        WebhookTokenBox.Password = SecretProtector.TryUnprotect(settings.WebhookTokenProtected);

        S3EndpointBox.Text = settings.S3Endpoint;
        S3RegionBox.Text = settings.S3Region;
        S3BucketBox.Text = settings.S3Bucket;
        S3AccessBox.Text = settings.S3AccessKey;
        S3SecretBox.Password = SecretProtector.TryUnprotect(settings.S3SecretKeyProtected);
        S3PrefixBox.Text = settings.S3KeyPrefix;
        S3PublicUrlBox.Text = settings.S3PublicBaseUrl;

        PrintScreenToggle.IsChecked = settings.UsePrintScreenKey;
        StartupToggle.IsChecked = _startup.IsEnabled(_startup.BuildCommand());

        // Live preview of language choice while editing settings.
        LangSystem.Checked += (_, _) => PreviewLanguage(Localizer.SystemPreference);
        LangEn.Checked += (_, _) => PreviewLanguage(Localizer.English);
        LangPt.Checked += (_, _) => PreviewLanguage(Localizer.Portuguese);

        UpdatePrintScreenUi();
        UpdateUploadPanels();
        HotkeyRegionBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyFullscreenBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyWindowBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyLastRegionBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyActiveWindowBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyClipboardBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        UpdateHotkeyWarning();

        Closed += (_, _) => Localizer.Instance.SetLanguagePreference(_originalLanguage);
    }

    private string _originalLanguage { get; }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void UpdateHotkeyWarning()
    {
        if (HotkeyWarningText is null) return;
        var required = new[]
        {
            HotkeyRegionBox.Text.Trim(),
            HotkeyFullscreenBox.Text.Trim(),
            HotkeyWindowBox.Text.Trim()
        };
        var optional = new[]
        {
            HotkeyLastRegionBox.Text.Trim(),
            HotkeyActiveWindowBox.Text.Trim(),
            HotkeyClipboardBox.Text.Trim()
        };

        var parsed = new List<HotkeyBinding>();
        bool invalid = false;
        foreach (string s in required)
        {
            if (!HotkeyBinding.TryParse(s, out var b)) { invalid = true; continue; }
            if (parsed.Any(b.ConflictsWith)) { invalid = true; continue; }
            parsed.Add(b);
        }
        foreach (string s in optional)
        {
            if (string.IsNullOrWhiteSpace(s)) continue; // optional hotkeys can be disabled
            if (!HotkeyBinding.TryParse(s, out var b)) { invalid = true; continue; }
            if (parsed.Any(b.ConflictsWith)) { invalid = true; continue; }
            parsed.Add(b);
        }
        HotkeyWarningText.Visibility = invalid ? Visibility.Visible : Visibility.Collapsed;
        HotkeyWarningText.Text = Localizer.Instance.Get("Settings_HotkeyInvalid");
    }

    private void HotkeyGreenshotPreset_Click(object sender, RoutedEventArgs e)
    {
        HotkeyRegionBox.Text = "Ctrl+PrintScreen";
        HotkeyFullscreenBox.Text = "Alt+Ctrl+Enter";
        HotkeyWindowBox.Text = "Alt+PrintScreen";
        HotkeyLastRegionBox.Text = "Shift+PrintScreen";
        CaptureCursorToggle.IsChecked = true; // Greenshot's CaptureMousepointer=True habit
        UpdateHotkeyWarning();
    }

    private void ViewLogs_Click(object sender, RoutedEventArgs e)
    {
        var viewer = new LogViewerWindow();
        if (IsVisible) viewer.Owner = this;
        viewer.Show();
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var hotLines = (Application.Current?.MainWindow as MainWindow)?.BuildHotkeyDiagnosticLines()
                           ?? new List<string>();
            var snapshot = DiagnosticsReport.CollectCurrent(AppSettings.Load(), hotLines);
            string report = DiagnosticsReport.Build(snapshot);
            Clipboard.SetText(report);
            DiagnosticsStatusText.Text = Localizer.Instance.Get("Settings_DiagnosticsCopied");
        }
        catch (Exception ex)
        {
            DiagnosticsStatusText.Text = ex.Message;
        }
    }

    private void PreviewLanguage(string preference)
    {
        if (UiLanguage == preference) return;
        UiLanguage = preference;
        Localizer.Instance.SetLanguagePreference(preference);
        UpdatePrintScreenUi();
    }

    private void PrintScreenToggle_Changed(object sender, RoutedEventArgs e) => UpdatePrintScreenUi();

    private void UpdatePrintScreenUi()
    {
        if (PrintScreenOptions is null || PrintScreenStatusText is null) return;
        var loc = Localizer.Instance;
        bool on = PrintScreenToggle.IsChecked == true;
        PrintScreenOptions.IsEnabled = on;
        PrintScreenStatusText.Text = loc.Get(on ? "Settings_PrintScreenOn" : "Settings_PrintScreenOff");
    }

    private void UploadType_Checked(object sender, RoutedEventArgs e) => UpdateUploadPanels();

    private void UpdateUploadPanels()
    {
        if (HttpPanel is null || WebhookPanel is null || S3Panel is null) return;
        HttpPanel.Visibility = UploadHttp.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        WebhookPanel.Visibility = UploadWebhook.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        S3Panel.Visibility = UploadS3.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenLibrary_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDirectory);
            Process.Start("explorer.exe", $"\"{AppSettings.DataDirectory}\"");
        }
        catch
        {
            // Best-effort shell launch.
        }
    }

    private void Onboarding_Click(object sender, RoutedEventArgs e)
    {
        // Open onboarding directly over Settings without touching DialogResult or closing
        // this window, so Recipes and unsaved edits in Settings are never lost.
        var currentHotkeys = new HotkeySettings
        {
            Region = HotkeyRegionBox.Text.Trim(),
            Fullscreen = HotkeyFullscreenBox.Text.Trim(),
            Window = HotkeyWindowBox.Text.Trim()
        }.Normalize();

        var onboarding = new OnboardingWindow(UiLanguage, PrintScreenToggle.IsChecked == true, currentHotkeys)
        {
            Owner = this
        };
        if (onboarding.ShowDialog() != true) return;

        UiLanguage = onboarding.SelectedLanguage;
        Localizer.Instance.SetLanguagePreference(UiLanguage);
        LangSystem.IsChecked = UiLanguage == Localizer.SystemPreference;
        LangEn.IsChecked = UiLanguage == Localizer.English;
        LangPt.IsChecked = UiLanguage == Localizer.Portuguese;
        PrintScreenToggle.IsChecked = onboarding.UsePrintScreen;
        ShowOnboardingRequested = false;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        DelaySeconds = Delay1.IsChecked == true ? 1
            : Delay2.IsChecked == true ? 2
            : Delay3.IsChecked == true ? 3
            : Delay5.IsChecked == true ? 5
            : Delay10.IsChecked == true ? 10 : 0;
        DelayMilliseconds = 0; // preset buttons select whole seconds
        string template = TemplateBox.Text.Trim();
        FilenameTemplate = string.IsNullOrWhiteSpace(template) ? "PrintSync_{yyyy-MM-dd_HH-mm-ss}" : template;
        UsePrintScreenKey = PrintScreenToggle.IsChecked == true;
        PrintScreenAction = PrintScreenFullscreen.IsChecked == true
            ? AppSettings.PrintScreenFullscreen
            : PrintScreenWindow.IsChecked == true
                ? AppSettings.PrintScreenWindow
                : AppSettings.PrintScreenRegion;

        ExportFormat = FormatJpeg.IsChecked == true
            ? AppSettings.ExportJpeg
            : FormatWebp.IsChecked == true
                ? AppSettings.ExportWebp
                : AppSettings.ExportPng;

        UploadType = UploadWebhook.IsChecked == true
            ? AppSettings.UploadWebhook
            : UploadS3.IsChecked == true
                ? AppSettings.UploadS3
                : AppSettings.UploadHttp;

        UiLanguage = LangEn.IsChecked == true ? Localizer.English
            : LangPt.IsChecked == true ? Localizer.Portuguese
            : Localizer.SystemPreference;

        int history = MaxHistory;
        string rawHistory = MaxHistoryBox.Text.Trim();
        if (rawHistory.StartsWith("ComboBoxItem", StringComparison.Ordinal)) rawHistory = MaxHistory.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (int.TryParse(rawHistory, out int parsed) && parsed is >= 10 and <= 1000) history = parsed;
        MaxHistory = history;
        GifDurationSeconds = Gif3.IsChecked == true ? 3 : Gif8.IsChecked == true ? 8 : 5;
        Recipes = CaptureRecipe.NormalizeList(_recipes);
        RunAtStartup = StartupToggle.IsChecked == true;
        Hotkeys = new HotkeySettings
        {
            Region = HotkeyRegionBox.Text.Trim(),
            Fullscreen = HotkeyFullscreenBox.Text.Trim(),
            Window = HotkeyWindowBox.Text.Trim(),
            Additional = new Dictionary<string, string>
            {
                [HotkeySettings.ActionLastRegion] = HotkeyLastRegionBox.Text.Trim(),
                [HotkeySettings.ActionActiveWindow] = HotkeyActiveWindowBox.Text.Trim(),
                [HotkeySettings.ActionClipboardImage] = HotkeyClipboardBox.Text.Trim()
            }
        }.Normalize();

        SelectionImmediateOnMouseUp = SelectionImmediateToggle.IsChecked == true;
        CaptureMousepointer = CaptureCursorToggle.IsChecked == true;
        ShowWindowThumbnails = ShowThumbnailsToggle.IsChecked == true;
        ScreenCaptureMode = ScreenModeFixed.IsChecked == true ? "fixed" : "auto";
        FixedMonitorIndex = FixedMonitorBox.SelectedIndex >= 0 ? FixedMonitorBox.SelectedIndex : 0;
        WindowCaptureMode = WindowModeBox.SelectedIndex switch { 1 => "screen", 2 => "printwindow", _ => "auto" };
        WindowTransparentCorners = WindowTransparentCornersToggle.IsChecked == true;
        WindowCornerRadiusPx = ParseIntClamped(CornerRadiusBox.Text, WindowCornerRadiusPx, 0, 200);
        WindowCropLeft = ParseIntClamped(WinCropLeftBox.Text, WindowCropLeft, 0, 500);
        WindowCropTop = ParseIntClamped(WinCropTopBox.Text, WindowCropTop, 0, 500);
        WindowCropRight = ParseIntClamped(WinCropRightBox.Text, WindowCropRight, 0, 500);
        WindowCropBottom = ParseIntClamped(WinCropBottomBox.Text, WindowCropBottom, 0, 500);
        WindowRules = PrintSync.Services.Capture.WindowCaptureRules.NormalizeList(_windowRules);

        DialogResult = true;
    }

    private static int ParseIntClamped(string text, int fallback, int min, int max) =>
        int.TryParse(text.Trim(), out int value) ? Math.Clamp(value, min, max) : Math.Clamp(fallback, min, max);

    private void RefreshWindowRulesList()
    {
        if (WindowRulesList is null) return;
        WindowRulesList.Items.Clear();
        foreach (var rule in _windowRules)
            WindowRulesList.Items.Add($"{rule.ProcessName}  →  {rule.ModeOverride}");
    }

    private void AddWindowRule_Click(object sender, RoutedEventArgs e)
    {
        string name = PrintSync.Services.Capture.WindowCaptureRules.StripExeExtension(RuleProcessBox.Text);
        if (name.Length == 0) return;

        string mode = RuleModeBox.SelectedItem is ComboBoxItem { Tag: string tag }
            ? PrintSync.Services.Capture.WindowCaptureRules.NormalizeModeOverride(tag)
            : PrintSync.Services.Capture.WindowCaptureRules.ModeAuto;

        var candidate = new WindowCaptureRule { ProcessName = name, ModeOverride = mode };
        _windowRules.RemoveAll(r => r.ProcessName.Equals(candidate.ProcessName, StringComparison.OrdinalIgnoreCase));
        if (_windowRules.Count >= 64) _windowRules.RemoveAt(0);
        _windowRules.Add(candidate);
        RuleProcessBox.Text = "";
        RefreshWindowRulesList();
    }

    private void RemoveWindowRule_Click(object sender, RoutedEventArgs e)
    {
        int idx = WindowRulesList.SelectedIndex;
        if (idx >= 0 && idx < _windowRules.Count)
        {
            _windowRules.RemoveAt(idx);
            RefreshWindowRulesList();
        }
    }

    /// <summary>Copies the edited values into the live settings object (secrets are re-protected with DPAPI).</summary>
    public void ApplyTo(AppSettings settings)
    {
        settings.DelaySeconds = DelaySeconds;
        settings.DelayMilliseconds = DelayMilliseconds;
        settings.FilenameTemplate = FilenameTemplate;
        settings.UsePrintScreenKey = UsePrintScreenKey;
        settings.PrintScreenAction = PrintScreenAction;
        settings.ExportFormat = ExportFormat;
        settings.UploadType = UploadType;
        settings.Language = UiLanguage;
        settings.Hotkeys = Hotkeys.Normalize();
        settings.MaxHistory = MaxHistory;
        settings.GifDurationSeconds = GifDurationSeconds;
        settings.Recipes = Recipes.Select(r => r.Clone()).ToList();
        settings.SelectionImmediateOnMouseUp = SelectionImmediateOnMouseUp;
        settings.ScreenCaptureMode = AppSettings.NormalizeScreenCaptureMode(ScreenCaptureMode);
        settings.FixedMonitorIndex = Math.Max(0, FixedMonitorIndex);
        settings.CaptureMousepointer = CaptureMousepointer;
        settings.WindowCaptureMode = AppSettings.NormalizeWindowCaptureMode(WindowCaptureMode);
        settings.WindowTransparentCorners = WindowTransparentCorners;
        settings.WindowCornerRadiusPx = Math.Clamp(WindowCornerRadiusPx, 0, 200);
        settings.WindowCropLeft = Math.Clamp(WindowCropLeft, 0, 500);
        settings.WindowCropTop = Math.Clamp(WindowCropTop, 0, 500);
        settings.WindowCropRight = Math.Clamp(WindowCropRight, 0, 500);
        settings.WindowCropBottom = Math.Clamp(WindowCropBottom, 0, 500);
        settings.WindowCaptureRules = PrintSync.Services.Capture.WindowCaptureRules.NormalizeList(WindowRules);

        settings.HttpUploadUrl = HttpUrlBox.Text.Trim();
        settings.HttpFieldName = string.IsNullOrWhiteSpace(HttpFieldBox.Text) ? "file" : HttpFieldBox.Text.Trim();
        settings.HttpTokenProtected = HttpTokenBox.Password.Length == 0
            ? ""
            : SecretProtector.Protect(HttpTokenBox.Password);

        settings.WebhookUrl = WebhookUrlBox.Text.Trim();
        settings.WebhookTokenProtected = WebhookTokenBox.Password.Length == 0
            ? ""
            : SecretProtector.Protect(WebhookTokenBox.Password);

        settings.S3Endpoint = string.IsNullOrWhiteSpace(S3EndpointBox.Text) ? "https://s3.amazonaws.com" : S3EndpointBox.Text.Trim();
        settings.S3Region = string.IsNullOrWhiteSpace(S3RegionBox.Text) ? "us-east-1" : S3RegionBox.Text.Trim();
        settings.S3Bucket = S3BucketBox.Text.Trim();
        settings.S3AccessKey = S3AccessBox.Text.Trim();
        settings.S3SecretKeyProtected = S3SecretBox.Password.Length == 0
            ? ""
            : SecretProtector.Protect(S3SecretBox.Password);
        settings.S3KeyPrefix = S3PrefixBox.Text.Trim();
        settings.S3PublicBaseUrl = S3PublicUrlBox.Text.Trim();

        if (RunAtStartup.HasValue)
        {
            try { _startup.SetEnabled(RunAtStartup.Value); }
            catch { /* Best-effort: registry may be locked by policy. */ }
        }
    }

    private void RefreshRecipesList()
    {
        if (RecipesList is null) return;
        var loc = Localizer.Instance;
        RecipesList.Items.Clear();
        foreach (var r in _recipes)
        {
            string mode = r.Mode == CaptureRecipe.ModeFullscreen ? loc.Get("Action_Fullscreen")
                : r.Mode == CaptureRecipe.ModeWindow ? loc.Get("Action_Window") : loc.Get("Action_Region");
            string post = r.PostAction == CaptureRecipe.PostCopy ? loc.Get("Post_Copy")
                : r.PostAction == CaptureRecipe.PostEdit ? loc.Get("Post_Edit") : loc.Get("Post_Preview");
            RecipesList.Items.Add(r.Describe(mode, post));
        }
    }

    private void AddRecipe_Click(object sender, RoutedEventArgs e)
    {
        var candidate = CaptureRecipe.Sanitize(new CaptureRecipe
        {
            Name = string.IsNullOrWhiteSpace(RecipeNameBox.Text) ? $"Recipe {_recipes.Count + 1}" : RecipeNameBox.Text,
            Mode = RModeFull.IsChecked == true ? CaptureRecipe.ModeFullscreen
                : RModeWindow.IsChecked == true ? CaptureRecipe.ModeWindow : CaptureRecipe.ModeRegion,
            DelaySeconds = Delay2.IsChecked == true ? 2 : Delay5.IsChecked == true ? 5 : Delay10.IsChecked == true ? 10 : 0,
            PostAction = PostCopy.IsChecked == true ? CaptureRecipe.PostCopy
                : PostEdit.IsChecked == true ? CaptureRecipe.PostEdit : CaptureRecipe.PostPreview
        });
        if (candidate is null) return;
        _recipes.RemoveAll(r => r.Name.Equals(candidate.Name, StringComparison.OrdinalIgnoreCase));
        if (_recipes.Count >= 20) _recipes.RemoveAt(0);
        _recipes.Add(candidate);
        RecipeNameBox.Text = "";
        RefreshRecipesList();
    }

    private void RemoveRecipe_Click(object sender, RoutedEventArgs e)
    {
        int index = RecipesList.SelectedIndex;
        if (index >= 0 && index < _recipes.Count)
        {
            _recipes.RemoveAt(index);
            RefreshRecipesList();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
