using System.Windows;
using System.Windows.Input;

namespace PrintSync.Views;

/// <summary>Modal settings dialog: capture delay and filename template.</summary>
public partial class SettingsWindow : Window
{
    public int DelaySeconds { get; private set; }
    public string FilenameTemplate { get; private set; }

    public SettingsWindow(int delaySeconds, string filenameTemplate)
    {
        InitializeComponent();
        DelaySeconds = delaySeconds;
        FilenameTemplate = filenameTemplate;
        TemplateBox.Text = filenameTemplate;

        var target = delaySeconds switch
        {
            2 => Delay2,
            5 => Delay5,
            10 => Delay10,
            _ => Delay0
        };
        target.IsChecked = true;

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

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        DelaySeconds = Delay2.IsChecked == true ? 2 : Delay5.IsChecked == true ? 5 : Delay10.IsChecked == true ? 10 : 0;
        string template = TemplateBox.Text.Trim();
        FilenameTemplate = string.IsNullOrWhiteSpace(template) ? "PrintSync_{yyyy-MM-dd_HH-mm-ss}" : template;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
