using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PrintSync.Services;
using PrintSync.Services.Export;
using PrintSync.Services.Localization;

namespace PrintSync.Views;

/// <summary>Modal settings dialog: language, capture, filename, library, export format, upload and Print Screen takeover.</summary>
public partial class SettingsWindow : Window
{
    public int DelaySeconds { get; private set; }
    public string FilenameTemplate { get; private set; } = "";
    public bool UsePrintScreenKey { get; private set; }
    public string PrintScreenAction { get; private set; } = AppSettings.PrintScreenRegion;
    public string ExportFormat { get; private set; } = AppSettings.ExportPng;
    public string UploadType { get; private set; } = AppSettings.UploadHttp;
    public string UiLanguage { get; private set; } = Localizer.SystemPreference;
    public int MaxHistory { get; private set; } = 100;
    public bool ShowOnboardingRequested { get; private set; }

    private readonly string _httpTokenProtected;
    private readonly string _webhookTokenProtected;
    private readonly string _s3SecretProtected;

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        DelaySeconds = settings.DelaySeconds;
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

        (UiLanguage switch
        {
            Localizer.English => LangEn,
            Localizer.Portuguese => LangPt,
            _ => LangSystem
        }).IsChecked = true;

        MaxHistoryBox.Text = settings.MaxHistory.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var target = settings.DelaySeconds switch
        {
            2 => Delay2,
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

        // Live preview of language choice while editing settings.
        LangSystem.Checked += (_, _) => PreviewLanguage(Localizer.SystemPreference);
        LangEn.Checked += (_, _) => PreviewLanguage(Localizer.English);
        LangPt.Checked += (_, _) => PreviewLanguage(Localizer.Portuguese);

        UpdatePrintScreenUi();
        UpdateUploadPanels();

        Closed += (_, _) => Localizer.Instance.SetLanguagePreference(_originalLanguage);
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        };
        Loaded += (_, _) =>
        {
            TemplateBox.Focus();
            TemplateBox.CaretIndex = TemplateBox.Text.Length;
        };
    }

    private string _originalLanguage { get; }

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
        ShowOnboardingRequested = true;
        DialogResult = true;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        DelaySeconds = Delay2.IsChecked == true ? 2 : Delay5.IsChecked == true ? 5 : Delay10.IsChecked == true ? 10 : 0;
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

        DialogResult = true;
    }

    /// <summary>Copies the edited values into the live settings object (secrets are re-protected with DPAPI).</summary>
    public void ApplyTo(AppSettings settings)
    {
        settings.DelaySeconds = DelaySeconds;
        settings.FilenameTemplate = FilenameTemplate;
        settings.UsePrintScreenKey = UsePrintScreenKey;
        settings.PrintScreenAction = PrintScreenAction;
        settings.ExportFormat = ExportFormat;
        settings.UploadType = UploadType;
        settings.Language = UiLanguage;
        settings.MaxHistory = MaxHistory;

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
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
