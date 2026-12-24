using System.Drawing;

namespace PrintSync.Services.Editor;

/// <summary>Persisted per-tool style memory in <c>AppSettings.EditorStyles</c>.</summary>
public sealed class EditorToolStyle
{
    public string Color { get; set; } = "#E8D8A6";
    public string FillColor { get; set; } = "#00000000";
    public int StrokeWidth { get; set; } = 4;
    public string FontFamily { get; set; } = "Segoe UI";
    public float FontSize { get; set; } = 28f;
    public bool FontBold { get; set; } = true;
    public bool FontItalic { get; set; }
    public bool Shadow { get; set; }
    public string ArrowHeadStyle { get; set; } = "Auto";
    public bool ShowTextBackground { get; set; }
    public string TextBackgroundColor { get; set; } = "#96000000";
    public string TextHAlign { get; set; } = "Near";
    public string TextVAlign { get; set; } = "Near";
    public string HighlightMode { get; set; } = "Area";
    public double MagnificationFactor { get; set; } = 2.0;

    public EditorToolStyle Clone() => (EditorToolStyle)MemberwiseClone();

    public static EditorToolStyle DefaultForKind(AnnotationKind kind, int suggestedStroke = 4, float suggestedFontSize = 28f) => new()
    {
        Color = kind switch
        {
            AnnotationKind.Highlight => "#FFFF00",
            AnnotationKind.StepLabel => "#2B7DE9",
            _ => "#E8D8A6"
        },
        FillColor = kind == AnnotationKind.SpeechBubble ? "#FFFFFFFF" : "#00000000",
        StrokeWidth = Math.Clamp(suggestedStroke, 1, 30),
        FontFamily = "Segoe UI",
        FontSize = Math.Clamp(suggestedFontSize, 8f, 144f),
        FontBold = kind != AnnotationKind.SpeechBubble,
        FontItalic = false,
        Shadow = false,
        ArrowHeadStyle = "Auto",
        ShowTextBackground = false,
        TextBackgroundColor = "#96000000",
        TextHAlign = "Near",
        TextVAlign = "Near",
        HighlightMode = "Area"
    };

    public static EditorToolStyle Sanitize(EditorToolStyle? style, int fallbackStroke = 4, float fallbackFontSize = 28f)
    {
        var def = DefaultForKind(AnnotationKind.Rectangle, fallbackStroke, fallbackFontSize);
        if (style is null) return def;
        return new EditorToolStyle
        {
            Color = string.IsNullOrWhiteSpace(style.Color) ? def.Color : style.Color,
            FillColor = string.IsNullOrWhiteSpace(style.FillColor) ? "#00000000" : style.FillColor,
            StrokeWidth = Math.Clamp(style.StrokeWidth, 1, 200),
            FontFamily = string.IsNullOrWhiteSpace(style.FontFamily) ? "Segoe UI" : style.FontFamily,
            FontSize = float.IsFinite(style.FontSize) ? Math.Clamp(style.FontSize, 6f, 200f) : fallbackFontSize,
            FontBold = style.FontBold,
            FontItalic = style.FontItalic,
            Shadow = style.Shadow,
            ArrowHeadStyle = style.ArrowHeadStyle switch
            {
                "Auto" or "auto" => "Auto",
                "None" or "none" => "None",
                "Start" or "start" => "Start",
                "End" or "end" => "End",
                "Both" or "both" => "Both",
                _ => "Auto"
            },
            ShowTextBackground = style.ShowTextBackground,
            TextBackgroundColor = string.IsNullOrWhiteSpace(style.TextBackgroundColor) ? "#96000000" : style.TextBackgroundColor,
            TextHAlign = style.TextHAlign is "Near" or "Center" or "Far" ? style.TextHAlign : "Near",
            TextVAlign = style.TextVAlign is "Near" or "Center" or "Far" ? style.TextVAlign : "Near",
            HighlightMode = NormalizeHighlightMode(style.HighlightMode),
            MagnificationFactor = double.IsFinite(style.MagnificationFactor) ? Math.Clamp(style.MagnificationFactor, 1.25, 5.0) : 2.0
        };
    }

