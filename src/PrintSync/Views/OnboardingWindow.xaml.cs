using System.Windows;
using PrintSync.Services;
using PrintSync.Services.Localization;

namespace PrintSync.Views;

/// <summary>First-run welcome guide: language choice, hotkeys, local-first privacy note and optional Print Screen takeover.</summary>
public partial class OnboardingWindow : Window
{
    public string SelectedLanguage { get; private set; }
    public bool UsePrintScreen { get; private set; }

    public OnboardingWindow(string languagePreference, bool usePrintScreen, HotkeySettings? hotkeys = null)
    {
        SelectedLanguage = Localizer.NormalizePreference(languagePreference);
        UsePrintScreen = usePrintScreen;

        InitializeComponent();
        LangSystem.IsChecked = SelectedLanguage == Localizer.SystemPreference;
        LangEn.IsChecked = SelectedLanguage == Localizer.English;
        LangPt.IsChecked = SelectedLanguage == Localizer.Portuguese;
        PrintScreenCheck.IsChecked = usePrintScreen;

        var (region, full, window) = (hotkeys ?? new HotkeySettings()).Resolve();
        RegionHotkeyText.Text = region.ToString();
        FullHotkeyText.Text = full.ToString();
        WindowHotkeyText.Text = window.ToString();
    }

    private void Language_Checked(object sender, RoutedEventArgs e)
    {
        string selected = ReferenceEquals(sender, LangEn) ? Localizer.English
            : ReferenceEquals(sender, LangPt) ? Localizer.Portuguese
            : Localizer.SystemPreference;

        SelectedLanguage = selected;
        Localizer.Instance.SetLanguagePreference(selected);
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        UsePrintScreen = PrintScreenCheck.IsChecked == true;
        DialogResult = true;
    }
}
