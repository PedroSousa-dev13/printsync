using System.Windows;
using PrintSync.Services.Localization;

namespace PrintSync.Views;

public partial class ResizeImageWindow : Window
{
    private readonly double _aspectRatio;
    // XAML can raise ValueChanged before both steppers and the checkbox exist.
    private bool _syncing = true;

    public ResizeImageWindow(int width, int height)
    {
        InitializeComponent();
        _aspectRatio = Math.Max(1, width) / (double)Math.Max(1, height);
        WidthStepper.Value = Math.Clamp(width, 1, 16384);
        HeightStepper.Value = Math.Clamp(height, 1, 16384);
        _syncing = false;
        Localizer.Instance.LanguageChanged += LanguageChanged;
    }

    public int TargetWidth => (int)Math.Round(WidthStepper.Value);
    public int TargetHeight => (int)Math.Round(HeightStepper.Value);

    private void Width_ValueChanged(double value)
    {
        if (_syncing || KeepAspectCheck.IsChecked != true) return;
        _syncing = true;
        HeightStepper.Value = Math.Clamp(Math.Round(value / _aspectRatio), 1, 16384);
        _syncing = false;
    }

    private void Height_ValueChanged(double value)
    {
        if (_syncing || KeepAspectCheck.IsChecked != true) return;
        _syncing = true;
        WidthStepper.Value = Math.Clamp(Math.Round(value * _aspectRatio), 1, 16384);
        _syncing = false;
    }

    private void KeepAspect_Changed(object sender, RoutedEventArgs e)
    {
        if (KeepAspectCheck.IsChecked == true) Width_ValueChanged(WidthStepper.Value);
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void LanguageChanged(object? sender, EventArgs e) => Title = Localizer.Instance.Get("Resize_Title");

    protected override void OnClosed(EventArgs e)
    {
        Localizer.Instance.LanguageChanged -= LanguageChanged;
        base.OnClosed(e);
    }
}