    public static string NormalizeHighlightMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "area" => "Area",
        "text" => "Text",
        "grayscale" => "Grayscale",
        "spotlight" => "Spotlight",
        _ => "Area"
    };

    public static EditorToolStyle FromAnnotation(Annotation a) => Sanitize(new EditorToolStyle
    {
        Color = a.Color,
        FillColor = a.FillColor,
        StrokeWidth = a.StrokeWidth,
        FontFamily = a.FontFamily,
        FontSize = a.FontSize,
        FontBold = a.FontBold,
        FontItalic = a.FontItalic,
        Shadow = a.Shadow,
        ArrowHeadStyle = a.ArrowHeadStyle,
        ShowTextBackground = a.ShowTextBackground,
        TextBackgroundColor = a.TextBackgroundColor,
        TextHAlign = a.TextHAlign,
        TextVAlign = a.TextVAlign,
        HighlightMode = a.HighlightMode,
        MagnificationFactor = a.MagnificationFactor
    }, a.StrokeWidth, a.FontSize);

    public Annotation ApplyTo(Annotation target) => target with
    {
        Color = Color,
        FillColor = FillColor,
        StrokeWidth = StrokeWidth,
        FontFamily = FontFamily,
        FontSize = FontSize,
        FontBold = FontBold,
        FontItalic = FontItalic,
        Shadow = Shadow,
        ArrowHeadStyle = ArrowHeadStyle,
        ShowTextBackground = ShowTextBackground,
        TextBackgroundColor = TextBackgroundColor,
        TextHAlign = TextHAlign,
        TextVAlign = TextVAlign,
        HighlightMode = HighlightMode,
        MagnificationFactor = MagnificationFactor
    };
}

public static class EditorStyleStore
{
    public const int MaxRecentColors = 16;

    public static EditorToolStyle GetStyle(AppSettings settings, AnnotationKind kind, int suggestedStroke, float suggestedFontSize)
    {
        string key = kind.ToString();
        if (settings.EditorStyles is not null && settings.EditorStyles.TryGetValue(key, out EditorToolStyle? found) && found is not null)
            return EditorToolStyle.Sanitize(found, suggestedStroke, suggestedFontSize);
        return EditorToolStyle.DefaultForKind(kind, suggestedStroke, suggestedFontSize);
    }

    public static void SetStyle(AppSettings settings, AnnotationKind kind, EditorToolStyle style)
    {
        settings.EditorStyles ??= new Dictionary<string, EditorToolStyle>();
        settings.EditorStyles[kind.ToString()] = EditorToolStyle.Sanitize(style);
    }

    public static Dictionary<string, EditorToolStyle> NormalizeEditorStyles(Dictionary<string, EditorToolStyle>? input)
    {
        var result = new Dictionary<string, EditorToolStyle>(StringComparer.OrdinalIgnoreCase);
        if (input is null) return result;
        foreach (var (key, value) in input)
        {
            if (string.IsNullOrWhiteSpace(key) || value is null) continue;
            if (!Enum.TryParse<AnnotationKind>(key.Trim(), ignoreCase: true, out var kind)) continue;
            result[kind.ToString()] = EditorToolStyle.Sanitize(value);
        }
        return result;
    }

    public static string? AddRecentColor(AppSettings settings, string? hex, int max = MaxRecentColors)
    {
        if (!ColorParser.TryParse(hex, out var color)) return null;
        settings.RecentColors = NormalizeRecentColors(settings.RecentColors, max, prepend: color);
        return ColorParser.ToHexAuto(color);
    }

    public static List<string> NormalizeRecentColors(List<string>? input, int max = MaxRecentColors, Color? prepend = null)
    {
        max = Math.Clamp(max, 1, 64);
        var result = new List<string>(max);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? hex)
        {
            if (result.Count >= max) return;
            if (!ColorParser.TryParse(hex, out Color c)) return;
            string canonical = ColorParser.ToHexAuto(c);
            if (seen.Add(canonical)) result.Add(canonical);
        }

        if (prepend is { } p) TryAdd(ColorParser.ToHexAuto(p));
        if (input is not null)
            foreach (string? item in input) TryAdd(item);
        return result;
    }
}
