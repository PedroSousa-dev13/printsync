using System.Text.RegularExpressions;
using PrintSync.Services.Localization;

namespace PrintSync.Tests;

public sealed class LocalizationTests
{
    [Fact]
    public void EnglishAndPortugueseHaveIdenticalKeySets()
    {
        var en = Localizer.KeysForTests(Localizer.English).ToHashSet();
        var pt = Localizer.KeysForTests(Localizer.Portuguese).ToHashSet();
        Assert.Equal(en, pt);
        Assert.NotEmpty(en);
    }

    [Fact]
    public void PlaceholdersMatchBetweenLanguages()
    {
        var pattern = new Regex(@"\{\d+\}", RegexOptions.Compiled);
        foreach (string key in Localizer.KeysForTests(Localizer.English))
        {
            string en = Localizer.ValuesForTests(Localizer.English, key).Single();
            string pt = Localizer.ValuesForTests(Localizer.Portuguese, key).Single();
            Assert.False(string.IsNullOrWhiteSpace(en), $"Empty EN string for {key}");
            Assert.False(string.IsNullOrWhiteSpace(pt), $"Empty PT string for {key}");
            Assert.Equal(
                pattern.Matches(en).Select(m => m.Value).OrderBy(x => x).ToArray(),
                pattern.Matches(pt).Select(m => m.Value).OrderBy(x => x).ToArray());
        }
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("pt-PT", "pt-PT")]
    [InlineData("fr", "system")]
    [InlineData(null, "system")]
    [InlineData("", "system")]
    public void NormalizePreferenceHandlesUnknownValues(string? input, string expected)
    {
        Assert.Equal(expected, Localizer.NormalizePreference(input));
    }

    [Fact]
    public void SwitchingLanguageUpdatesIndexerAndFormats()
    {
        var loc = Localizer.Instance;
        try
        {
            int notifications = 0;
            void Handler(object? s, System.ComponentModel.PropertyChangedEventArgs e) => notifications++;

            loc.PropertyChanged += Handler;
            loc.SetLanguagePreference("pt-PT");
            Assert.Equal("Definições", loc["Settings_Title"]);
            Assert.Equal("Atraso: 5 s", loc.Format("Delay_Value", "5 s"));

            loc.SetLanguagePreference("en");
            Assert.Equal("Settings", loc["Settings_Title"]);
            Assert.True(notifications >= 2);
            loc.PropertyChanged -= Handler;
        }
        finally
        {
            loc.SetLanguagePreference(Localizer.SystemPreference);
        }
    }

    [Fact]
    public void UnknownKeyFallsBackToKeyName()
    {
        Assert.Equal("__missing_key__", Localizer.Instance.Get("__missing_key__"));
    }
}
