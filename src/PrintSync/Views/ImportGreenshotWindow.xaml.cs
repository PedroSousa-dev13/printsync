using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using PrintSync.Services;
using PrintSync.Services.GreenshotImport;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Views;

/// <summary>
/// Preview and confirmation dialog for importing a user's Greenshot.ini. Shows before -> after values,
/// ignored IEHotkey warning, filename preview and a confirmed, graceful CloseMainWindow button for
/// a running Greenshot instance (never Kill(), never touches registry/startup).
/// </summary>
public partial class ImportGreenshotWindow : Window
{
    private readonly AppSettings _currentSettings;
    private GreenshotImportPreview? _preview;

    public GreenshotImportPreview? PreviewResult { get; private set; }

    public ImportGreenshotWindow(AppSettings currentSettings)
    {
        InitializeComponent();
        _currentSettings = currentSettings;
        PathBox.Text = GreenshotImportPreview.DefaultIniPath;
        PathBox.TextChanged += (_, _) => RefreshPreview();
        Loaded += (_, _) => RefreshPreview();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void RefreshPreview()
    {
        if (SummaryList is null) return;
        var loc = Localizer.Instance;
        string path = PathBox.Text.Trim();
        SummaryList.Items.Clear();
        _preview = null;
        ImportButton.IsEnabled = false;

        if (!File.Exists(path))
        {
            ErrorText.Text = loc.Format("Import_ErrorFileNotFound", path);
            ErrorText.Visibility = Visibility.Visible;
            WarningsText.Visibility = Visibility.Collapsed;
            GreenshotRunningPanel.Visibility = GreenshotImportPreview.IsGreenshotRunning() ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        try
        {
            _preview = GreenshotImportPreview.FromFile(path, _currentSettings);
            ErrorText.Visibility = Visibility.Collapsed;
            ImportButton.IsEnabled = true;

            foreach (string line in _preview.BuildSummaryLines(_currentSettings))
                SummaryList.Items.Add(line);

            SampleText.Text = loc.Format("Import_SampleLabel", _preview.BuildSampleFileName());

            var warnings = new List<string>();
            if (_preview.HasIgnoredIeHotkey)
                warnings.Add(loc.Format("Import_WarnIeHotkey", _preview.IgnoredIeHotkeyValue));
            warnings.AddRange(_preview.Notes);

            WarningsText.Text = string.Join("\n", warnings);
            WarningsText.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            GreenshotRunningPanel.Visibility = (_preview.GreenshotRunning || GreenshotImportPreview.IsGreenshotRunning())
                ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ErrorText.Text = loc.Format("Import_ErrorReadFailed", ex.Message);
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Localizer.Instance.Get("Settings_ImportGreenshot"),
            Filter = "Greenshot.ini (*.ini)|*.ini|All files (*.*)|*.*",
            FileName = "Greenshot.ini"
        };
        string defaultDir = Path.GetDirectoryName(GreenshotImportPreview.DefaultIniPath) ?? "";
        if (Directory.Exists(defaultDir)) dialog.InitialDirectory = defaultDir;
        if (dialog.ShowDialog(this) == true) PathBox.Text = dialog.FileName;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshPreview();

    private async void CloseGreenshot_Click(object sender, RoutedEventArgs e)
    {
        var loc = Localizer.Instance;
        // Explicit confirmation required — this affects another running application.
        MessageBoxResult confirm = MessageBox.Show(
            this,
            loc.Get("Import_CloseGreenshotConfirm"),
            loc.Get("Settings_ImportGreenshot"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        Process[] processes = Array.Empty<Process>();
        try
        {
            processes = Process.GetProcessesByName("Greenshot");
            foreach (Process p in processes)
            {
                try
                {
                    AppLog.Info($"User confirmed graceful Greenshot close for this session (PID {p.Id}) via CloseMainWindow().");
                    p.CloseMainWindow();
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"CloseMainWindow on Greenshot PID {p.Id} failed: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to enumerate Greenshot processes: " + ex.Message);
        }

        // Wait up to 5 seconds without blocking UI thread.
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        bool anyAlive = true;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            anyAlive = false;
            foreach (Process p in processes)
            {
                try { if (!p.HasExited) anyAlive = true; }
                catch (Exception ex) { AppLog.Warn($"Could not query Greenshot PID {p.Id} state: {ex.Message}"); }
            }
            if (!anyAlive) break;
        }

        foreach (Process p in processes)
        {
            try { p.Dispose(); }
            catch (Exception ex) { AppLog.Warn($"Could not dispose Greenshot process handle: {ex.Message}"); }
        }

        if (anyAlive && GreenshotImportPreview.IsGreenshotRunning())
        {
            MessageBox.Show(
                this,
                loc.Get("Import_GreenshotStillRunning"),
                loc.Get("Settings_ImportGreenshot"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        RefreshPreview();
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null) return;
        PreviewResult = _preview;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
