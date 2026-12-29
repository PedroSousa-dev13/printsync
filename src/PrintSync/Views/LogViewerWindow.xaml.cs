using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using PrintSync.Services.Logging;

namespace PrintSync.Views;

public partial class LogViewerWindow : Window
{
    private readonly DispatcherTimer _timer;
    private int _refreshVersion;
    private bool _closed;
    private bool _refreshRunning;
    private bool _refreshPending;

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
        Closed += (_, _) =>
        {
            _closed = true;
            _timer.Stop();
        };
    }

    private void RefreshLog()
    {
        if (_closed) return;
        int version = ++_refreshVersion;
        if (_refreshRunning)
        {
            _refreshPending = true;
            return;
        }
        string? filter = string.IsNullOrWhiteSpace(FilterBox.Text) ? null : FilterBox.Text.Trim();
        _ = RefreshLogAsync(version, filter);
    }

    private async Task RefreshLogAsync(int version, string? filter)
    {
        _refreshRunning = true;
        try
        {
            var lines = await Task.Run(() => AppLog.ReadRecentLines(1500, filter));
            if (_closed || version != _refreshVersion) return;
            string content = string.Join(Environment.NewLine, lines);
            bool atBottom = LogText.VerticalOffset >= Math.Max(0, LogText.ExtentHeight - LogText.ViewportHeight - 20);
            LogText.Text = content;
            if (atBottom || lines.Count == 0) LogText.ScrollToEnd();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not refresh the log viewer", ex);
        }
        finally
        {
            _refreshRunning = false;
            if (_refreshPending && !_closed)
            {
                _refreshPending = false;
                RefreshLog();
            }
        }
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
        catch (Exception ex) { AppLog.Warn("Could not open the logs folder in Explorer", ex); }
    }

    private void Header_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        try { DragMove(); } catch { }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
