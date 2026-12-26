using System.IO;

namespace PrintSync.Tests;

public sealed class UploadsMenuPlacementTests
{
    private static string SourceDir()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "PrintSync");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("src/PrintSync not found above the test output directory");
    }

    [Fact]
    public void RecentUploadsMenu_LivesInSettings_NotAsASidebarButton()
    {
        string main = File.ReadAllText(Path.Combine(SourceDir(), "MainWindow.xaml"));
        Assert.DoesNotContain("UploadsButton", main);
        Assert.DoesNotContain("Uploads_Click", main);

        string settings = File.ReadAllText(Path.Combine(SourceDir(), "Views", "SettingsWindow.xaml"));
        Assert.Contains("x:Name=\"UploadsHistoryButton\"", settings);
        Assert.Contains("Click=\"UploadsHistory_Click\"", settings);
        Assert.Contains("Settings_UploadsHistory", settings);
    }

    [Fact]
    public void MainWindow_WiresTheUploadsMenuIntoTheSettingsDialog()
    {
        string mainCode = File.ReadAllText(Path.Combine(SourceDir(), "MainWindow.xaml.cs"));
        Assert.Contains("dialog.ShowUploadsHistory = anchor => ShowUploadsMenu(anchor, dialog);", mainCode);
        Assert.Contains("BuildUploadsMenu(Window owner)", mainCode);

        string settingsCode = File.ReadAllText(Path.Combine(SourceDir(), "Views", "SettingsWindow.xaml.cs"));
        Assert.Contains("ShowUploadsHistory", settingsCode);
        Assert.Contains("UploadsHistoryButton", settingsCode);
    }
}
