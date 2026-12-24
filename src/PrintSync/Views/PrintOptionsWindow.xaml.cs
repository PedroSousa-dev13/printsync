using System.Drawing.Printing;
using System.Windows;
using PrintSync.Services.Destinations;

namespace PrintSync.Views;

public partial class PrintOptionsWindow : Window
{
    public PrintOptionsWindow(PrintOptions options)
    {
        InitializeComponent();
        string defaultPrinter = new PrinterSettings().PrinterName;
        var printers = PrinterSettings.InstalledPrinters.Cast<string>().ToList();
        PrinterBox.ItemsSource = printers;
        PrinterBox.SelectedItem = printers.FirstOrDefault(printer =>
            string.Equals(printer, options.PrinterName, StringComparison.OrdinalIgnoreCase))
            ?? printers.FirstOrDefault(printer => string.Equals(printer, defaultPrinter, StringComparison.OrdinalIgnoreCase))
            ?? printers.FirstOrDefault();

        AllowRotateCheck.IsChecked = options.AllowRotate;
        AllowEnlargeCheck.IsChecked = options.AllowEnlarge;
        AllowShrinkCheck.IsChecked = options.AllowShrink;
        CenterCheck.IsChecked = options.Center;
        InvertCheck.IsChecked = options.Invert;
        GrayscaleCheck.IsChecked = options.Grayscale;
        MonochromeCheck.IsChecked = options.Monochrome;
        ThresholdStepper.Value = Math.Clamp(options.MonochromeThreshold, 0, 255);
        FooterCheck.IsChecked = options.Footer;
        FooterPatternBox.Text = options.FooterPattern;
    }

    public bool PreviewRequested { get; private set; }
    public bool DontAskAgain => DontAskAgainCheck.IsChecked == true;

    public PrintOptions Options => new()
    {
        PrinterName = PrinterBox.SelectedItem as string ?? "",
        AllowRotate = AllowRotateCheck.IsChecked == true,
        AllowEnlarge = AllowEnlargeCheck.IsChecked == true,
        AllowShrink = AllowShrinkCheck.IsChecked == true,
        Center = CenterCheck.IsChecked == true,
        Invert = InvertCheck.IsChecked == true,
        Grayscale = GrayscaleCheck.IsChecked == true,
        Monochrome = MonochromeCheck.IsChecked == true,
        MonochromeThreshold = (int)Math.Round(ThresholdStepper.Value),
        Footer = FooterCheck.IsChecked == true,
        FooterPattern = FooterPatternBox.Text.Trim()
    };

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        PreviewRequested = false;
        DialogResult = true;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        PreviewRequested = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
