using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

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
/// Runtime theme engine: Dark keeps the exact original PrintSync pixel values; Light is a sober
/// high-contrast palette. Palette keys are applied to Application.Current.Resources so every
/// {DynamicResource} consumer updates live without restarting the app.
/// </summary>
public static class ThemeService
{
    public const string System = "system";
    public const string Dark = "dark";
    public const string Light = "light";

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
        ["Dim"] = "#FF5A6375",
        ["Accent"] = "#FFE8D8A6",
        ["AccentDeep"] = "#FFC6A15B",
        ["AccentSurface"] = "#FF2A2518",

        // Semantic surfaces & controls (Dark values match the original hardcoded colors)
        ["AccentForeground"] = "#FF15130C",
        ["PrimaryHover"] = "#FFF5E9C4",
        ["WindowButtonHover"] = "#FF1E2430",
        ["HoverSurface"] = "#FF1A1F2B",
        ["HoverBorder"] = "#FF3A4356",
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
        ["Dim"] = "#FF737D8C",
        ["Accent"] = "#FFA87520",
        ["AccentDeep"] = "#FF8A5E15",
        ["AccentSurface"] = "#FFF7EEDD",

        ["AccentForeground"] = "#FFFFFFFF",
        ["PrimaryHover"] = "#FF8A5E15",
        ["WindowButtonHover"] = "#FFE5E8EE",
        ["HoverSurface"] = "#FFE5E8EE",
        ["HoverBorder"] = "#FFB8C0CC",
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

    /// <summary>Resolves the concrete theme for a setting; high contrast forces dark for predictable system control colors.</summary>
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
        CurrentEffectiveTheme = effective;
        CurrentPalette = palette;

        Application? app = Application.Current;
        if (app is null) return;

        ApplyToResources(app.Resources, palette);
    }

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

    /// <summary>Applies the current palette to a WinForms context menu (tray and in-app menus).</summary>
    public static void ApplyToMenu(Forms.ContextMenuStrip menu)
    {
        menu.Renderer = new Forms.ToolStripProfessionalRenderer(new PaletteColorTable(CurrentPalette))
        {
            RoundedEdges = false
        };
        menu.BackColor = CurrentPalette.GetDrawingColor("Surface");
        menu.ForeColor = CurrentPalette.GetDrawingColor("Text");
    }

    private static bool SafeHighContrast()
    {
        try { return SystemParameters.HighContrast; }
        catch { return false; }
    }

    private sealed class PaletteColorTable(ThemePalette palette) : Forms.ProfessionalColorTable
    {
        public override Drawing.Color ToolStripDropDownBackground => palette.GetDrawingColor("Surface");
        public override Drawing.Color ImageMarginGradientBegin => palette.GetDrawingColor("Surface");
        public override Drawing.Color ImageMarginGradientMiddle => palette.GetDrawingColor("Surface");
        public override Drawing.Color ImageMarginGradientEnd => palette.GetDrawingColor("Surface");
        public override Drawing.Color MenuItemSelected => palette.GetDrawingColor("HoverSurface");
        public override Drawing.Color MenuItemSelectedGradientBegin => palette.GetDrawingColor("HoverSurface");
        public override Drawing.Color MenuItemSelectedGradientEnd => palette.GetDrawingColor("HoverSurface");
        public override Drawing.Color MenuItemBorder => palette.GetDrawingColor("Accent");
        public override Drawing.Color MenuBorder => palette.GetDrawingColor("Line");
        public override Drawing.Color ToolStripBorder => palette.GetDrawingColor("Line");
    }
}
