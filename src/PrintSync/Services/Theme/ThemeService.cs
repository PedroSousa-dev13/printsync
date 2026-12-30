using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Drawing = System.Drawing;

namespace PrintSync.Services.Theme;

/// <summary>Immutable map of semantic brush keys to ARGB hex colors.</summary>
public sealed class ThemePalette
{
    private readonly Dictionary<string, string> _colors;

    public ThemePalette(Dictionary<string, string> colors) => _colors = colors;

    public IReadOnlyDictionary<string, string> Colors => _colors;

    public string? GetHex(string key) => _colors.TryGetValue(key, out string? hex) ? hex : null;

    public Drawing.Color GetDrawingColor(string key)
    {
        string hex = GetHex(key) ?? "#FF000000";
        return Drawing.Color.FromArgb(
            byte.Parse(hex[1..3], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(hex[3..5], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(hex[5..7], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(hex[7..9], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// Runtime theme engine: explicit Dark and Light modes use fixed palettes; System follows
/// Windows light/dark mode and accent color. High contrast uses Windows system colors.
/// Palette keys are applied to Application.Current.Resources so every {DynamicResource}
/// consumer updates live without restarting the app.
/// </summary>
public static class ThemeService
{
    public const string System = "system";
    public const string Dark = "dark";
    public const string Light = "light";
    public const string HighContrast = "high-contrast";

    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly Dictionary<string, string> DarkValues = new(StringComparer.Ordinal)
    {
        // Core palette (exact original values)
        ["Bg"] = "#FF0B0D12",
        ["Sidebar"] = "#FF0E1118",
        ["Surface"] = "#FF141821",
        ["SurfaceAlt"] = "#FF1A1F2B",
        ["Line"] = "#FF232A37",
        ["LineStrong"] = "#FF3A4356",
        ["Text"] = "#FFF2F1EC",
        ["Muted"] = "#FF8A93A3",
        ["Dim"] = "#FF858FA1",
        ["Accent"] = "#FFE8D8A6",
        ["AccentDeep"] = "#FFC6A15B",
        ["AccentSurface"] = "#FF2A2518",

        // Semantic surfaces & controls (Dark values match the original hardcoded colors)
        ["AccentForeground"] = "#FF15130C",
        ["PrimaryHover"] = "#FFF5E9C4",
        ["WindowButtonHover"] = "#FF1E2430",
        ["HoverSurface"] = "#FF1A1F2B",
        ["HoverBorder"] = "#FF3A4356",
        ["MenuHighlight"] = "#FF283143",
        ["MenuHighlightText"] = "#FFF2F1EC",
        ["SelectionBrush"] = "#55E8D8A6",
        ["InputBackground"] = "#FF0E1118",
        ["ComboBoxBackground"] = "#FF141821",
        ["SurfaceDeep"] = "#FF0A0C11",
        ["SurfaceEditor"] = "#FF14171F",
        ["SurfaceToolbar"] = "#FF0E1118",
        ["PanelBackground"] = "#FF151A24",
        ["ThumbHost"] = "#FF171C26",
        ["FooterDim"] = "#FF4E5768",
        ["CheckerLight"] = "#FF2A2E38",
        ["CheckerDark"] = "#FF454B58",
        ["EffectCheckerLight"] = "#FF333843",
        ["EffectCheckerDark"] = "#FF414752",
        ["Warning"] = "#FFE8A06A",
        ["Danger"] = "#FFE8B4B4",
        ["DangerBright"] = "#FFFF7777",
        ["ErrorBright"] = "#FFFF4D4D",
        ["SwatchWhite"] = "#FFFFFFFF",
        ["MagnifierMuted"] = "#FFB8BCC6",

        // Overlays (always dim/annotate the actual screen content regardless of theme)
        ["OverlayTransparent"] = "#01000000",
        ["OverlayDim"] = "#55000000",
        ["ShadowSoft"] = "#33000000",
        ["ShadowMedium"] = "#55000000",
        ["EyedropperBackdrop"] = "#FF000000",
        ["OverlayScrim"] = "#E60B0D12",
        ["OverlayScrimStrong"] = "#CC0B0D12",
        ["OverlayScrimSoft"] = "#F20B0D12",
        ["OverlayScrimToast"] = "#F20E1118",
        ["OverlayScrimPicker"] = "#F50E1118",
        ["OverlayScrimEditor"] = "#F2161820",
        ["EyedropperScrim"] = "#E60B0D12",
        ["OverlayBorderSubtle"] = "#33E8D8A6",
        ["OverlayBorderMedium"] = "#66E8D8A6",
        ["OverlayBorderStrong"] = "#99E8D8A6",
        ["OverlayFillAccent"] = "#22E8D8A6",
        ["OverlayFillAccentSoft"] = "#33E8D8A6"
    };

    private static readonly Dictionary<string, string> LightValues = new(StringComparer.Ordinal)
    {
        ["Bg"] = "#FFF5F6F8",
        ["Sidebar"] = "#FFFFFFFF",
        ["Surface"] = "#FFFFFFFF",
        ["SurfaceAlt"] = "#FFF0F2F5",
        ["Line"] = "#FFD8DCE3",
        ["LineStrong"] = "#FFB8C0CC",
        ["Text"] = "#FF181B20",
        ["Muted"] = "#FF5A6372",
        ["Dim"] = "#FF626E7D",
        ["Accent"] = "#FF875B10",
        ["AccentDeep"] = "#FF724909",
        ["AccentSurface"] = "#FFF7EEDD",

        ["AccentForeground"] = "#FFFFFFFF",
        ["PrimaryHover"] = "#FF724909",
        ["WindowButtonHover"] = "#FFE5E8EE",
        ["HoverSurface"] = "#FFE5E8EE",
        ["HoverBorder"] = "#FFB8C0CC",
        ["MenuHighlight"] = "#FFE5E8EE",
        ["MenuHighlightText"] = "#FF181B20",
        ["SelectionBrush"] = "#55A87520",
        ["InputBackground"] = "#FFFFFFFF",
        ["ComboBoxBackground"] = "#FFFFFFFF",
        ["SurfaceDeep"] = "#FFE9ECF1",
        ["SurfaceEditor"] = "#FFECEEF2",
        ["SurfaceToolbar"] = "#FFF0F2F5",
        ["PanelBackground"] = "#FFE9ECF1",
        ["ThumbHost"] = "#FFE5E8EE",
        ["FooterDim"] = "#FF6B7482",
        ["CheckerLight"] = "#FFC8CDD6",
        ["CheckerDark"] = "#FFE5E8EE",
        ["EffectCheckerLight"] = "#FFC8CDD6",
        ["EffectCheckerDark"] = "#FFE5E8EE",
        ["Warning"] = "#FF9A4B10",
        ["Danger"] = "#FFB42318",
        ["DangerBright"] = "#FFB42318",
        ["ErrorBright"] = "#FFD92D20",
        ["SwatchWhite"] = "#FFFFFFFF",
        ["MagnifierMuted"] = "#FF5A6372",

        ["OverlayTransparent"] = "#01000000",
        ["OverlayDim"] = "#55000000",
        ["ShadowSoft"] = "#33000000",
        ["ShadowMedium"] = "#55000000",
        ["EyedropperBackdrop"] = "#FF000000",
        ["OverlayScrim"] = "#E6F5F6F8",
        ["OverlayScrimStrong"] = "#CCF5F6F8",
        ["OverlayScrimSoft"] = "#F2F5F6F8",
        ["OverlayScrimToast"] = "#F2FFFFFF",
        ["OverlayScrimPicker"] = "#F5FFFFFF",
        ["OverlayScrimEditor"] = "#F2FFFFFF",
        ["EyedropperScrim"] = "#E6FFFFFF",
        ["OverlayBorderSubtle"] = "#33A87520",
        ["OverlayBorderMedium"] = "#66A87520",
        ["OverlayBorderStrong"] = "#99A87520",
        ["OverlayFillAccent"] = "#33A87520",
        ["OverlayFillAccentSoft"] = "#44A87520"
    };

    public static readonly ThemePalette DarkPalette = new(DarkValues);
    public static readonly ThemePalette LightPalette = new(LightValues);

    /// <summary>Resolves "system"/"dark"/"light" (invalid defaults to dark to preserve existing installs).</summary>
    public static string NormalizeTheme(string? value) =>
        string.Equals(value?.Trim(), System, StringComparison.OrdinalIgnoreCase) ? System
        : string.Equals(value?.Trim(), Light, StringComparison.OrdinalIgnoreCase) ? Light
        : Dark;

    /// <summary>Reads AppsUseLightTheme from HKCU; returns null when unavailable (fallback dark).</summary>
    public static int? ReadAppsUseLightTheme()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            object? value = key?.GetValue("AppsUseLightTheme");
            return value is int i ? i : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Resolves the light/dark base theme for a preference.</summary>
    public static string ResolveEffectiveTheme(string? uiTheme, int? appsUseLightTheme, bool highContrast)
    {
        string normalized = NormalizeTheme(uiTheme);
        if (highContrast) return Dark;
        if (normalized == System) return appsUseLightTheme == 1 ? Light : Dark;
        return normalized;
    }

    public static ThemePalette GetPalette(string effectiveTheme) =>
        string.Equals(effectiveTheme, Light, StringComparison.OrdinalIgnoreCase) ? LightPalette : DarkPalette;

    public static string CurrentEffectiveTheme { get; private set; } = Dark;

    public static ThemePalette CurrentPalette { get; private set; } = DarkPalette;

    /// <summary>Applies the palette to Application.Current.Resources (live DynamicResource refresh).</summary>
    public static void Apply(string? uiTheme, bool? highContrast = null, int? appsUseLightTheme = null)
    {
        bool hc = highContrast ?? SafeHighContrast();
        int? light = appsUseLightTheme ?? ReadAppsUseLightTheme();
        string effective = ResolveEffectiveTheme(uiTheme, light, hc);
        ThemePalette palette = GetPalette(effective);
        if (hc)
            palette = CreateHighContrastPalette(palette);
        else if (NormalizeTheme(uiTheme) == System)
            palette = ApplySystemAccent(palette);

        CurrentEffectiveTheme = hc ? HighContrast : effective;
        CurrentPalette = palette;

        Application? app = Application.Current;
        if (app is null) return;

        ApplyToResources(app.Resources, palette);
    }

    private static ThemePalette ApplySystemAccent(ThemePalette source)
    {
        Color accent;
        try { accent = SystemParameters.WindowGlassColor; }
        catch { return source; }
        if (accent.A < 128 || (accent.R == 0 && accent.G == 0 && accent.B == 0)) return source;
        return WithAccent(source, accent);
    }

    /// <summary>
    /// Derives the accent keys from one color. The accent is also used for text, so a color too
    /// close to the background is shifted just enough to stay readable (4.5:1).
    /// </summary>
    internal static ThemePalette WithAccent(ThemePalette source, Color accent)
    {
        var colors = source.Colors.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        bool dark = string.Equals(source.GetHex("Bg"), DarkPalette.GetHex("Bg"), StringComparison.OrdinalIgnoreCase);
        Color background = ParseColor(source.GetHex("Bg") ?? "#FF000000");
        accent = EnsureReadable(Color.FromRgb(accent.R, accent.G, accent.B), background, dark ? Colors.White : Colors.Black);
        // Preserve the label contrast as the button changes state.
        Color foreground = ContrastText(accent);
        Color toward = foreground == Colors.White ? Colors.Black : Colors.White;
        Color hover = Blend(accent, toward, 0.10);
        Color pressed = Blend(accent, toward, 0.18);
        Color accentSurface = Blend(background, accent, dark ? 0.18 : 0.10);

        colors["Accent"] = ToHex(accent);
        colors["AccentDeep"] = ToHex(pressed);
        colors["PrimaryHover"] = ToHex(hover);
        colors["AccentSurface"] = ToHex(accentSurface);
        colors["AccentForeground"] = ToHex(foreground);
        colors["SelectionBrush"] = ToHex(Color.FromArgb(0x55, accent.R, accent.G, accent.B));
        colors["OverlayBorderSubtle"] = ToHex(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
        colors["OverlayBorderMedium"] = ToHex(Color.FromArgb(0x66, accent.R, accent.G, accent.B));
        colors["OverlayBorderStrong"] = ToHex(Color.FromArgb(0x99, accent.R, accent.G, accent.B));
        colors["OverlayFillAccent"] = ToHex(Color.FromArgb(0x22, accent.R, accent.G, accent.B));
        colors["OverlayFillAccentSoft"] = ToHex(Color.FromArgb(0x33, accent.R, accent.G, accent.B));
        return new ThemePalette(colors);
    }

    private static ThemePalette CreateHighContrastPalette(ThemePalette source)
    {
        Color window = SystemColors.WindowColor;
        Color windowText = SystemColors.WindowTextColor;
        Color menu = SystemColors.MenuColor;
        Color grayText = SystemColors.GrayTextColor;
        Color highlight = SystemColors.HighlightColor;
        Color highlightText = SystemColors.HighlightTextColor;
        var colors = source.Colors.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        foreach (string key in new[] { "Bg", "Sidebar", "InputBackground", "SurfaceDeep", "SurfaceEditor", "SurfaceToolbar", "PanelBackground", "ThumbHost" })
            colors[key] = ToHex(window);
        colors["Surface"] = ToHex(menu);
        colors["OverlayScrimPicker"] = ToHex(menu);
        colors["OverlayScrimToast"] = ToHex(menu);
        colors["OverlayScrimEditor"] = ToHex(window);
        colors["SurfaceAlt"] = ToHex(window);
        colors["ComboBoxBackground"] = ToHex(window);
        colors["Text"] = ToHex(windowText);
        colors["Muted"] = ToHex(windowText);
        colors["Dim"] = ToHex(grayText);
        colors["FooterDim"] = ToHex(grayText);
        colors["Line"] = ToHex(grayText);
        colors["LineStrong"] = ToHex(windowText);
        colors["Accent"] = ToHex(highlight);
        colors["AccentDeep"] = ToHex(highlight);
        colors["AccentSurface"] = ToHex(window);
        colors["AccentForeground"] = ToHex(highlightText);
        colors["PrimaryHover"] = ToHex(highlight);
        colors["WindowButtonHover"] = ToHex(window);
        colors["HoverSurface"] = ToHex(window);
        colors["HoverBorder"] = ToHex(highlight);
        colors["MenuHighlight"] = ToHex(highlight);
        colors["MenuHighlightText"] = ToHex(highlightText);
        colors["SelectionBrush"] = ToHex(highlight);
        colors["Danger"] = ToHex(windowText);
        colors["DangerBright"] = ToHex(windowText);
        colors["ErrorBright"] = ToHex(windowText);
        colors["OverlayBorderSubtle"] = ToHex(Color.FromArgb(0x55, highlight.R, highlight.G, highlight.B));
        colors["OverlayBorderMedium"] = ToHex(Color.FromArgb(0x99, highlight.R, highlight.G, highlight.B));
        colors["OverlayBorderStrong"] = ToHex(highlight);
        colors["OverlayFillAccent"] = ToHex(Color.FromArgb(0x22, highlight.R, highlight.G, highlight.B));
        colors["OverlayFillAccentSoft"] = ToHex(Color.FromArgb(0x33, highlight.R, highlight.G, highlight.B));
        return new ThemePalette(colors);
    }

    private static Color Blend(Color baseColor, Color overlay, double amount) => Color.FromRgb(
        BlendChannel(baseColor.R, overlay.R, amount),
        BlendChannel(baseColor.G, overlay.G, amount),
        BlendChannel(baseColor.B, overlay.B, amount));

    private static byte BlendChannel(byte baseValue, byte overlayValue, double amount) =>
        (byte)Math.Clamp(Math.Round(baseValue + (overlayValue - baseValue) * amount), 0, 255);

    private static Color EnsureReadable(Color color, Color background, Color toward)
    {
        for (int step = 0; step < 20; step++)
        {
            Color candidate = Blend(color, toward, step * 0.05);
            if (ContrastRatio(candidate, background) >= 4.5) return candidate;
        }
        return toward;
    }

    private static Color ContrastText(Color background) =>
        ContrastRatio(Colors.Black, background) >= ContrastRatio(Colors.White, background) ? Colors.Black : Colors.White;

    /// <summary>WCAG contrast ratio between two opaque colors (1 to 21).</summary>
    internal static double ContrastRatio(Color a, Color b)
    {
        double first = RelativeLuminance(a), second = RelativeLuminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static string ToHex(Color color) =>
        $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>
    /// Applies a palette to a resource dictionary. Brushes declared in App.xaml are frozen by
    /// WPF's BAML loader, so a frozen brush is replaced once with an unfrozen one before any
    /// window is created; later theme switches mutate that same brush in place so both
    /// StaticResource and DynamicResource consumers follow the theme.
    /// </summary>
    internal static void ApplyToResources(ResourceDictionary resources, ThemePalette palette)
    {
        foreach ((string key, string hex) in palette.Colors)
        {
            Color color = ParseColor(hex);
            if (resources[key] is SolidColorBrush existing)
            {
                if (existing.IsFrozen)
                {
                    resources[key] = new SolidColorBrush(color);
                }
                else
                {
                    existing.Color = color;
                }
            }
            else
            {
                resources[key] = new SolidColorBrush(color);
            }
        }
    }

    public static Color ParseColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || (hex.Length != 7 && hex.Length != 9) || hex[0] != '#')
            return Colors.Black;
        string a = hex.Length == 9 ? hex[1..3] : "FF";
        string body = hex.Length == 9 ? hex[3..] : hex[1..];
        return Color.FromArgb(
            byte.Parse(a, NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(body[0..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(body[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(body[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static bool SafeHighContrast()
    {
        try { return SystemParameters.HighContrast; }
        catch { return false; }
    }
}
