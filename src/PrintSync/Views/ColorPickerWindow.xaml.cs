using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PrintSync.Services;
using PrintSync.Services.Editor;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using Color = System.Drawing.Color;
using WpfColor = System.Windows.Media.Color;

namespace PrintSync.Views;

/// <summary>
/// Modal color picker with R/G/B/Alpha sliders, hex #RRGGBB / #AARRGGBB editing, default and recent
/// swatches, optional transparent swatch, and a fullscreen pipette reusing the frozen-screen loupe.
/// </summary>
public partial class ColorPickerWindow : Window
{
    private static readonly string[] StandardHexes =
    [
        "#FF000000", "#FFFFFFFF", "#FFE8D8A6", "#FF9AA3B2", "#FFFF3B30", "#FFFF8C00",
        "#FFFFD60A", "#FF34C759", "#FF5CE08A", "#FF00C7BE", "#FF0A84FF", "#FF5CA8FF",
        "#FF5E5CE6", "#FFBF5AF2", "#FFFF375F", "#FF8B5A2B"
    ];

    private readonly AppSettings? _settings;
    private readonly bool _allowTransparent;
    private bool _updating;
    private Color _color;

    public Color SelectedColor => _color;
    public string SelectedHex => ColorParser.ToHex(_color, _color.A < 255);

    public ColorPickerWindow(string initialHex, bool allowTransparent = false, AppSettings? settings = null)
    {
        InitializeComponent();
        WorkAreaMaximizer.ConstrainDialog(this);
        _settings = settings;
        _allowTransparent = allowTransparent;
        _color = ColorParser.Parse(initialHex, ColorParser.DefaultColor);
        TransparentButton.Visibility = allowTransparent ? Visibility.Visible : Visibility.Collapsed;

        BuildSwatches(SwatchesPanel, StandardHexes);
        RefreshRecentColors();
        SyncControlsFromColor();

        Localizer.Instance.LanguageChanged += LanguageChanged;
    }

    private void BuildSwatches(WrapPanel panel, IEnumerable<string> hexes)
    {
        panel.Children.Clear();
        foreach (string hex in hexes)
        {
            Color c = ColorParser.Parse(hex);
            var btn = CreateSwatchButton(hex, Color.FromArgb(255, c.R, c.G, c.B));
            panel.Children.Add(btn);
        }
    }

    private void RefreshRecentColors()
    {
        RecentColorsPanel.Children.Clear();
        var recent = _settings?.RecentColors ?? [];
        RecentLabel.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (string hex in recent)
        {
            Color c = ColorParser.Parse(hex);
            var btn = CreateSwatchButton(ColorParser.ToHex(c, c.A < 255), c);
            RecentColorsPanel.Children.Add(btn);
        }
    }

    private Button CreateSwatchButton(string hex, Color previewColor)
    {
        var border = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(WpfColor.FromArgb(previewColor.A, previewColor.R, previewColor.G, previewColor.B)),
            BorderBrush = new SolidColorBrush(WpfColor.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(1)
        };
        if (previewColor.A < 255)
        {
            border.ToolTip = hex;
        }
        var btn = new Button
        {
            Tag = hex,
            Width = 30,
            Height = 28,
            Margin = new Thickness(0, 0, 2, 4),
            Padding = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Content = border,
            ToolTip = hex
        };
        btn.Click += Swatch_Click;
        return btn;
    }

    private void Swatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex }) SetColor(ColorParser.Parse(hex, _color));
    }

    private void SyncControlsFromColor()
    {
        _updating = true;
        try
        {
            RedSlider.Value = _color.R;
            GreenSlider.Value = _color.G;
            BlueSlider.Value = _color.B;
            AlphaSlider.Value = _color.A;
            RedValueText.Text = _color.R.ToString();
            GreenValueText.Text = _color.G.ToString();
            BlueValueText.Text = _color.B.ToString();
            AlphaValueText.Text = _color.A.ToString();
            AlphaPercentText.Text = Math.Round(_color.A * 100.0 / 255.0).ToString("0") + "%";
            PreviewSwatch.Background = new SolidColorBrush(WpfColor.FromArgb(_color.A, _color.R, _color.G, _color.B));
            HexBox.Text = SelectedHex;
        }
        finally { _updating = false; }
    }

    private void SetColor(Color color)
    {
        _color = color;
        SyncControlsFromColor();
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || !IsInitialized) return;
        SetColor(Color.FromArgb(
            (int)Math.Round(AlphaSlider.Value),
            (int)Math.Round(RedSlider.Value),
            (int)Math.Round(GreenSlider.Value),
            (int)Math.Round(BlueSlider.Value)));
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating || !IsInitialized) return;
        if (ColorParser.TryParse(HexBox.Text, out Color parsed))
        {
            _updating = true;
            try
            {
                _color = parsed;
                RedSlider.Value = parsed.R;
                GreenSlider.Value = parsed.G;
                BlueSlider.Value = parsed.B;
                AlphaSlider.Value = parsed.A;
                RedValueText.Text = parsed.R.ToString();
                GreenValueText.Text = parsed.G.ToString();
                BlueValueText.Text = parsed.B.ToString();
                AlphaValueText.Text = parsed.A.ToString();
                AlphaPercentText.Text = Math.Round(parsed.A * 100.0 / 255.0).ToString("0") + "%";
                PreviewSwatch.Background = new SolidColorBrush(WpfColor.FromArgb(parsed.A, parsed.R, parsed.G, parsed.B));
            }
            finally { _updating = false; }
        }
    }

    private void HexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitHexBox();
            e.Handled = true;
        }
    }

    private void HexBox_LostFocus(object sender, RoutedEventArgs e) => CommitHexBox();

    private void CommitHexBox()
    {
        if (ColorParser.TryParse(HexBox.Text, out Color parsed)) SetColor(parsed);
        else HexBox.Text = SelectedHex;
    }

    private void Transparent_Click(object sender, RoutedEventArgs e) => SetColor(Color.FromArgb(0, 0, 0, 0));

    private void Pipette_Click(object sender, RoutedEventArgs e)
    {
        bool? picked = null;
        Hide();
        try
        {
            var eyedropper = new EyedropperOverlayWindow { Owner = Owner };
            picked = eyedropper.ShowDialog();
            if (picked == true && eyedropper.PickedColor is { } c)
            {
                int alpha = _color.A > 0 ? _color.A : 255;
                SetColor(Color.FromArgb(alpha, c.R, c.G, c.B));
            }
        }
        finally
        {
            Show();
            Activate();
            Focus();
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        CommitHexBox();
        if (_settings is not null)
        {
            try
            {
                EditorStyleStore.AddRecentColor(_settings, SelectedHex);
                _settings.Save();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Failed to persist recent colors: " + ex.Message);
            }
            RefreshRecentColors();
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void LanguageChanged(object? sender, EventArgs e) => RefreshRecentColors();

    protected override void OnClosed(EventArgs e)
    {
        Localizer.Instance.LanguageChanged -= LanguageChanged;
        base.OnClosed(e);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
