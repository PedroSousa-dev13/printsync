using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PrintSync.Services;
using PrintSync.Services.Localization;

namespace PrintSync.Views;

/// <summary>Compact single-panel preferences dialog for the day-to-day settings.</summary>
public partial class QuickSettingsWindow : Window
{
    private static Localizer Loc => Localizer.Instance;

    public QuickSettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        WorkAreaMaximizer.ConstrainDialog(this);
        HotkeysEnabledToggle.IsChecked = settings.HotkeysEnabled;
        (AppSettings.NormalizePostCaptureMode(settings.PostCaptureMode) switch
        {
            AppSettings.PostModePicker => QuickPicker,
            AppSettings.PostModeAuto => QuickAuto,
            _ => QuickPreview
        }).IsChecked = true;
        (AppSettings.NormalizeExportFormat(settings.ExportFormat) switch
        {
            AppSettings.ExportJpeg => QuickJpeg,
            AppSettings.ExportWebp => QuickWebp,
            AppSettings.ExportBmp => QuickBmp,
            AppSettings.ExportTiff => QuickTiff,
            _ => QuickPng
        }).IsChecked = true;
        QuickQualitySlider.Value = Math.Clamp(settings.JpegQuality, 1, 100);
        QuickOutputBox.Text = settings.EffectiveOutputDirectory;
        QuickCursorToggle.IsChecked = settings.CaptureMousepointer;
        QuickSaveToLibraryToggle.IsChecked = settings.SaveToLibrary;
        QuickNotificationsToggle.IsChecked = settings.ShowToastNotifications;

        foreach (int seconds in AppSettings.TrayDelayChoices)
        {
            QuickDelayBox.Items.Add(new ComboBoxItem
            {
                Tag = seconds,
                Content = seconds == 0 ? Loc.Get("Delay_Off") : Loc.Format("Delay_Seconds", seconds)
            });
        }
        int delay = settings.EffectiveDelayMilliseconds;
        int choice = Array.FindIndex(AppSettings.TrayDelayChoices, s => s * 1000 == delay);
        if (choice < 0)
            choice = QuickDelayBox.Items.Add(new ComboBoxItem { Content = $"{delay} ms" });
        QuickDelayBox.SelectedIndex = choice;
        UpdateQualityLabel();
    }

    public void ApplyTo(AppSettings settings)
    {
        settings.HotkeysEnabled = HotkeysEnabledToggle.IsChecked == true;
        settings.PostCaptureMode = QuickPicker.IsChecked == true ? AppSettings.PostModePicker
            : QuickAuto.IsChecked == true ? AppSettings.PostModeAuto : AppSettings.PostModePreview;
        settings.ExportFormat = QuickJpeg.IsChecked == true ? AppSettings.ExportJpeg
            : QuickWebp.IsChecked == true ? AppSettings.ExportWebp
            : QuickBmp.IsChecked == true ? AppSettings.ExportBmp
            : QuickTiff.IsChecked == true ? AppSettings.ExportTiff : AppSettings.ExportPng;
        settings.JpegQuality = (int)Math.Round(QuickQualitySlider.Value);
        settings.OutputDirectory = string.IsNullOrWhiteSpace(QuickOutputBox.Text)
            ? settings.EffectiveOutputDirectory : QuickOutputBox.Text.Trim();
        if (QuickDelayBox.SelectedItem is ComboBoxItem { Tag: int seconds } && seconds * 1000 != settings.EffectiveDelayMilliseconds)
        {
            settings.DelaySeconds = seconds;
            settings.DelayMilliseconds = 0;
        }
        settings.CaptureMousepointer = QuickCursorToggle.IsChecked == true;
        settings.SaveToLibrary = QuickSaveToLibraryToggle.IsChecked == true;
        settings.ShowToastNotifications = QuickNotificationsToggle.IsChecked == true;
    }

    private void UpdateQualityLabel() =>
        QuickQualityValue.Text = ((int)Math.Round(QuickQualitySlider.Value)).ToString(CultureInfo.InvariantCulture);

    private void QuickQualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateQualityLabel();

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => DragMove();

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = Loc.Get("Quick_OutputDirectory"),
            UseDescriptionForTitle = true,
            SelectedPath = Directory.Exists(QuickOutputBox.Text) ? QuickOutputBox.Text : AppSettings.DefaultOutputDirectory
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
            QuickOutputBox.Text = dialog.SelectedPath;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
