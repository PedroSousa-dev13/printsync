using System.Windows;
using System.Globalization;

namespace PrintSync.Views;

public partial class QualityWindow : Window
{
    public QualityWindow(int initialQuality)
    {
        InitializeComponent();
        QualitySlider.Value = Math.Clamp(initialQuality, 10, 100);
        ValueText.Text = ((int)QualitySlider.Value).ToString(CultureInfo.InvariantCulture) + "%";
    }

    public int Quality => (int)Math.Round(QualitySlider.Value);
    public bool DontAskAgain => DontAskAgainCheck.IsChecked == true;

    private void QualitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ValueText is not null) ValueText.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture) + "%";
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
