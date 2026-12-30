using System.Windows;
using PrintSync.Services;
using System.Windows.Controls;
using System.Windows.Threading;
using PrintSync.Services.Localization;
using PrintSync.Services.Ocr;

namespace PrintSync.Views;

public partial class RedactTextWindow : Window
{
    private sealed class MatchRow
    {
        public required RedactionMatch Match { get; init; }
        public bool Enabled { get; set; } = true;
    }

    private readonly byte[] _pngBytes;
    private readonly OcrService _ocr;
    private readonly int _imageWidth;
    private readonly int _imageHeight;
    private readonly DispatcherTimer _debounce;
    private readonly List<MatchRow> _rows = [];
    private OcrResult? _ocrResult;
    private List<RedactionMatch> _confirmed = [];
    private bool _busy;

    public RedactTextWindow(byte[] pngBytes, OcrService ocr, int imageWidth, int imageHeight)
    {
        InitializeComponent();
        WorkAreaMaximizer.ConstrainDialog(this);
        _pngBytes = pngBytes ?? throw new ArgumentNullException(nameof(pngBytes));
        _ocr = ocr ?? throw new ArgumentNullException(nameof(ocr));
        _imageWidth = imageWidth;
        _imageHeight = imageHeight;
        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); RunSearch(); };
        PaddingSlider.ValueChanged += (_, _) =>
        {
            PaddingValueText.Text = ((int)Math.Round(PaddingSlider.Value)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            ScheduleSearch();
        };
        Loaded += async (_, _) => await RunOcrAsync();
        UpdateSelectionHint();
    }

    public IReadOnlyList<RedactionMatch> ConfirmedMatches => _confirmed;
    public RedactionRequest AnnotationRequest { get; private set; } = new();

    private async Task RunOcrAsync()
    {
        if (_busy) return;
        _busy = true;
        StatusText.Text = Localizer.Instance.Get("Redact_Reading");
        try
        {
            OcrResult result = await _ocr.RecognizeAsync(_pngBytes);
            _ocrResult = result.ImageWidth > 0 && result.ImageHeight > 0
                ? result
                : new OcrResult
                {
                    Text = result.Text,
                    Lines = result.Lines,
                    Blocks = result.Blocks,
                    ImageWidth = _imageWidth,
                    ImageHeight = _imageHeight,
                    ProviderName = result.ProviderName
                };
        }
        catch (Exception ex)
        {
            _ocrResult = null;
            StatusText.Text = Localizer.Instance.Format("Redact_OcrFailed", ex.Message);
            return;
        }
        finally
        {
            _busy = false;
        }
        RunSearch();
    }

    private string SelectedEffect() => (EffectBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "Blackout";

    private List<RedactionRequest> BuildRequests()
    {
        string effect = SelectedEffect();
        int padding = (int)Math.Round(PaddingSlider.Value);
        var requests = new List<RedactionRequest>();

        void AddPreset(bool enabled, RedactionPreset preset)
        {
            if (!enabled) return;
            requests.Add(preset.Request with { Effect = effect, PaddingPx = padding, PixelSize = 16, BlurRadius = 18 });
        }
        AddPreset(PresetEmailCheck.IsChecked == true, RedactionPresets.Email);
        AddPreset(PresetPhoneCheck.IsChecked == true, RedactionPresets.PhonePt);
        AddPreset(PresetIbanCheck.IsChecked == true, RedactionPresets.Iban);
        AddPreset(PresetCardCheck.IsChecked == true, RedactionPresets.CreditCard);

        string custom = PatternBox.Text ?? "";
        if (custom.Length > 0)
        {
            requests.Add(new RedactionRequest
            {
                Pattern = custom,
                UseRegex = RegexCheck.IsChecked == true,
                CaseSensitive = CaseSensitiveCheck.IsChecked == true,
                MatchWholeWord = WholeWordCheck.IsChecked == true,
                Effect = effect,
                PaddingPx = padding,
                PixelSize = 16,
                BlurRadius = 18
            });
        }
        return requests;
    }

    private void ScheduleSearch()
    {
        if (_ocrResult is null) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void RunSearch()
    {
        if (_ocrResult is null) return;
        List<RedactionRequest> requests = BuildRequests();
        if (requests.Count == 0)
        {
            _rows.Clear();
            ResultsList.Items.Clear();
            StatusText.Text = Localizer.Instance.Get("Redact_NeedPattern");
            UpdateSelectionHint();
            return;
        }

        RedactionSearchResult result = TextRedactionService.FindMatchesCombined(_ocrResult, requests);
        _rows.Clear();
        foreach (RedactionMatch match in result.Matches) _rows.Add(new MatchRow { Match = match, Enabled = true });
        RebuildResults();
        UpdateSelectionHint();

        string status = _rows.Count == 0
            ? Localizer.Instance.Get("Redact_NoMatches")
            : Localizer.Instance.Format("Redact_FoundCount", _rows.Count);
        if (result.Warning == TextRedactionService.WarningRegexTimeout)
            status += " · " + Localizer.Instance.Get("Redact_RegexTimeout");
        else if (result.Warning == TextRedactionService.WarningInvalidRegex)
            status += " · " + Localizer.Instance.Get("Redact_InvalidRegex");
        StatusText.Text = status;
    }

    private void RebuildResults()
    {
        ResultsList.Items.Clear();
        bool hidePreview = HidePreviewCheck.IsChecked == true;
        foreach (MatchRow row in _rows)
        {
            string label;
            if (hidePreview)
            {
                int dots = Math.Clamp(row.Match.MatchedText.Length, 4, 12);
                label = new string('•', dots) + $" · {(int)Math.Round(row.Match.Box.Width)}×{(int)Math.Round(row.Match.Box.Height)} px";
            }
            else
            {
                label = Localizer.Instance.Format("Redact_MatchSummary", row.Match.MatchedText,
                    (int)Math.Round(row.Match.Box.Width), (int)Math.Round(row.Match.Box.Height));
            }
            var check = new CheckBox
            {
                Content = label,
                IsChecked = row.Enabled,
                Foreground = FindResource("Text") as System.Windows.Media.Brush,
                Margin = new Thickness(4, 2, 4, 2),
                Tag = row
            };
            check.Checked += (_, _) => SetRowEnabled(row, true);
            check.Unchecked += (_, _) => SetRowEnabled(row, false);
            ResultsList.Items.Add(check);
        }
        UpdateSelectionHint();
    }

    private void SetRowEnabled(MatchRow row, bool enabled)
    {
        row.Enabled = enabled;
        UpdateSelectionHint();
    }

    private void UpdateSelectionHint()
    {
        if (ApplyButton is null) return;
        int selected = _rows.Count(r => r.Enabled);
        ApplyButton.IsEnabled = selected > 0;
        SelectionHintText.Text = _rows.Count == 0 ? "" : $"{selected} / {_rows.Count}";
    }

    private void Input_Changed(object sender, RoutedEventArgs e) => ScheduleSearch();
    private void PatternBox_TextChanged(object sender, TextChangedEventArgs e) => ScheduleSearch();
    private void EffectBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => ScheduleSearch();
    private void HidePreview_Changed(object sender, RoutedEventArgs e) => RebuildResults();

    private void Search_Click(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        if (_ocrResult is null) _ = RunOcrAsync();
        else RunSearch();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (MatchRow row in _rows) row.Enabled = true;
        RebuildResults();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (MatchRow row in _rows) row.Enabled = false;
        RebuildResults();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        List<RedactionMatch> selected = _rows.Where(r => r.Enabled).Select(r => r.Match).ToList();
        if (selected.Count == 0) return;
        _confirmed = selected;
        AnnotationRequest = new RedactionRequest
        {
            Effect = SelectedEffect(),
            PaddingPx = (int)Math.Round(PaddingSlider.Value),
            PixelSize = 16,
            BlurRadius = 18
        };
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
