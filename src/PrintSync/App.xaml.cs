using System.Windows;

namespace PrintSync;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    /// <summary>Set when launched with --minimized (e.g. from the Windows startup entry).</summary>
    public static bool StartMinimized { get; set; }

    /// <summary>Optional image path passed by the "Open with PrintSync" shell association.</summary>
    public static string? OpenFilePath { get; set; }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows shutdown/logoff must not be blocked by close-to-tray.
        (MainWindow as MainWindow)?.PrepareForExit();
        base.OnSessionEnding(e);
    }
}
