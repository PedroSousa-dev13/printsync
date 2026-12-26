using System.IO;
using System.Text.Json;
using PrintSync.Services;
using PrintSync.Services.Theme;

namespace PrintSync.Tests;

public sealed class M19ThemeTests
{
    [Theory]
    [InlineData("system", ThemeService.System)]
    [InlineData(" SYSTEM ", ThemeService.System)]
    [InlineData("dark", ThemeService.Dark)]
    [InlineData("light", ThemeService.Light)]
    [InlineData("LIGHT", ThemeService.Light)]
    [InlineData("", ThemeService.Dark)]
    [InlineData("bogus", ThemeService.Dark)]
    [InlineData(null, ThemeService.Dark)]
    public void NormalizeTheme_FallsBackToDark(string? input, string expected) =>
        Assert.Equal(expected, ThemeService.NormalizeTheme(input));

    [Theory]
    [InlineData("system", 1, false, ThemeService.Light)]
    [InlineData("system", 0, false, ThemeService.Dark)]
    [InlineData("system", null, false, ThemeService.Dark)]
    [InlineData("system", 1, true, ThemeService.Dark)]
    [InlineData("dark", 1, false, ThemeService.Dark)]
    [InlineData("light", 0, false, ThemeService.Light)]
    [InlineData("light", 0, true, ThemeService.Dark)]
    public void ResolveEffectiveTheme_RespectsSystemRegistryAndHighContrast(
        string uiTheme, int? appsUseLightTheme, bool highContrast, string expected) =>
        Assert.Equal(expected, ThemeService.ResolveEffectiveTheme(uiTheme, appsUseLightTheme, highContrast));

    [Fact]
    public void Palettes_ShareAllKeysAndPreserveDarkOriginals()
    {
        Assert.Equal(ThemeService.DarkPalette.Colors.Keys.OrderBy(k => k),
            ThemeService.LightPalette.Colors.Keys.OrderBy(k => k));

        Assert.Equal("#FF0B0D12", ThemeService.DarkPalette.GetHex("Bg"));
        Assert.Equal("#FFE8D8A6", ThemeService.DarkPalette.GetHex("Accent"));
        Assert.Equal("#FF15130C", ThemeService.DarkPalette.GetHex("AccentForeground"));

        // Light theme must be readable on light surfaces.
        Assert.Equal("#FFF5F6F8", ThemeService.LightPalette.GetHex("Bg"));
        Assert.Equal("#FF181B20", ThemeService.LightPalette.GetHex("Text"));
        Assert.Equal("#FFFFFFFF", ThemeService.LightPalette.GetHex("AccentForeground"));

        // Every palette value is a valid #AARRGGBB ARGB hex; overlay/selection/scrim
        // keys intentionally carry semi-transparent alphas, so only core UI keys are opaque.
        foreach (string hex in ThemeService.LightPalette.Colors.Values)
        {
            Assert.StartsWith("#", hex);
            Assert.Equal(9, hex.Length);
            Assert.All(hex[1..], c => Assert.Contains(c, "0123456789ABCDEFabcdef"));
        }

        foreach (string opaqueKey in new[] { "Bg", "Sidebar", "Surface", "Text", "Muted", "Accent", "AccentForeground", "InputBackground" })
        {
            Assert.StartsWith("#FF", ThemeService.LightPalette.GetHex(opaqueKey));
        }
    }

    [Fact]
    public void ParseColor_HandlesAlphaAndOpaqueHex()
    {
        var accent = ThemeService.ParseColor("#FFE8D8A6");
        Assert.Equal((byte)255, accent.A);
        Assert.Equal((byte)0xE8, accent.R);
        Assert.Equal((byte)0xD8, accent.G);
        Assert.Equal((byte)0xA6, accent.B);

        var tint = ThemeService.ParseColor("#33E8D8A6");
        Assert.Equal((byte)0x33, tint.A);

        var opaqueSixDigit = ThemeService.ParseColor("#E8D8A6");
        Assert.Equal((byte)255, opaqueSixDigit.A);
        Assert.Equal((byte)0xE8, opaqueSixDigit.R);

        // Invalid input falls back to opaque black so a malformed key never paints an invisible element.
        Assert.Equal(System.Windows.Media.Colors.Black, ThemeService.ParseColor("not-a-color"));
    }

