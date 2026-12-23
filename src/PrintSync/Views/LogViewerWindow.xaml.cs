using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using PrintSync.Services.Logging;

namespace PrintSync.Views;

public partial class LogViewerWindow : Window
{
    private readonly DispatcherTimer _timer;

    public LogViewerWindow()
    {
        InitializeComponent();
        FolderText.Text = AppLog.LogDirectory;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) =>
        {
            if (AutoRefreshBox.IsChecked == true) RefreshLog();
        };
        Loaded += (_, _) =>
        {
            RefreshLog();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private void RefreshLog()
    {
        var lines = AppLog.ReadRecentLines(1500, string.IsNullOrWhiteSpace(FilterBox.Text) ? null : FilterBox.Text.Trim());
        string content = string.Join(Environment.NewLine, lines);
        bool atBottom = LogText.VerticalOffset >= Math.Max(0, LogText.ExtentHeight - LogText.ViewportHeight - 20);
        LogText.Text = content;
        if (atBottom || lines.Count == 0) LogText.ScrollToEnd();
    }

    private void FilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => RefreshLog();
    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshLog();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            Process.Start("explorer.exe", $"\"{AppLog.LogDirectory}\"");
        }
        catch { }
    }

    private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        try { DragMove(); } catch { }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
