using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Config;
using PrintSync.Services.Diagnostics;
using PrintSync.Services.Destinations;
using PrintSync.Services.Export;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Theme;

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
    private readonly List<string> _autoPostDests = [];
    private readonly List<TitleFixRule> _titleFixRules = [];
    private int? _settingsTabBeforeSearch;
    private bool _closed;
    private bool _profileBusy;
    private readonly StartupService _startup = new();

    private readonly string _httpTokenProtected;
    private readonly string _webhookTokenProtected;
    private readonly string _s3SecretProtected;

    /// <summary>Optional callback wired by MainWindow: queues OCR for Library captures without text and returns how many were queued.</summary>
    public Func<int>? RequestOcrBackfill { get; set; }

    /// <summary>Shows the recent-upload-links menu anchored at a control (wired by the main window).</summary>
    public Action<FrameworkElement>? ShowUploadsHistory { get; set; }

    /// <summary>Set when the user asks to open the full Recipes manager from the Recipes tab.</summary>
    public bool OpenRecipesManagerRequested { get; private set; }

    /// <summary>Set when a profile was imported and the dialog should close without applying stale controls.</summary>
    public bool ProfileImported { get; private set; }

    private void ManageRecipes_Click(object sender, RoutedEventArgs e)
    {
        OpenRecipesManagerRequested = true;
        DialogResult = false;
    }

    private void OcrBackfill_Click(object sender, RoutedEventArgs e)
    {
        int queued = RequestOcrBackfill?.Invoke() ?? 0;
        OcrBackfillStatusText.Text = Localizer.Instance.Format("Settings_OcrBackfillQueued", queued);
    }

    private void PrivacyAddDefaults_Click(object sender, RoutedEventArgs e)
    {
        var current = AppSettings.NormalizePrivacyExcludedProcesses(
            PrivacyExcludedBox.Text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries),
            useDefaultsWhenNull: false);
        var merged = AppSettings.NormalizePrivacyExcludedProcesses(
            current.Concat(AppSettings.DefaultPrivacyExcludedProcesses()),
            useDefaultsWhenNull: false);
        PrivacyExcludedBox.Text = string.Join(", ", merged);
    }

    private async void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_profileBusy) return;
        var dialog = new SaveFileDialog
        {
            Filter = "PrintSync profile (*.json)|*.json",
            FileName = ProfileService.ProfileFileName,
            Title = Localizer.Instance.Get("Settings_ExportProfile")
        };
        if (dialog.ShowDialog(this) != true) return;
        _profileBusy = true;
        try
        {
            string path = dialog.FileName;
            AppSettings snapshot = await Task.Run(() => AppSettings.Load());
            if (_closed) return;
            ApplyTo(snapshot);
            await Task.Run(() => ProfileService.Export(snapshot, path));
            if (_closed) return;
            MessageBox.Show(this, Localizer.Instance.Get("Settings_ExportProfileDone"),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppLog.Error("Profile export failed", ex);
            if (_closed) return;
            MessageBox.Show(this, Localizer.Instance.Format("Settings_ExportProfileError", ex.Message),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _profileBusy = false;
        }
    }

    private async void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_profileBusy) return;
        var dialog = new OpenFileDialog
        {
            Filter = "PrintSync profile (*.json)|*.json",
            Title = Localizer.Instance.Get("Settings_ImportProfile")
        };
        if (dialog.ShowDialog(this) != true) return;
        _profileBusy = true;
        try
        {
            string path = dialog.FileName;
            AppSettings imported = await Task.Run(() => ProfileService.ParseImport(path));
            ProfileImportPreview preview = ProfileService.Describe(imported);
            if (_closed) return;
            MessageBoxResult answer = MessageBox.Show(this,
                Localizer.Instance.Format("Settings_ImportProfileConfirm",
                    preview.HotkeyCount, preview.RecipeCount, preview.ExternalCommandCount, preview.ReplacementCount),
                "PrintSync", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;

            await Task.Run(() =>
            {
                ProfileService.CreateBackup(AppSettings.SettingsPath);
                imported.Save();
            });
            ProfileImported = true;
            if (_closed) return;
            DialogResult = false;
        }
        catch (Exception ex)
        {
            AppLog.Error("Profile import failed", ex);
            if (_closed) return;
            MessageBox.Show(this, Localizer.Instance.Format("Settings_ImportProfileError", ex.Message),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _profileBusy = false;
        }
    }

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

        SelectDelay(settings.EffectiveDelayMilliseconds);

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
            AppSettings.ExportBmp => FormatBmp,
            AppSettings.ExportTiff => FormatTiff,
            _ => FormatPng
        }).IsChecked = true;
        PrintPromptOptionsToggle.IsChecked = settings.PrintPromptOptions;
        JpegQualityBox.Text = settings.JpegQuality.ToString(System.Globalization.CultureInfo.InvariantCulture);
        WebpQualityBox.Text = settings.WebpQuality.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PngCompressionBox.Text = settings.PngCompression.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PromptQualityToggle.IsChecked = settings.PromptQualityOnSave;
        ReduceColorsToggle.IsChecked = settings.ReduceColorsTo256;
        AutoReduceColorsToggle.IsChecked = settings.AutoReduceColors;
        OptimizePngCommandBox.Text = settings.OptimizePngCommand;
        OptimizePngArgsBox.Text = settings.OptimizePngCommandArguments;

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
        StartupToggle.IsChecked = settings.RunAtStartup;

        // Live preview of language and theme choice while editing settings.
        LangSystem.Checked += (_, _) => PreviewLanguage(Localizer.SystemPreference);
        LangEn.Checked += (_, _) => PreviewLanguage(Localizer.English);
        LangPt.Checked += (_, _) => PreviewLanguage(Localizer.Portuguese);

        string originalTheme = ThemeService.NormalizeTheme(settings.UiTheme);
        (originalTheme switch
        {
            ThemeService.System => ThemeSystem,
            ThemeService.Light => ThemeLight,
            _ => ThemeDark
        }).IsChecked = true;
        ThemeSystem.Checked += (_, _) => ThemeService.Apply(ThemeService.System);
        ThemeDark.Checked += (_, _) => ThemeService.Apply(ThemeService.Dark);
        ThemeLight.Checked += (_, _) => ThemeService.Apply(ThemeService.Light);
        Closed += (_, _) => ThemeService.Apply(originalTheme);

        LoadM12Fields(settings);
        TemplateBox.TextChanged += (_, _) => UpdateTitlePreview();
        CleanWindowTitlesToggle.Checked += (_, _) => UpdateTitlePreview();
        CleanWindowTitlesToggle.Unchecked += (_, _) => UpdateTitlePreview();
        Closed += (_, _) => _closed = true;
        ComputeLibraryUsage();

        UpdatePrintScreenUi();
        UpdateUploadPanels();
        UpdateScreenModeUi();
        UpdatePostCaptureModeUi();
        HotkeyRegionBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyFullscreenBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyWindowBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyLastRegionBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyActiveWindowBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        HotkeyClipboardBox.TextChanged += (_, _) => UpdateHotkeyWarning();
        UpdateHotkeyWarning();

        Closed += (_, _) => Localizer.Instance.SetLanguagePreference(_originalLanguage);
    }

    private void SettingsWindow_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
            Matrix toDip = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            System.Drawing.Rectangle workAreaPixels = screen.WorkingArea;
            Point topLeft = toDip.Transform(new Point(workAreaPixels.Left, workAreaPixels.Top));
            Point bottomRight = toDip.Transform(new Point(workAreaPixels.Right, workAreaPixels.Bottom));
            double maxWidth = Math.Max(360, bottomRight.X - topLeft.X - 24);
            double maxHeight = Math.Max(420, bottomRight.Y - topLeft.Y - 32);

            MinWidth = Math.Min(MinWidth, maxWidth);
            MinHeight = Math.Min(MinHeight, maxHeight);
            Width = Math.Min(Width, maxWidth);
            Height = Math.Min(Height, maxHeight);

            if (Owner is Window owner)
            {
                Left = Math.Clamp(owner.Left + (owner.ActualWidth - Width) / 2, topLeft.X, bottomRight.X - Width);
                Top = Math.Clamp(owner.Top + (owner.ActualHeight - Height) / 2, topLeft.Y, bottomRight.Y - Height);
            }
        }
        catch
        {
            // Keep the XAML size if current-monitor work-area information is unavailable.
        }
    }

    private string _originalLanguage { get; }

    private void PreviewToast_Click(object sender, RoutedEventArgs e)
    {
        var preview = new AppSettings
        {
            ShowToastNotifications = true,
            NotificationTimeoutSeconds = ParseIntClamped(NotificationTimeoutBox.Text, 6, 2, 60),
            NotificationClickAction = "none"
        };
        ToastManager.Show(preview, Localizer.Instance.Get("Settings_ToastSample"), Icon as System.Windows.Media.Imaging.BitmapSource,
            filePath: null, url: null, openInEditor: null);
    }

    private void SettingsSearchBox_TextChanged(object sender, TextChangedEventArgs e) => FilterSettings();

    private void FilterSettings()
    {
        if (SettingsSearchBox is null || SettingsTabs is null) return;
        string query = LibraryFilter.FoldAccents(SettingsSearchBox.Text.Trim());
        if (SettingsSearchPlaceholder is not null)
            SettingsSearchPlaceholder.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SettingsSearchClearButton is not null)
            SettingsSearchClearButton.Visibility = query.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        List<TabItem> tabs = SettingsTabs.Items.OfType<TabItem>().ToList();
        if (query.Length > 0) _settingsTabBeforeSearch ??= SettingsTabs.SelectedIndex;

        // Only filter whole groups. Keep each matching control with its label, hint and related options.
        var matches = new List<TabItem>();
        foreach (TabItem tab in tabs)
        {
            bool showPage = query.Length == 0 || MatchesLabel(tab.Header as string, query);
            bool hasMatch = showPage;
            if (tab.Content is ScrollViewer { Content: StackPanel page } scroll)
            {
                foreach (Border group in page.Children.OfType<Border>())
                {
                    bool show = showPage || ContainsSearchText(group, query);
                    group.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    hasMatch |= show;
                }
                scroll.ScrollToTop();
            }
            if (hasMatch) matches.Add(tab);
            tab.Visibility = hasMatch ? Visibility.Visible : Visibility.Collapsed;
        }

        if (query.Length == 0)
        {
            if (SettingsSearchStatus is not null) SettingsSearchStatus.Visibility = Visibility.Collapsed;
            if (_settingsTabBeforeSearch is int previous && previous >= 0 && previous < tabs.Count)
                SettingsTabs.SelectedItem = tabs[previous];
            else if (SettingsTabs.SelectedIndex < 0 && tabs.Count > 0)
                SettingsTabs.SelectedIndex = 0;
            _settingsTabBeforeSearch = null;
            return;
        }

        if (SettingsSearchStatus is not null)
        {
            SettingsSearchStatus.Text = matches.Count == 0
                ? Localizer.Instance.Get("Settings_SearchNoResults")
                : matches.Count == 1 ? Localizer.Instance.Get("Settings_OneResult")
                : Localizer.Instance.Format("Settings_SearchResultsFmt", matches.Count);
            SettingsSearchStatus.Visibility = matches.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        if (matches.Count == 0)
        {
            SettingsTabs.SelectedIndex = -1;
        }
        else if (SettingsTabs.SelectedItem is not TabItem selected || !matches.Contains(selected))
        {
            SettingsTabs.SelectedItem = matches[0];
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SettingsSearchBox.Text = "";
        SettingsSearchBox.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is Controls.HotkeyCaptureBox or ComboBoxItem or ComboBox { IsDropDownOpen: true }) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (SettingsSearchBox.Text.Length > 0) ClearSearch_Click(sender, e);
        else Cancel_Click(sender, e);
    }

    private static bool MatchesLabel(string? text, string query) =>
        !string.IsNullOrEmpty(text) && LibraryFilter.FoldAccents(text).Contains(query, StringComparison.OrdinalIgnoreCase);

    private static bool ContainsSearchText(object? node, string query)
    {
        if (node is TextBlock textBlock) return MatchesLabel(textBlock.Text, query);
        if (node is ContentControl { Content: string label }) return MatchesLabel(label, query);
        if (node is TextBox or PasswordBox or ListBox) return false;
        if (node is not DependencyObject dependencyObject) return false;

        foreach (object child in LogicalTreeHelper.GetChildren(dependencyObject))
            if (ContainsSearchText(child, query)) return true;
        return false;
    }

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

    private void ViewLogs_Click(object sender, RoutedEventArgs e)
    {
        var viewer = new LogViewerWindow();
        if (IsVisible) viewer.Owner = this;
        viewer.Show();
    }

    private void UploadsHistory_Click(object sender, RoutedEventArgs e) =>
        ShowUploadsHistory?.Invoke(UploadsHistoryButton);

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
        RefreshM12LocalizedLabels();
        RefreshWindowRulesList();
        UpdatePrintScreenUi();
        if (SettingsSearchBox.Text.Length > 0)
            Dispatcher.InvokeAsync(FilterSettings, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void SelectTab(int index)
    {
        if (SettingsSearchBox is { Text.Length: > 0 }) SettingsSearchBox.Text = "";
        if (index >= 0 && index < SettingsTabs.Items.Count) SettingsTabs.SelectedIndex = index;
    }

    private void PrintScreenToggle_Changed(object sender, RoutedEventArgs e) => UpdatePrintScreenUi();

    private void ScreenMode_Checked(object sender, RoutedEventArgs e) => UpdateScreenModeUi();

    private void UpdateScreenModeUi()
    {
        if (FixedMonitorBox is null || ScreenModeFixed is null) return;
        FixedMonitorBox.IsEnabled = ScreenModeFixed.IsChecked == true;
    }

    private void PostCaptureModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdatePostCaptureModeUi();

    private void UpdatePostCaptureModeUi()
    {
        if (AutoDestPanel is null || PostCaptureModeBox is null) return;
        AutoDestPanel.IsEnabled = string.Equals(GetComboTag(PostCaptureModeBox), AppSettings.PostModeAuto, StringComparison.OrdinalIgnoreCase);
    }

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

    private void SelectDelay(int milliseconds)
    {
        RadioButton target = milliseconds switch
        {
            0 => Delay0,
            1000 => Delay1,
            2000 => Delay2,
            3000 => Delay3,
            5000 => Delay5,
            10000 => Delay10,
            _ => DelayCustom
        };
        DelayCustom.Visibility = target == DelayCustom ? Visibility.Visible : Visibility.Collapsed;
        DelayCustom.Content = $"{milliseconds} ms";
        DelayCustom.Tag = milliseconds;
        target.IsChecked = true;
    }

    private int SelectedDelayMilliseconds => DelayCustom.IsChecked == true && DelayCustom.Tag is int custom ? custom
        : Delay1.IsChecked == true ? 1000
        : Delay2.IsChecked == true ? 2000
        : Delay3.IsChecked == true ? 3000
        : Delay5.IsChecked == true ? 5000
        : Delay10.IsChecked == true ? 10000 : 0;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        DelaySeconds = SelectedDelayMilliseconds / 1000;
        DelayMilliseconds = DelayCustom.IsChecked == true ? SelectedDelayMilliseconds : 0;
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
                : FormatBmp.IsChecked == true
                    ? AppSettings.ExportBmp
                    : FormatTiff.IsChecked == true
                        ? AppSettings.ExportTiff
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
        int selected = WindowRulesList.SelectedIndex;
        WindowRulesList.Items.Clear();
        var loc = Localizer.Instance;
        foreach (var rule in _windowRules)
        {
            string mode = PrintSync.Services.Capture.WindowCaptureRules.NormalizeModeOverride(rule.ModeOverride) switch
            {
                PrintSync.Services.Capture.WindowCaptureRules.ModeScreen => loc.Get("Settings_RuleModeScreen"),
                PrintSync.Services.Capture.WindowCaptureRules.ModePrintWindow => "PrintWindow",
                _ => loc.Get("Rule_ModeFollow")
            };
            WindowRulesList.Items.Add($"{rule.ProcessName}   →   {mode}");
        }
        if (selected >= 0 && selected < WindowRulesList.Items.Count) WindowRulesList.SelectedIndex = selected;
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
        settings.UiTheme = ThemeLight.IsChecked == true ? ThemeService.Light
            : ThemeSystem.IsChecked == true ? ThemeService.System : ThemeService.Dark;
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
        ApplyM12ControlsTo(settings);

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

        settings.RunAtStartup = RunAtStartup ?? (StartupToggle.IsChecked == true);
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
            string post = RecipePostLabel(r.PostAction);
            RecipesList.Items.Add(r.Describe(mode, post));
        }
    }

    private static string RecipePostLabel(string action) => action switch
    {
        CaptureRecipe.PostCopy => Localizer.Instance.Get("Post_Copy"),
        CaptureRecipe.PostEdit => Localizer.Instance.Get("Post_Edit"),
        CaptureRecipe.PostPicker => Localizer.Instance.Get("PostMode_Picker"),
        CaptureRecipe.PostSaveDirect => Localizer.Instance.Get("Dest_SaveDirect"),
        CaptureRecipe.PostUpload => Localizer.Instance.Get("Dest_Upload"),
        _ => Localizer.Instance.Get("Post_Preview")
    };

    private void AddRecipe_Click(object sender, RoutedEventArgs e)
    {
        var candidate = CaptureRecipe.Sanitize(new CaptureRecipe
        {
            Name = string.IsNullOrWhiteSpace(RecipeNameBox.Text) ? $"Recipe {_recipes.Count + 1}" : RecipeNameBox.Text,
            Mode = RModeFull.IsChecked == true ? CaptureRecipe.ModeFullscreen
                : RModeWindow.IsChecked == true ? CaptureRecipe.ModeWindow : CaptureRecipe.ModeRegion,
            DelaySeconds = SelectedDelayMilliseconds / 1000,
            PostAction = PostCopy.IsChecked == true ? CaptureRecipe.PostCopy
                : PostEdit.IsChecked == true ? CaptureRecipe.PostEdit
                : PostPicker.IsChecked == true ? CaptureRecipe.PostPicker
                : PostSaveDirect.IsChecked == true ? CaptureRecipe.PostSaveDirect
                : PostUpload.IsChecked == true ? CaptureRecipe.PostUpload
                : CaptureRecipe.PostPreview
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

    // ----- M12 helpers: post-capture tab, rules, tray actions and Greenshot import -----

    private void LoadM12Fields(AppSettings s)
    {
        var loc = Localizer.Instance;
        PostCaptureModeBox.SelectedIndex = AppSettings.NormalizePostCaptureMode(s.PostCaptureMode) switch
        {
            AppSettings.PostModePicker => 1,
            AppSettings.PostModeAuto => 2,
            _ => 0
        };

        FilePolicyBox.SelectedIndex = s.OutputFileIfExists switch
        {
            AppSettings.FilePolicyOverwrite => 1,
            AppSettings.FilePolicyAsk => 2,
            _ => 0
        };

        _autoPostDests.Clear();
        _autoPostDests.AddRange(AppSettings.NormalizeAutoPostDestinations(s.AutoPostDestinations));
        LoadExternalCommandsTab(s);
        RefreshAutoPostList();

        SaveToLibraryToggle.IsChecked = s.SaveToLibrary;
        SaveEditableProjectsToggle.IsChecked = s.SaveEditableProjectsInLibrary;
        AutoOcrIndexToggle.IsChecked = s.AutoOcrIndexing;
        ExcludeSensitiveOcrToggle.IsChecked = s.ExcludeSensitiveFromOcr;
        AutoCopyOcrToggle.IsChecked = s.AutoCopyOcrText;
        PrivacyExcludedBox.Text = string.Join(", ", s.PrivacyExcludedProcesses);
        McpEnabledToggle.IsChecked = s.McpEnabled;
        McpAllowInteractiveRecipesToggle.IsChecked = s.McpAllowInteractiveRecipes;
        NotifyOnMcpCaptureToggle.IsChecked = s.NotifyOnMcpCapture;
        SelectComboByTag(TextModePostActionBox, AppSettings.NormalizeTextModePostAction(s.TextModePostAction));
        SelectComboByTag(RdpModeBox, PrintSync.Services.Performance.PerformanceTuning.NormalizeRdpMode(s.OptimizeForRdp));
        MinimizeWorkingSetToggle.IsChecked = s.MinimizeWorkingSetSize;
        PrewarmOcrToggle.IsChecked = s.PrewarmOcr;
        HideTrayIconToggle.IsChecked = s.HideTrayIcon;
        DisableSettingsToggle.IsChecked = s.DisableSettings;
        CaptureWaitToggle.IsChecked = s.CaptureWaitEnabled;
        CaptureWaitTimeoutBox.Text = s.CaptureWaitTimeoutMs.ToString(System.Globalization.CultureInfo.InvariantCulture);
        CaptureWaitStableBox.Text = s.CaptureWaitStableMs.ToString(System.Globalization.CultureInfo.InvariantCulture);
        UiSnappingToggle.IsChecked = s.UiSnappingEnabled;
        UiExcludedProcessesBox.Text = string.Join(", ", s.UiAutomationExcludedProcesses);
        ScanQrToggle.IsChecked = s.ScanQrOnCapture;
        SelectComboByTag(ScanQrFormatsBox, AppSettings.NormalizeScanQrFormats(s.ScanQrFormats));
        VideoFpsBox.Text = s.VideoFps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        VideoBitrateBox.Text = s.VideoBitrateMbps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        VideoCursorToggle.IsChecked = s.VideoIncludeCursor;
        VideoSystemAudioToggle.IsChecked = s.VideoCaptureSystemAudio;
        VideoMicToggle.IsChecked = s.VideoCaptureMic;

        PluginsList.ItemsSource = DestinationRegistry.Modules.Select(m => new PluginRow
        {
            PluginId = m.PluginId,
            DisplayName = Localizer.Instance.Get(m.DisplayNameKey),
            Enabled = DestinationRegistry.IsModuleEnabled(s, m.PluginId)
        }).ToList();
        ExcludedDestinationsBox.Text = string.Join(", ", s.ExcludedDestinations);
        MaxUploadHistoryBox.Text = s.MaxUploadHistory.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ImgurClientIdBox.Text = s.ImgurClientId;
        ImgurAnonymousToggle.IsChecked = s.ImgurAnonymousAccess;
        ImgurPageLinkToggle.IsChecked = s.ImgurUsePageLink;
        ImgurCopyToggle.IsChecked = s.ImgurCopyLinkToClipboard;
        ImgurTitleToggle.IsChecked = s.ImgurAddTitle;
        ImgurFilenameToggle.IsChecked = s.ImgurAddFilename;
        ImgurReduceColorsToggle.IsChecked = s.ImgurReduceColors;
        SelectComboByTag(ImgurFormatBox, AppSettings.NormalizeImgurUploadFormat(s.ImgurUploadFormat));
        ImgurQualityBox.Text = s.ImgurUploadJpegQuality.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ImgurApiUrlBox.Text = s.ImgurApiBaseUrl;
        SelectComboByTag(OfficeTargetBox, AppSettings.NormalizeOfficeTargetDocument(s.OfficeTargetDocument));
        SelectComboByTag(OfficeEmailFormatBox, AppSettings.NormalizeOfficeEmailFormat(s.OfficeOutlookEmailFormat));
        SelectComboByTag(OfficeSlideLayoutBox, PrintSync.Services.Integrations.Office.OfficeExportService.SlideLayouts.ContainsKey(s.OfficePowerpointSlideLayout)
            ? s.OfficePowerpointSlideLayout : "ppLayoutPictureWithCaption");
        OfficeSubjectBox.Text = s.OfficeEmailSubjectPattern;
        OfficeToBox.Text = s.OfficeEmailTo;
        OfficeCcBox.Text = s.OfficeEmailCc;
        OfficeBccBox.Text = s.OfficeEmailBcc;
        OfficeWordAspectToggle.IsChecked = s.OfficeWordLockAspectRatio;
        OfficePptAspectToggle.IsChecked = s.OfficePowerpointLockAspectRatio;
        OfficeMeetingsToggle.IsChecked = s.OfficeOutlookAllowExportInMeetings;
        SelectComboByTag(EmailMethodBox, AppSettings.NormalizeEmailMethod(s.EmailMethod));
        SelectComboByTag(MailFormatBox, AppSettings.NormalizeMailFormat(s.MailFormat));
        MailSubjectBox.Text = s.EmailSubjectPattern;
        MailToBox.Text = s.MailTo;
        MailCcBox.Text = s.MailCc;
        MailBccBox.Text = s.MailBcc;
        PreferOutlookToggle.IsChecked = s.PreferOutlookForEmail;
        OutputDirectoryBox.Text = s.EffectiveOutputDirectory;
        AutoSaveCapturesToggle.IsChecked = s.AutoSaveCapturesToFolder;
        CopyPathOnSaveToggle.IsChecked = s.CopyPathToClipboardOnSave;
        ClipFormatPng.IsChecked = s.ClipboardFormats.Contains("PNG");
        ClipFormatDib.IsChecked = s.ClipboardFormats.Contains("DIB");
        ClipFormatHtml.IsChecked = s.ClipboardFormats.Contains("HTML");
        ClipFormatHtmlDataUrl.IsChecked = s.ClipboardFormats.Contains("HTMLDATAURL");

        CleanWindowTitlesToggle.IsChecked = s.CleanWindowTitles;
        _titleFixRules.Clear();
        _titleFixRules.AddRange(s.TitleFixRules.Select(r => new TitleFixRule { Pattern = r.Pattern, Replacement = r.Replacement }));
        RefreshTitleFixList();

        if (string.IsNullOrWhiteSpace(TitlePreviewInputBox.Text)) TitlePreviewInputBox.Text = "Documentação API - Google Chrome";
        ShowToastToggle.IsChecked = s.ShowToastNotifications;
        NotificationTimeoutBox.Text = s.NotificationTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        NotificationClickBox.SelectedIndex = AppSettings.NormalizeNotificationClickAction(s.NotificationClickAction) switch
        {
            "open_in_editor" => 1,
            "none" => 2,
            _ => 0
        };
        PlayCameraSoundToggle.IsChecked = s.PlayCameraSound;
        NotificationSoundBox.Text = string.IsNullOrWhiteSpace(s.NotificationSoundPath) ? "default" : s.NotificationSoundPath;

        FixedSizesBox.Text = string.Join(", ", s.FixedSizes);
        RefreshM12LocalizedLabels();

        SelectComboByTag(TrayLeftActionBox, AppSettings.NormalizeTrayAction(s.TrayLeftClickAction, "show_main"));
        SelectComboByTag(TrayDoubleActionBox, AppSettings.NormalizeTrayAction(s.TrayDoubleClickAction, "none"));
        UpdateTitlePreview();
        _ = loc;
    }

    private void RefreshM12LocalizedLabels()
    {
        var loc = Localizer.Instance;
        PostItemPreview.Content = loc.Get("PostMode_Preview");
        PostItemPicker.Content = loc.Get("PostMode_Picker");
        PostItemAuto.Content = loc.Get("PostMode_Auto");
        PolicyAutoRenameItem.Content = loc.Get("FilePolicy_AutoRename");
        PolicyOverwriteItem.Content = loc.Get("FilePolicy_Overwrite");
        PolicyAskItem.Content = loc.Get("FilePolicy_Ask");

        if (AutoPostAvailableBox is not null)
        {
            int selected = AutoPostAvailableBox.SelectedIndex;
            AutoPostAvailableBox.Items.Clear();
            foreach (string id in AppSettings.KnownPostDestinationIds)
                AutoPostAvailableBox.Items.Add(new ComboBoxItem { Tag = id, Content = DestinationCatalog.LabelFor(id) });
            AppendExternalCommandComboItems();
            AutoPostAvailableBox.SelectedIndex = selected >= 0 && selected < AutoPostAvailableBox.Items.Count ? selected : 0;
        }

        PopulateTrayCombo(TrayLeftActionBox);
        PopulateTrayCombo(TrayDoubleActionBox);
        RefreshAutoPostList();
        RefreshRecipesList();
    }

    private static void PopulateTrayCombo(ComboBox box)
    {
        string? currentTag = (box.SelectedItem as ComboBoxItem)?.Tag as string;
        box.Items.Clear();
        foreach (string action in AppSettings.SupportedTrayActions)
            box.Items.Add(new ComboBoxItem { Tag = action, Content = TrayActionLabel(action) });
        if (currentTag is not null) SelectComboByTag(box, currentTag);
        else box.SelectedIndex = 0;
    }

    private static void SelectComboByTag(ComboBox box, string tag)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (box.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private static string? GetComboTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

    private static string TrayActionLabel(string action) => action switch
    {
        "context_menu" => Localizer.Instance.Get("TrayAct_ContextMenu"),
        "show_main" => Localizer.Instance.Get("TrayAct_ShowMain"),
        "capture_region" => Localizer.Instance.Get("TrayAct_CaptureRegion"),
        "capture_last_region" => Localizer.Instance.Get("TrayAct_CaptureLastRegion"),
        "capture_window_pick" => Localizer.Instance.Get("TrayAct_CaptureWindowPick"),
        "capture_fullscreen" => Localizer.Instance.Get("TrayAct_CaptureFullscreen"),
        "capture_clipboard" => Localizer.Instance.Get("TrayAct_CaptureClipboard"),
        "capture_text_mode" => Localizer.Instance.Get("TrayAct_TextMode"),
        "open_last_in_explorer" => Localizer.Instance.Get("TrayAct_OpenLastInExplorer"),
        "open_last_in_editor" => Localizer.Instance.Get("TrayAct_OpenLastInEditor"),
        "open_settings" => Localizer.Instance.Get("TrayAct_OpenSettings"),
        _ => Localizer.Instance.Get("TrayAct_None")
    };

    private static int ClampIntText(string? text, int fallback, int min, int max) =>
        int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int value)
            ? Math.Clamp(value, min, max)
            : Math.Clamp(fallback, min, max);

    private void ApplyM12ControlsTo(AppSettings s)
    {
        s.PostCaptureMode = AppSettings.NormalizePostCaptureMode(GetComboTag(PostCaptureModeBox));
        SaveExternalCommandsTab(s);
        s.AutoPostDestinations = AppSettings.NormalizeAutoPostDestinations(_autoPostDests);
        s.SaveToLibrary = SaveToLibraryToggle.IsChecked == true;
        s.SaveEditableProjectsInLibrary = SaveEditableProjectsToggle.IsChecked == true;
        s.OutputDirectory = string.IsNullOrWhiteSpace(OutputDirectoryBox.Text) ? s.EffectiveOutputDirectory : OutputDirectoryBox.Text.Trim();
        s.AutoSaveCapturesToFolder = AutoSaveCapturesToggle.IsChecked == true;
        s.TextModePostAction = AppSettings.NormalizeTextModePostAction(GetComboTag(TextModePostActionBox));
        s.OptimizeForRdp = PrintSync.Services.Performance.PerformanceTuning.NormalizeRdpMode(GetComboTag(RdpModeBox));
        s.MinimizeWorkingSetSize = MinimizeWorkingSetToggle.IsChecked == true;
        s.PrewarmOcr = PrewarmOcrToggle.IsChecked == true;
        s.HideTrayIcon = HideTrayIconToggle.IsChecked == true;
        s.DisableSettings = DisableSettingsToggle.IsChecked == true;
        s.CaptureWaitEnabled = CaptureWaitToggle.IsChecked == true;
        s.CaptureWaitTimeoutMs = ClampIntText(CaptureWaitTimeoutBox.Text, s.CaptureWaitTimeoutMs, 100, 30000);
        s.CaptureWaitStableMs = ClampIntText(CaptureWaitStableBox.Text, s.CaptureWaitStableMs, 50, 5000);
        s.UiSnappingEnabled = UiSnappingToggle.IsChecked == true;
        s.UiAutomationExcludedProcesses = AppSettings.NormalizeUiAutomationExcludedProcesses(
            UiExcludedProcessesBox.Text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries));
        s.ScanQrOnCapture = ScanQrToggle.IsChecked == true;
        s.ScanQrFormats = AppSettings.NormalizeScanQrFormats(GetComboTag(ScanQrFormatsBox));
        s.VideoFps = ClampIntText(VideoFpsBox.Text, s.VideoFps, 5, 30);
        s.VideoBitrateMbps = ClampIntText(VideoBitrateBox.Text, s.VideoBitrateMbps, 1, 20);
        s.VideoIncludeCursor = VideoCursorToggle.IsChecked == true;
        s.VideoCaptureSystemAudio = VideoSystemAudioToggle.IsChecked == true;
        s.VideoCaptureMic = VideoMicToggle.IsChecked == true;

        s.DisabledDestinationModules = AppSettings.NormalizeIdList(
            (PluginsList.ItemsSource as IEnumerable<PluginRow>)?.Where(r => !r.Enabled).Select(r => r.PluginId));
        s.ExcludedDestinations = AppSettings.NormalizeIdList(
            ExcludedDestinationsBox.Text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries));
        s.MaxUploadHistory = ClampIntText(MaxUploadHistoryBox.Text, s.MaxUploadHistory, 10, 5000);
        s.ImgurClientId = ImgurClientIdBox.Text.Trim();
        s.ImgurAnonymousAccess = ImgurAnonymousToggle.IsChecked == true;
        s.ImgurUsePageLink = ImgurPageLinkToggle.IsChecked == true;
        s.ImgurCopyLinkToClipboard = ImgurCopyToggle.IsChecked == true;
        s.ImgurAddTitle = ImgurTitleToggle.IsChecked == true;
        s.ImgurAddFilename = ImgurFilenameToggle.IsChecked == true;
        s.ImgurReduceColors = ImgurReduceColorsToggle.IsChecked == true;
        s.ImgurUploadFormat = AppSettings.NormalizeImgurUploadFormat(GetComboTag(ImgurFormatBox));
        s.ImgurUploadJpegQuality = ClampIntText(ImgurQualityBox.Text, s.ImgurUploadJpegQuality, 1, 100);
        s.ImgurApiBaseUrl = ImgurApiUrlBox.Text.Trim();
        s.OfficeTargetDocument = AppSettings.NormalizeOfficeTargetDocument(GetComboTag(OfficeTargetBox));
        s.OfficeOutlookEmailFormat = AppSettings.NormalizeOfficeEmailFormat(GetComboTag(OfficeEmailFormatBox));
        s.OfficePowerpointSlideLayout = GetComboTag(OfficeSlideLayoutBox) ?? "ppLayoutBlank";
        s.OfficeEmailSubjectPattern = OfficeSubjectBox.Text.Trim();
        s.OfficeEmailTo = OfficeToBox.Text.Trim();
        s.OfficeEmailCc = OfficeCcBox.Text.Trim();
        s.OfficeEmailBcc = OfficeBccBox.Text.Trim();
        s.OfficeWordLockAspectRatio = OfficeWordAspectToggle.IsChecked == true;
        s.OfficePowerpointLockAspectRatio = OfficePptAspectToggle.IsChecked == true;
        s.OfficeOutlookAllowExportInMeetings = OfficeMeetingsToggle.IsChecked == true;
        s.EmailMethod = AppSettings.NormalizeEmailMethod(GetComboTag(EmailMethodBox));
        s.MailFormat = AppSettings.NormalizeMailFormat(GetComboTag(MailFormatBox));
        s.EmailSubjectPattern = MailSubjectBox.Text.Trim();
        s.MailTo = MailToBox.Text.Trim();
        s.MailCc = MailCcBox.Text.Trim();
        s.MailBcc = MailBccBox.Text.Trim();
        s.PreferOutlookForEmail = PreferOutlookToggle.IsChecked == true;
        s.AutoOcrIndexing = AutoOcrIndexToggle.IsChecked == true;
        s.ExcludeSensitiveFromOcr = ExcludeSensitiveOcrToggle.IsChecked == true;
        s.AutoCopyOcrText = AutoCopyOcrToggle.IsChecked == true;
        s.PrivacyExcludedProcesses = AppSettings.NormalizePrivacyExcludedProcesses(
            PrivacyExcludedBox.Text.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries), useDefaultsWhenNull: false);
        s.McpEnabled = McpEnabledToggle.IsChecked == true;
        s.McpAllowInteractiveRecipes = McpAllowInteractiveRecipesToggle.IsChecked == true;
        s.NotifyOnMcpCapture = NotifyOnMcpCaptureToggle.IsChecked == true;
        s.OutputFileIfExists = AppSettings.NormalizeFilePolicy(GetComboTag(FilePolicyBox));
        s.CopyPathToClipboardOnSave = CopyPathOnSaveToggle.IsChecked == true;
        s.PrintPromptOptions = PrintPromptOptionsToggle.IsChecked == true;
        s.JpegQuality = ClampIntText(JpegQualityBox.Text, s.JpegQuality, 1, 100);
        s.WebpQuality = ClampIntText(WebpQualityBox.Text, s.WebpQuality, 1, 100);
        s.PngCompression = ClampIntText(PngCompressionBox.Text, s.PngCompression, 0, 9);
        s.PromptQualityOnSave = PromptQualityToggle.IsChecked == true;
        s.ReduceColorsTo256 = ReduceColorsToggle.IsChecked == true;
        s.AutoReduceColors = AutoReduceColorsToggle.IsChecked == true;
        s.OptimizePngCommand = OptimizePngCommandBox.Text.Trim();
        s.OptimizePngCommandArguments = string.IsNullOrWhiteSpace(OptimizePngArgsBox.Text) ? "{0}" : OptimizePngArgsBox.Text.Trim();

        var formats = new List<string>();
        if (ClipFormatPng.IsChecked == true) formats.Add("PNG");
        if (ClipFormatDib.IsChecked == true) formats.Add("DIB");
        if (ClipFormatHtml.IsChecked == true) formats.Add("HTML");
        if (ClipFormatHtmlDataUrl.IsChecked == true) formats.Add("HTMLDATAURL");
        s.ClipboardFormats = AppSettings.NormalizeClipboardFormats(formats);

        s.CleanWindowTitles = CleanWindowTitlesToggle.IsChecked == true;
        s.TitleFixRules = TitleFixRules.NormalizeList(_titleFixRules);

        s.ShowToastNotifications = ShowToastToggle.IsChecked == true;
        s.NotificationTimeoutSeconds = ParseIntClamped(NotificationTimeoutBox.Text, 6, 2, 60);
        s.NotificationClickAction = AppSettings.NormalizeNotificationClickAction(GetComboTag(NotificationClickBox));
        s.PlayCameraSound = PlayCameraSoundToggle.IsChecked == true;
        string soundPath = NotificationSoundBox.Text.Trim();
        s.NotificationSoundPath = soundPath.Length == 0 || soundPath.Equals("default", StringComparison.OrdinalIgnoreCase) ? "default" : soundPath;

        s.TrayLeftClickAction = AppSettings.NormalizeTrayAction(GetComboTag(TrayLeftActionBox), "show_main");
        s.TrayDoubleClickAction = AppSettings.NormalizeTrayAction(GetComboTag(TrayDoubleActionBox), "none");

        string[] rawSizes = (FixedSizesBox.Text ?? "")
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        s.FixedSizes = FixedSizePreset.NormalizeStrings(rawSizes);
    }

    private void RefreshAutoPostList()
    {
        if (AutoPostList is null) return;
        int selected = AutoPostList.SelectedIndex;
        AutoPostList.Items.Clear();
        for (int i = 0; i < _autoPostDests.Count; i++)
            AutoPostList.Items.Add($"{i + 1}. {LabelForAutoPostId(_autoPostDests[i])}");
        if (AutoPostList.Items.Count == 0) return;
        if (selected < 0) selected = 0;
        AutoPostList.SelectedIndex = Math.Min(selected, AutoPostList.Items.Count - 1);
    }

    private void AddAutoDest_Click(object sender, RoutedEventArgs e)
    {
        if (GetComboTag(AutoPostAvailableBox) is not { Length: > 0 } id) return;
        string clean = id.Trim().ToLowerInvariant();
        bool added = false;
        if (!_autoPostDests.Contains(clean) && _autoPostDests.Count < 16)
        {
            _autoPostDests.Add(clean);
            added = true;
        }
        RefreshAutoPostList();
        if (added) AutoPostList.SelectedIndex = _autoPostDests.Count - 1;
    }

    private void RemoveAutoDest_Click(object sender, RoutedEventArgs e)
    {
        int idx = AutoPostList.SelectedIndex;
        if (idx >= 0 && idx < _autoPostDests.Count)
        {
            _autoPostDests.RemoveAt(idx);
            RefreshAutoPostList();
            if (AutoPostList.Items.Count > 0)
                AutoPostList.SelectedIndex = Math.Min(idx, AutoPostList.Items.Count - 1);
        }
    }

    private void MoveAutoDestUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = AutoPostList.SelectedIndex;
        if (idx > 0 && idx < _autoPostDests.Count)
        {
            (_autoPostDests[idx - 1], _autoPostDests[idx]) = (_autoPostDests[idx], _autoPostDests[idx - 1]);
            RefreshAutoPostList();
            AutoPostList.SelectedIndex = idx - 1;
        }
    }

    private void MoveAutoDestDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = AutoPostList.SelectedIndex;
        if (idx >= 0 && idx < _autoPostDests.Count - 1)
        {
            (_autoPostDests[idx + 1], _autoPostDests[idx]) = (_autoPostDests[idx], _autoPostDests[idx + 1]);
            RefreshAutoPostList();
            AutoPostList.SelectedIndex = idx + 1;
        }
    }

    private void BrowseOutputDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = Localizer.Instance.Get("Settings_OutputDirectory"),
                InitialDirectory = Directory.Exists(OutputDirectoryBox.Text) ? OutputDirectoryBox.Text : null
            };
            if (dialog.ShowDialog(this) == true) OutputDirectoryBox.Text = dialog.FolderName;
        }
        catch (Exception ex)
        {
            DiagnosticsStatusText.Text = ex.Message;
        }
    }

    private void RefreshTitleFixList()
    {
        if (TitleFixRulesList is null) return;
        TitleFixRulesList.Items.Clear();
        foreach (var r in _titleFixRules)
            TitleFixRulesList.Items.Add($"{r.Pattern}   →   {(string.IsNullOrEmpty(r.Replacement) ? "—" : r.Replacement)}");
        UpdateTitlePreview();
    }

    private void AddTitleFix_Click(object sender, RoutedEventArgs e)
    {
        string pat = TitleFixPatternBox.Text.Trim();
        if (pat.Length == 0) return;
        _titleFixRules.Add(new TitleFixRule { Pattern = pat, Replacement = TitleFixReplacementBox.Text });
        _titleFixRules.RemoveAll(r => string.IsNullOrWhiteSpace(r.Pattern));
        TitleFixPatternBox.Text = "";
        TitleFixReplacementBox.Text = "";
        RefreshTitleFixList();
    }

    private void RemoveTitleFix_Click(object sender, RoutedEventArgs e)
    {
        int idx = TitleFixRulesList.SelectedIndex;
        if (idx >= 0 && idx < _titleFixRules.Count)
        {
            _titleFixRules.RemoveAt(idx);
            RefreshTitleFixList();
        }
    }

    private void ResetTitleFix_Click(object sender, RoutedEventArgs e)
    {
        _titleFixRules.Clear();
        _titleFixRules.AddRange(TitleFixRules.Defaults());
        RefreshTitleFixList();
    }

    private void TitlePreview_Changed(object sender, TextChangedEventArgs e) => UpdateTitlePreview();

    private void UpdateTitlePreview()
    {
        if (TitlePreviewResultText is null || TitlePreviewInputBox is null || TemplateBox is null) return;
        string template = TemplateBox.Text.Trim();
        if (template.Length == 0) template = global::PrintSync.Services.FilenameTemplate.DefaultTemplate;
        var ctx = new FilenameContext
        {
            Now = DateTime.Now,
            Title = TitlePreviewInputBox.Text,
            AppName = "chrome",
            Mode = "region",
            Width = 1280,
            Height = 720,
            Counter = 1
        };
        string result = global::PrintSync.Services.FilenameTemplate.Expand(template, ctx, _titleFixRules, CleanWindowTitlesToggle.IsChecked == true);
        string cleanTitle = global::PrintSync.Services.FilenameTemplate.CleanTitle(TitlePreviewInputBox.Text, _titleFixRules, CleanWindowTitlesToggle.IsChecked == true);
        TitlePreviewResultText.Text = $"\"{cleanTitle}\"  →  {result}";
    }

    private void ComputeLibraryUsage() => _ = ComputeLibraryUsageAsync();

    private async Task ComputeLibraryUsageAsync()
    {
        try
        {
            string libDir = Path.Combine(AppSettings.DataDirectory, "Library");
            (long Bytes, int Count, int Skipped) usage = await Task.Run(() =>
            {
                long bytes = 0;
                int count = 0;
                int skipped = 0;
                if (Directory.Exists(libDir))
                {
                    foreach (string f in Directory.EnumerateFiles(libDir, "*.*", SearchOption.TopDirectoryOnly))
                    {
                        try { bytes += new FileInfo(f).Length; count++; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
                    }
                }
                return (bytes, count, skipped);
            });
            if (usage.Skipped > 0)
                AppLog.Warn($"Library disk usage skipped {usage.Skipped} unreadable file(s).");
            if (_closed) return;
            double mb = usage.Bytes / (1024.0 * 1024.0);
            LibraryDiskUsageText.Text = Localizer.Instance.Format("Settings_LibraryUsageFmt", usage.Count, mb.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not compute Library disk usage", ex);
            if (!_closed) LibraryDiskUsageText.Text = "";
        }
    }

    private void ImportGreenshot_Click(object sender, RoutedEventArgs e)
    {
        // Build a snapshot of current dialog values so preview shows accurate before -> after lines.
        var snapshot = AppSettings.Load(AppSettings.SettingsPath);
        snapshot.Language = UiLanguage;
        string template = TemplateBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(template)) snapshot.FilenameTemplate = template;
        snapshot.CaptureMousepointer = CaptureCursorToggle.IsChecked == true;
        snapshot.ScreenCaptureMode = ScreenModeFixed.IsChecked == true ? "fixed" : "auto";
        snapshot.FixedMonitorIndex = FixedMonitorBox.SelectedIndex >= 0 ? FixedMonitorBox.SelectedIndex : 0;
        snapshot.WindowCaptureMode = GetComboTag(WindowModeBox) ?? "auto";
        snapshot.WindowTransparentCorners = WindowTransparentCornersToggle.IsChecked == true;
        snapshot.Hotkeys = new HotkeySettings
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
        ApplyM12ControlsTo(snapshot);

        var dlg = new ImportGreenshotWindow(snapshot) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.PreviewResult is not { } preview) return;

        preview.ApplyTo(snapshot);

        // Reflect imported values back into the Settings controls and persist immediately by closing Settings.
        TemplateBox.Text = snapshot.FilenameTemplate;
        CaptureCursorToggle.IsChecked = snapshot.CaptureMousepointer;
        (snapshot.ScreenCaptureMode == "fixed" ? ScreenModeFixed : ScreenModeAuto).IsChecked = true;
        FixedMonitorBox.SelectedIndex = Math.Max(0, snapshot.FixedMonitorIndex);
        WindowModeBox.SelectedIndex = snapshot.WindowCaptureMode switch { "screen" => 1, "printwindow" => 2, _ => 0 };
        WindowTransparentCornersToggle.IsChecked = snapshot.WindowTransparentCorners;
        HotkeyRegionBox.Text = snapshot.Hotkeys.Region;
        HotkeyFullscreenBox.Text = snapshot.Hotkeys.Fullscreen;
        HotkeyWindowBox.Text = snapshot.Hotkeys.Window;
        HotkeyLastRegionBox.Text = snapshot.Hotkeys.Additional.TryGetValue(HotkeySettings.ActionLastRegion, out string? lr) ? lr : "";
        SelectDelay(snapshot.EffectiveDelayMilliseconds);

        LoadM12Fields(snapshot);
        UpdateHotkeyWarning();
        Save_Click(sender, e);
    }

    private sealed class PluginRow
    {
        public string PluginId { get; init; } = "";
        public string DisplayName { get; init; } = "";
        public bool Enabled { get; set; }
    }
}
