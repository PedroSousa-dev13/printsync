using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using PrintSync.Services;
using PrintSync.Services.Editor;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using DrawingColor = System.Drawing.Color;

namespace PrintSync.Views;

public partial class ImageEffectOptionsWindow : Window
{
    private readonly ImageEffectKind _kind;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly EditorProjectData? _previewSnapshot;
    private DrawingColor _borderColor = DrawingColor.White;
    private long _previewVersion;
    private bool _previewRunning;
    private bool _closed;
    private int _tornSeed = Random.Shared.Next();

    public ImageEffectOptionsWindow(ImageEffectKind kind, AppSettings settings, EditorDocument document)
    {
        InitializeComponent();
        WorkAreaMaximizer.ConstrainDialog(this);
        _kind = kind;
        _settings = settings;

        BorderPanel.Visibility = kind == ImageEffectKind.Border ? Visibility.Visible : Visibility.Collapsed;
        ShadowPanel.Visibility = kind == ImageEffectKind.DropShadow ? Visibility.Visible : Visibility.Collapsed;
        TornPanel.Visibility = kind == ImageEffectKind.TornEdges ? Visibility.Visible : Visibility.Collapsed;

        BorderWidthStepper.Value = settings.EditorBorderWidth;
        BorderColorBox.Text = settings.EditorBorderColor;
        ShadowOffsetXStepper.Value = settings.EditorShadowOffsetX;
        ShadowOffsetYStepper.Value = settings.EditorShadowOffsetY;
        ShadowBlurStepper.Value = settings.EditorShadowBlurRadius;
        ShadowDarknessStepper.Value = settings.EditorShadowDarknessPercent;
        TornToothHeightStepper.Value = settings.EditorTornToothHeight;
        TornHorizontalRangeStepper.Value = settings.EditorTornHorizontalRange;
        TornVerticalRangeStepper.Value = settings.EditorTornVerticalRange;
        TornLeftCheck.IsChecked = settings.EditorTornLeft;
        TornRightCheck.IsChecked = settings.EditorTornRight;
        TornTopCheck.IsChecked = settings.EditorTornTop;
        TornBottomCheck.IsChecked = settings.EditorTornBottom;
        TornShadowCheck.IsChecked = settings.EditorTornGenerateShadow;

        if (EditorImageEffectService.CanPreview(document))
        {
            try { _previewSnapshot = document.ExportProjectData(); }
            catch (Exception ex) { AppLog.Warn("Could not capture the editor effect preview", ex); }
        }

        _previewTimer.Tick += PreviewTimer_Tick;
        BorderWidthStepper.ValueChanged += _ => SchedulePreview();
        ShadowOffsetXStepper.ValueChanged += _ => SchedulePreview();
        ShadowOffsetYStepper.ValueChanged += _ => SchedulePreview();
        ShadowBlurStepper.ValueChanged += _ => SchedulePreview();
        ShadowDarknessStepper.ValueChanged += _ => SchedulePreview();
        TornToothHeightStepper.ValueChanged += _ => SchedulePreview();
        TornHorizontalRangeStepper.ValueChanged += _ => SchedulePreview();
        TornVerticalRangeStepper.ValueChanged += _ => SchedulePreview();
        BorderColorBox.TextChanged += (_, _) => SchedulePreview();
        foreach (var check in new[] { TornLeftCheck, TornRightCheck, TornTopCheck, TornBottomCheck, TornShadowCheck })
        {
            check.Checked += (_, _) => SchedulePreview();
            check.Unchecked += (_, _) => SchedulePreview();
        }
        Loaded += (_, _) => SchedulePreview();

        RefreshTitle();
        Localizer.Instance.LanguageChanged += LanguageChanged;
    }

    public ImageEffectOptions? SelectedOptions { get; private set; }
    public int BorderWidth => (int)Math.Round(BorderWidthStepper.Value);
    public DrawingColor BorderColor => _borderColor;
    public string BorderColorHex => $"#{_borderColor.A:X2}{_borderColor.R:X2}{_borderColor.G:X2}{_borderColor.B:X2}";
    public int ShadowOffsetX => (int)Math.Round(ShadowOffsetXStepper.Value);
    public int ShadowOffsetY => (int)Math.Round(ShadowOffsetYStepper.Value);
    public int ShadowBlurRadius => (int)Math.Round(ShadowBlurStepper.Value);
    public int ShadowDarknessPercent => (int)Math.Round(ShadowDarknessStepper.Value);
    public int TornToothHeight => (int)Math.Round(TornToothHeightStepper.Value);
    public int TornHorizontalRange => (int)Math.Round(TornHorizontalRangeStepper.Value);
    public int TornVerticalRange => (int)Math.Round(TornVerticalRangeStepper.Value);
    public bool TornLeft => TornLeftCheck.IsChecked == true;
    public bool TornRight => TornRightCheck.IsChecked == true;
    public bool TornTop => TornTopCheck.IsChecked == true;
    public bool TornBottom => TornBottomCheck.IsChecked == true;
    public bool TornGenerateShadow => TornShadowCheck.IsChecked == true;