    [Fact]
    public void AppSettings_UiThemeAndHotkeysEnabled_RoundTripAndNormalize()
    {
        var settings = new AppSettings { UiTheme = ThemeService.Light, HotkeysEnabled = false };
        string json = JsonSerializer.Serialize(settings);
        Assert.Contains("\"UiTheme\":\"light\"", json);
        Assert.Contains("\"HotkeysEnabled\":false", json);

        string dir = Path.Combine(Path.GetTempPath(), "PrintSync-Theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, json.Replace("\"light\"", "\"weird\""));
            AppSettings loaded = AppSettings.Load(path);
            Assert.Equal(ThemeService.Dark, loaded.UiTheme);
            Assert.False(loaded.HotkeysEnabled);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ApplyToResources_ReplacesFrozenBrushAndMutatesUnfrozenBrushInPlace()
    {
        var resources = new System.Windows.ResourceDictionary();
        // Mimic App.xaml where the BAML loader freezes declared SolidColorBrush resources.
        var frozen = new System.Windows.Media.SolidColorBrush(
            ThemeService.ParseColor(ThemeService.DarkPalette.GetHex("Bg")!));
        frozen.Freeze();
        resources["Bg"] = frozen;
        var unfrozen = new System.Windows.Media.SolidColorBrush(
            ThemeService.ParseColor(ThemeService.DarkPalette.GetHex("Sidebar")!));
        resources["Sidebar"] = unfrozen;

        ThemeService.ApplyToResources(resources, ThemeService.LightPalette);

        var bg = Assert.IsType<System.Windows.Media.SolidColorBrush>(resources["Bg"]);
        Assert.False(bg.IsFrozen);
        Assert.Equal(ThemeService.ParseColor(ThemeService.LightPalette.GetHex("Bg")!), bg.Color);
        Assert.Same(unfrozen, resources["Sidebar"]);
        Assert.Equal(ThemeService.ParseColor(ThemeService.LightPalette.GetHex("Sidebar")!), unfrozen.Color);

        // A second switch mutates the same unfrozen instances in place.
        ThemeService.ApplyToResources(resources, ThemeService.DarkPalette);
        Assert.Same(bg, resources["Bg"]);
        Assert.Equal(ThemeService.ParseColor(ThemeService.DarkPalette.GetHex("Bg")!), bg.Color);
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, 0, 0, 1920, 1080)]
    [InlineData(1920, 0, 2560, 1440, 1920, 0, 2560, 1440)]
    [InlineData(0, 0, 1920, 1080, 0, 32, 1920, 1048)]
    [InlineData(64, 0, 1984, 1080, 64, 0, 1920, 1080)]
    public void MaximizeBounds_RelativeToMonitorOrigin(int mLeft, int mTop, int mRight, int mBottom,
        int wLeft, int wTop, int wRight, int wBottom)
    {
        var bounds = PrintSync.Services.WorkAreaMaximizer.MaximizedBounds(
            new PrintSync.Services.WorkAreaMaximizer.NativeRect(mLeft, mTop, mRight, mBottom),
            new PrintSync.Services.WorkAreaMaximizer.NativeRect(wLeft, wTop, wRight, wBottom));

        Assert.Equal(wLeft - mLeft, bounds.X);
        Assert.Equal(wTop - mTop, bounds.Y);
        Assert.Equal(wRight - wLeft, bounds.Width);
        Assert.Equal(wBottom - wTop, bounds.Height);
    }

}
