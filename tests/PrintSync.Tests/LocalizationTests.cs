using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using PrintSync.Services;
using PrintSync.Services.Editor;
using PrintSync.Services.Integrations;
using PrintSync.Services.Localization;

namespace PrintSync.Tests;

[CollectionDefinition("LocalizerState", DisableParallelization = true)]
public sealed class LocalizerStateCollection;

[Collection("LocalizerState")]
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

    [Fact]
    public async Task UserFacingErrorsAreLocalizedInPortuguese()
    {
        var loc = Localizer.Instance;
        try
        {
            loc.SetLanguagePreference(Localizer.Portuguese);

            string missingProject = Path.Combine(Path.GetTempPath(), "printsync-missing-" + Guid.NewGuid().ToString("N") + ".psproj");
            FileNotFoundException projectEx = Assert.Throws<FileNotFoundException>(() => ProjectFileService.Load(missingProject));
            Assert.Equal(loc.Get("Project_Error_NotFound"), projectEx.Message);

            string missingTemplate = Path.Combine(Path.GetTempPath(), "printsync-missing-" + Guid.NewGuid().ToString("N") + ".pstemplate");
            FileNotFoundException templateEx = Assert.Throws<FileNotFoundException>(() => AnnotationTemplateService.Load(missingTemplate));
            Assert.Equal(loc.Get("Template_Error_NotFound"), templateEx.Message);

            InvalidDataException nameEx = Assert.Throws<InvalidDataException>(() => AnnotationTemplateService.Save("", 1, 1, []));
            Assert.Equal(loc.Get("Template_Error_NameRequired"), nameEx.Message);

            using var source = new Bitmap(30, 30);
            using var document = new EditorDocument(source);
            var noKey = new Annotation { Kind = AnnotationKind.Image, ImageKey = null, Width = 10, Height = 10 };
            InvalidDataException keyEx = Assert.Throws<InvalidDataException>(() => document.AddAnnotationsWithImages([noKey], new Dictionary<string, byte[]>()));
            Assert.Equal(loc.Get("Editor_Error_AnnotationImageKeyMissing"), keyEx.Message);

            var missingKey = new Annotation { Kind = AnnotationKind.Image, ImageKey = Guid.NewGuid().ToString("D"), Width = 10, Height = 10 };
            InvalidDataException imageEx = Assert.Throws<InvalidDataException>(() => document.AddAnnotationsWithImages([missingKey], new Dictionary<string, byte[]>()));
            Assert.Equal(loc.Get("Editor_Error_AnnotationImageMissing"), imageEx.Message);

            var runner = new ProcessRunner();
            InvalidOperationException shellEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunAsync(new ProcessRunRequest { ExecutablePath = "cmd.exe" }));
            Assert.Equal(loc.Get("Error_ShellInterpreterBlocked"), shellEx.Message);
        }
        finally
        {
            loc.SetLanguagePreference(Localizer.SystemPreference);
        }
    }

    [Fact]
    public void AllXamlLocKeysExistInBothLanguages()
    {
        // Walk from the test assembly (tests/PrintSync.Tests/bin/.../net10.0-windows...) up to the repo root.
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        string? viewsDir = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "PrintSync", "Views");
            if (Directory.Exists(candidate)) { viewsDir = candidate; break; }
            dir = dir.Parent;
        }
        Assert.NotNull(viewsDir);
        string root = Path.GetDirectoryName(viewsDir)!;

        var keyPattern = new Regex(@"\{local:Loc\s+([A-Za-z0-9_]+)\}", RegexOptions.Compiled);
        var en = Localizer.KeysForTests(Localizer.English).ToHashSet();
        var pt = Localizer.KeysForTests(Localizer.Portuguese).ToHashSet();
        int found = 0;
        foreach (string file in Directory.EnumerateFiles(viewsDir, "*.xaml")
                     .Concat(new[] { Path.Combine(root, "MainWindow.xaml") }))
        {
            foreach (Match match in keyPattern.Matches(File.ReadAllText(file)))
            {
                found++;
                string key = match.Groups[1].Value;
                Assert.Contains(key, en);
                Assert.Contains(key, pt);
            }
        }
        Assert.True(found > 50, $"Expected to find many Loc keys in XAML, found {found}.");
    }

    [Fact]
    public void AllCodeBehindLocKeysExistInBothLanguages()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        string? srcDir = null;
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "PrintSync");
            if (Directory.Exists(candidate)) { srcDir = candidate; break; }
            dir = dir.Parent;
        }
        Assert.NotNull(srcDir);

        var keyPattern = new Regex(
            @"\b(?:Loc|loc|Localizer\.Instance)\.(?:Get|Format)\(\s*""([A-Za-z0-9_]+)""|\bLoc\[\s*""([A-Za-z0-9_]+)""\s*\]",
            RegexOptions.Compiled);
        var en = Localizer.KeysForTests(Localizer.English).ToHashSet();
        var pt = Localizer.KeysForTests(Localizer.Portuguese).ToHashSet();
        int found = 0;
        foreach (string file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;

            string text = File.ReadAllText(file);
            foreach (Match match in keyPattern.Matches(text))
            {
                string key = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                found++;
                Assert.True(en.Contains(key), $"Missing EN localization key '{key}' used in {Path.GetFileName(file)}");
                Assert.True(pt.Contains(key), $"Missing PT localization key '{key}' used in {Path.GetFileName(file)}");
            }
        }
        Assert.True(found > 80, $"Expected to find many Loc.Get/Format keys in C#, found {found}.");
    }
}