    private string TitleKey => _kind switch
    {
        ImageEffectKind.Border => "Effect_TitleBorder",
        ImageEffectKind.DropShadow => "Effect_TitleShadow",
        _ => "Effect_TitleTorn"
    };

    private void RefreshTitle()
    {
        Title = Localizer.Instance.Get(TitleKey);
        HeaderText.Text = Title;
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        if (!TryBuildOptions(out ImageEffectOptions? options, out string? error))
        {
            ShowError(error!);
            if (_kind == ImageEffectKind.Border)
            {
                BorderColorBox.Focus();
                BorderColorBox.SelectAll();
            }
            return;
        }

        SelectedOptions = options;
        _borderColor = options!.BorderColor;
        DialogResult = true;
    }

    private bool TryBuildOptions(out ImageEffectOptions? options, out string? error)
    {
        options = null;
        error = null;
        DrawingColor borderColor = DrawingColor.White;
        if (_kind == ImageEffectKind.Border && !TryParseColor(BorderColorBox.Text, out borderColor))
        {
            error = Localizer.Instance.Get("Effect_InvalidColor");
            return false;
        }
        if (_kind == ImageEffectKind.TornEdges && !TornLeft && !TornRight && !TornTop && !TornBottom)
        {
            error = Localizer.Instance.Get("Effect_TornChooseSide");
            return false;
        }

        options = new ImageEffectOptions
        {
            Kind = _kind,
            BorderWidth = BorderWidth,
            BorderColor = borderColor,
            ShadowOffsetX = ShadowOffsetX,
            ShadowOffsetY = ShadowOffsetY,
            ShadowBlurRadius = ShadowBlurRadius,
            ShadowDarknessPercent = ShadowDarknessPercent,
            TornEdges = new TornEdgeOptions
            {
                ToothHeight = TornToothHeight,
                HorizontalToothRange = TornHorizontalRange,
                VerticalToothRange = TornVerticalRange,
                Left = TornLeft,
                Right = TornRight,
                Top = TornTop,
                Bottom = TornBottom,
                GenerateShadow = TornGenerateShadow,
                Seed = _tornSeed
            }
        };
        return true;
    }

    private void PickBorderColor_Click(object sender, RoutedEventArgs e)
    {
        var picker = new ColorPickerWindow(BorderColorBox.Text, allowTransparent: true, _settings) { Owner = this };
        if (picker.ShowDialog() == true)
            BorderColorBox.Text = picker.SelectedHex;
    }

    private void NewVariation_Click(object sender, RoutedEventArgs e)
    {
        _tornSeed = Random.Shared.Next();
        SchedulePreview();
    }

    private void SchedulePreview()
    {
        if (_closed) return;
        _previewVersion++;
        _previewTimer.Stop();
        _previewTimer.Start();
        EffectPreviewImage.Source = null;
        PreviewStatusText.Text = _previewSnapshot is null
            ? Localizer.Instance.Get("Effect_PreviewUnavailable")
            : Localizer.Instance.Get("Effect_PreviewPreparing");
    }

    private async void PreviewTimer_Tick(object? sender, EventArgs e)
    {
        _previewTimer.Stop();
        if (_closed || _previewRunning || _previewSnapshot is null) return;

        if (!TryBuildOptions(out ImageEffectOptions? options, out string? error))
        {
            EffectPreviewImage.Source = null;
            PreviewStatusText.Text = error;
            return;
        }

        long version = _previewVersion;
        _previewRunning = true;
        try
        {
            byte[] png = await Task.Run(() => EditorImageEffectService.RenderPreview(_previewSnapshot, options!));
            if (!_closed && version == _previewVersion)
            {
                EffectPreviewImage.Source = ScreenCapture.FromPng(png);
                PreviewStatusText.Text = "";
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not render the editor effect preview", ex);
            if (!_closed && version == _previewVersion)
            {
                EffectPreviewImage.Source = null;
                PreviewStatusText.Text = Localizer.Instance.Get("Effect_PreviewError");
            }
        }
        finally
        {
            _previewRunning = false;
            if (!_closed && version != _previewVersion)
            {
                _previewTimer.Stop();
                _previewTimer.Start();
            }
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static bool TryParseColor(string? text, out DrawingColor color)
    {
        color = DrawingColor.White;
        string value = (text ?? "").Trim();
        if (value.StartsWith('#')) value = value[1..];
        if (value.Length is not (6 or 8)
            || !uint.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint raw))
            return false;

        if (value.Length == 6)
        {
            color = DrawingColor.FromArgb(255, (int)(raw >> 16), (int)((raw >> 8) & 0xFF), (int)(raw & 0xFF));
            return true;
        }

        color = DrawingColor.FromArgb((int)(raw >> 24), (int)((raw >> 16) & 0xFF), (int)((raw >> 8) & 0xFF), (int)(raw & 0xFF));
        return true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void LanguageChanged(object? sender, EventArgs e) => RefreshTitle();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _previewTimer.Stop();
        Localizer.Instance.LanguageChanged -= LanguageChanged;
        base.OnClosed(e);
    }
}
