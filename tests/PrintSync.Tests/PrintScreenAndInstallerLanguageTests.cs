using System.IO;
using PrintSync.Services;
using PrintSync.Services.Localization;

namespace PrintSync.Tests;

[Collection("LocalizerState")]
public sealed class PrintScreenAndInstallerLanguageTests
{
    [Fact]
    public void PlainPrintScreen_TriggersOnceAndSwallowsDownRepeatAndUp()
    {
        var filter = new PrintScreenKeyFilter();

        Assert.Equal(PrintScreenFilterResult.SwallowAndTrigger,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: false));
        Assert.True(filter.KeyHeld);

        // Auto-repeat while held must not start a second capture.
        Assert.Equal(PrintScreenFilterResult.Swallow,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: false));
        Assert.Equal(PrintScreenFilterResult.Swallow,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: false));

        Assert.Equal(PrintScreenFilterResult.Swallow,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: false, modifiersHeld: false));
        Assert.False(filter.KeyHeld);

        // Next physical press triggers again.
        Assert.Equal(PrintScreenFilterResult.SwallowAndTrigger,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: false));
    }

    [Fact]
    public void ChordedPrintScreen_PassesThroughSoGreenshotAndWindowsKeepTheirShortcuts()
    {
        // Native side aggregates Ctrl/Alt/Shift/Win into modifiersHeld; any of them held = true.
        var filter = new PrintScreenKeyFilter();
        Assert.Equal(PrintScreenFilterResult.PassThrough,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: true));
        Assert.Equal(PrintScreenFilterResult.PassThrough,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: false, modifiersHeld: true));
    }

    [Fact]
    public void ChordStartedPress_ReleasingModifierMidHold_DoesNotTriggerOrSwallow()
    {
        var filter = new PrintScreenKeyFilter();

        Assert.Equal(PrintScreenFilterResult.PassThrough,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: true));
        Assert.Equal(PrintScreenFilterResult.PassThrough,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: false));
        Assert.Equal(PrintScreenFilterResult.PassThrough,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: false, modifiersHeld: false));

        // Once released, a fresh plain press works normally.
        Assert.Equal(PrintScreenFilterResult.SwallowAndTrigger,
            filter.Process(PrintScreenKeyFilter.VkSnapshot, isKeyDown: true, modifiersHeld: false));
        filter.Reset();
        Assert.False(filter.KeyHeld);
        Assert.False(filter.SwallowingCurrentPress);
    }

    [Fact]
    public void NonPrintScreenKeys_AlwaysPassThrough()
    {
        var filter = new PrintScreenKeyFilter();
        Assert.Equal(PrintScreenFilterResult.PassThrough, filter.Process(0x53, true, false));
        Assert.Equal(PrintScreenFilterResult.PassThrough, filter.Process(0x53, false, false));
    }

    [Fact]
    public void PrintScreenKeyHook_CanStartAndStopOnRealWindows()
    {
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        using var hook = new PrintScreenKeyHook(dispatcher, () => { });
        Assert.False(hook.IsActive);
        Assert.True(hook.Start(), "WH_KEYBOARD_LL installation should succeed on Windows");
        Assert.True(hook.IsActive);
        Assert.True(hook.Start(), "Second Start must be idempotent");
        hook.Stop();
        Assert.False(hook.IsActive);
        hook.Stop(); // double stop safe
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();

    [Fact]
    public void SystemLanguage_ResolvesFromOsUiLanguage_NotMutatedThreadCulture()
    {
        Assert.Equal(Localizer.Portuguese, Localizer.ResolveLanguage("system", "pt"));
        Assert.Equal(Localizer.English, Localizer.ResolveLanguage("system", "en"));
        Assert.Equal(Localizer.English, Localizer.ResolveLanguage("system", "fr"));
        Assert.Equal(Localizer.Portuguese, Localizer.ResolveLanguage("pt-PT", "en"));
        Assert.Equal(Localizer.English, Localizer.ResolveLanguage("en", "pt"));

        ushort primaryLangId = (ushort)(GetUserDefaultUILanguage() & 0x3FF);
        string osTwoLetter = new System.Globalization.CultureInfo(primaryLangId).TwoLetterISOLanguageName;
        string expectedOs = osTwoLetter == "pt" ? Localizer.Portuguese : Localizer.English;

        var loc = Localizer.Instance;
        try
        {
            // Regression: switching to English mutates CultureInfo.CurrentUICulture to "en".
            // "system" must STILL resolve from the OS user UI language afterwards.
            loc.SetLanguagePreference(Localizer.English);
            Assert.Equal("en", System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);

            loc.SetLanguagePreference(Localizer.SystemPreference);
            Assert.Equal(expectedOs, loc.CurrentLanguage);
        }
        finally
        {
            loc.SetLanguagePreference(Localizer.SystemPreference);
        }
    }

    [Theory]
    [InlineData("portuguese", "pt-PT")]
    [InlineData("Portuguese", "pt-PT")]
    [InlineData("english", "en")]
    [InlineData("EN", "en")]
    [InlineData("french", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void MapInstallerLanguage_MapsInnoNames(string? input, string? expected) =>
        Assert.Equal(expected, AppSettings.MapInstallerLanguage(input));

    [Theory]
    [InlineData("system", false, "portuguese", "pt-PT")]
    [InlineData("system", true, "portuguese", "pt-PT")]
    [InlineData("system", true, "english", "en")]
    [InlineData("system", false, "english", "en")]
    [InlineData("en", true, "portuguese", "en")]          // explicit user choice survives reinstall
    [InlineData("pt-PT", true, "english", "pt-PT")]       // explicit user choice survives reinstall
    [InlineData("system", true, "unknown", "system")]     // no installer hint keeps system
    [InlineData("system", false, null, "system")]
    public void ResolveInitialLanguagePreference_PreservesExplicitChoices(
        string current, bool fileExisted, string? installerLang, string expected) =>
        Assert.Equal(expected, AppSettings.ResolveInitialLanguagePreference(current, fileExisted, installerLang));

    [Fact]
    public void Load_WithExplicitPath_NeverTouchesInstallerRegistryOrWritesFile()
    {
        string tempFile = Path.Combine(Path.GetTempPath(), "printsync-test-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            AppSettings loaded = AppSettings.Load(tempFile);
            Assert.Equal("system", loaded.Language);
            Assert.False(File.Exists(tempFile), "Load with explicit path must not create settings.json");
        }
        finally
        {
            string? dir = Path.GetDirectoryName(tempFile);
            if (dir is not null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
