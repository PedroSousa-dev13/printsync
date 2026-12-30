using System.Drawing;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PrintSync.Services;
using PrintSync.Services.Editor;
using PrintSync.Services.Localization;
using PrintSync.Services.Scan;
using Color = System.Drawing.Color;
using WpfColor = System.Windows.Media.Color;

namespace PrintSync.Views;

/// <summary>Generates a QR code (UTF-8, quiet zone, configurable colors) for insertion into the Editor.</summary>
public partial class QrCodeInsertWindow : Window
{
    private readonly AppSettings? _settings;
    private Color _foreground = Color.FromArgb(255, 0, 0, 0);
    private Color _background = Color.FromArgb(255, 255, 255, 255);

    public System.Drawing.Bitmap? GeneratedQr { get; private set; }

    public QrCodeInsertWindow(AppSettings? settings = null)
    {
        InitializeComponent();
        WorkAreaMaximizer.ConstrainDialog(this);
        _settings = settings;
        RefreshPreview();
    }

    private void Field_Changed(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        InsertButton.IsEnabled = false;
        PreviewHint.Visibility = TextBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (TextBox.Text.Length == 0)
        {
            PreviewImage.Source = null;
            ValidationText.Visibility = Visibility.Collapsed;
            return;
        }

        try
        {
            using Bitmap qr = BuildQr();
            PreviewImage.Source = ScreenCapture.FromPng(ScreenCapture.ToPng(qr));
            InsertButton.IsEnabled = true;
            ValidationText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            PreviewImage.Source = null;
            ValidationText.Text = ex.Message;
            ValidationText.Visibility = Visibility.Visible;
        }
    }

    private Bitmap BuildQr()
    {
        string text = TextBox.Text;
        if (text.Length == 0 || text.Length > BarcodeService.MaxQrTextLength)
            throw new InvalidOperationException(Localizer.Instance.Get("Editor_QrInvalidText"));
        int size = int.TryParse(SizeBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSize)
            ? parsedSize : 200;
        int margin = int.TryParse(MarginBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMargin)
            ? parsedMargin : 4;
        return BarcodeService.GenerateQr(text, size, margin, _foreground, _background);
    }

    private void Foreground_Click(object sender, RoutedEventArgs e)
    {
        var picker = new ColorPickerWindow(ColorParser.ToHex(_foreground), false, _settings) { Owner = this };
        if (picker.ShowDialog() == true)
        {
            _foreground = Color.FromArgb(255, picker.SelectedColor.R, picker.SelectedColor.G, picker.SelectedColor.B);
            UpdateSwatch(ForegroundButton, _foreground);
            RefreshPreview();
        }
    }

    private void Background_Click(object sender, RoutedEventArgs e)
    {
        var picker = new ColorPickerWindow(ColorParser.ToHex(_background), false, _settings) { Owner = this };
        if (picker.ShowDialog() == true)
        {
            _background = Color.FromArgb(255, picker.SelectedColor.R, picker.SelectedColor.G, picker.SelectedColor.B);
            UpdateSwatch(BackgroundButton, _background);
            RefreshPreview();
        }
    }

    private static void UpdateSwatch(Button button, Color color)
    {
        if (button.Content is Border border)
            border.Background = new System.Windows.Media.SolidColorBrush(WpfColor.FromArgb(color.A, color.R, color.G, color.B));
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            GeneratedQr?.Dispose();
            GeneratedQr = BuildQr();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            ValidationText.Text = ex.Message;
            ValidationText.Visibility = Visibility.Visible;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
