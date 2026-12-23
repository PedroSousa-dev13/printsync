using System.Windows;
using PrintSync.Services.Logging;

namespace PrintSync;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                AppLog.Error("Unhandled non-UI exception (IsTerminating=" + args.IsTerminating + ")", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Warn("Unobserved task exception", args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    private void OnDispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled UI exception", e.Exception);
        try
        {
            string details = $"PrintSync {Services.AppVersion.Current}\n{DateTimeOffset.Now:O}\n\n{e.Exception}";
            var window = new Views.ErrorDetailsWindow(details);
            window.ShowDialog();
        }
        catch (Exception dialogEx)
        {
            AppLog.Error("Failed to show ErrorDetailsWindow", dialogEx);
        }
        // Keep the screenshot app alive: transient IO/clipboard/parse glitches should not kill the tray session.
        e.Handled = true;
    }

    /// <summary>Set when launched with --minimized (e.g. from the Windows startup entry).</summary>
    public static bool StartMinimized { get; set; }

    /// <summary>Optional image path passed by the "Open with PrintSync" shell association.</summary>
    public static string? OpenFilePath { get; set; }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        AppLog.Info("Windows session ending; preparing for exit");
        // Windows shutdown/logoff must not be blocked by close-to-tray.
        (MainWindow as MainWindow)?.PrepareForExit();
        base.OnSessionEnding(e);
    }
}
