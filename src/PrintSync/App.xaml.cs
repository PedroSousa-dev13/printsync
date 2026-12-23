using System.Windows;

namespace PrintSync;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows shutdown/logoff must not be blocked by close-to-tray.
        (MainWindow as MainWindow)?.PrepareForExit();
        base.OnSessionEnding(e);
    }
}
