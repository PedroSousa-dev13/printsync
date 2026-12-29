using System.IO;
using PrintSync.Services;

namespace PrintSync.Tests;

public sealed class StartupPreferenceTests
{
    [Fact]
    public void NewSettings_DefaultToRunAtWindowsStartup()
    {
        var settings = new AppSettings();
        Assert.True(settings.RunAtStartup);
    }

    [Fact]
    public void Load_LegacySettingsWithoutStartupField_DefaultsToEnabled()
    {
        string dir = Path.Combine(Path.GetTempPath(), "printsync-startup-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, "settings.json");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(file, "{\"DelaySeconds\": 2}");
            AppSettings loaded = AppSettings.Load(file);
            Assert.True(loaded.RunAtStartup);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SaveAndLoad_PreservesDisabledStartupPreference()
    {
        string dir = Path.Combine(Path.GetTempPath(), "printsync-startup-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, "settings.json");
        try
        {
            var settings = new AppSettings { RunAtStartup = false };
            settings.Save(file);
            AppSettings loaded = AppSettings.Load(file);
            Assert.False(loaded.RunAtStartup);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
