using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PrintSync.Services.Logging;

namespace PrintSync.Views;

public partial class ErrorDetailsWindow : Window
{
    public ErrorDetailsWindow(string details)
    {
        InitializeComponent();
        DetailsBox.Text = details;
        DetailsBox.CaretIndex = 0;
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Only drag from non-text areas so selecting log text still works.
        if (e.OriginalSource is not TextBoxBase)
        {
            try { DragMove(); } catch { }
        }
    }

    private void CopyDetails_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(DetailsBox.Text);
        }
        catch
        {
            // Clipboard may be briefly locked by another app.
        }
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppLog.LogDirectory);
            Process.Start("explorer.exe", $"\"{AppLog.LogDirectory}\"");
        }
        catch
        {
            // Best-effort shell launch.
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
