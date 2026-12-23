using System.Windows;
using System.Windows.Input;
using PrintSync.Services;

namespace PrintSync.Views;

/// <summary>Modal settings dialog: capture delay, filename template and Print Screen takeover.</summary>
public partial class SettingsWindow : Window
{
    public int DelaySeconds { get; private set; }
    public string FilenameTemplate { get; private set; }
    public bool UsePrintScreenKey { get; private set; }
    public string PrintScreenAction { get; private set; }

    public SettingsWindow(int delaySeconds, string filenameTemplate, bool usePrintScreenKey, string printScreenAction)
    {
        InitializeComponent();
        DelaySeconds = delaySeconds;
        FilenameTemplate = filenameTemplate;
        UsePrintScreenKey = usePrintScreenKey;
        PrintScreenAction = AppSettings.NormalizePrintScreenAction(printScreenAction);
        TemplateBox.Text = filenameTemplate;

        var target = delaySeconds switch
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

        PrintScreenToggle.IsChecked = usePrintScreenKey;
        UpdatePrintScreenUi();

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

    private void PrintScreenToggle_Changed(object sender, RoutedEventArgs e) => UpdatePrintScreenUi();

    private void UpdatePrintScreenUi()
    {
        if (PrintScreenOptions is null || PrintScreenStatusText is null) return;
        bool on = PrintScreenToggle.IsChecked == true;
        PrintScreenOptions.IsEnabled = on;
        PrintScreenStatusText.Text = on
            ? "Active: Print Screen will be handled by PrintSync and Windows' Snipping Tool shortcut is paused."
            : "Off: Print Screen keeps its normal Windows behaviour.";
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
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
