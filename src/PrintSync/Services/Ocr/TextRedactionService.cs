using System.Text.RegularExpressions;
using PrintSync.Services.Editor;

namespace PrintSync.Services.Ocr;

public sealed record RedactionRequest
{
    public string Pattern { get; init; } = "";
    public bool UseRegex { get; init; }
    public bool CaseSensitive { get; init; }
    public bool MatchWholeWord { get; init; }
    public string Effect { get; init; } = "Blackout";
    public int PaddingPx { get; init; } = 3;
    public int PixelSize { get; init; } = 16;
    public int BlurRadius { get; init; } = 18;
    /// <summary>Optional preset identity ("Email", "PhonePt", "Iban", "CreditCard") enabling extra validation.</summary>
    public string Preset { get; init; } = "";
}

public sealed record RedactionMatch
{
    public OcrBlock Box { get; init; } = new();
    public string MatchedText { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public string PresetName { get; init; } = "";
}

public sealed record RedactionSearchResult(IReadOnlyList<RedactionMatch> Matches, string? Warning = null);

public sealed record RedactionPreset(string Name, RedactionRequest Request);

/// <summary>Validates Portuguese IBANs (25 chars, PT + 2 check digits + 21-digit NIB) with ISO 7064 mod-97.</summary>
public static class IbanValidator
{
    public static bool IsValidPtIban(string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban)) return false;
        string compact = new string(iban.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
        if (compact.Length != 25 || !compact.StartsWith("PT", StringComparison.Ordinal)) return false;
        for (int i = 2; i < compact.Length; i++)
            if (compact[i] is < '0' or > '9') return false;

        string rearranged = compact[4..] + compact[..4];
        int mod = 0;
        foreach (char c in rearranged)
        {
            if (c is >= '0' and <= '9') mod = (mod * 10 + (c - '0')) % 97;
            else mod = (mod * 100 + (c - 'A' + 10)) % 97;
        }
        return mod == 1;
    }
}

/// <summary>Luhn checksum for payment card numbers (13–19 digits, spaces/hyphens ignored).</summary>
public static class LuhnValidator
{
    public static bool IsValid(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return false;
        var digits = new List<int>(19);
        foreach (char c in candidate)
        {
            if (c is ' ' or '-') continue;
            if (c is < '0' or > '9') return false;
            digits.Add(c - '0');
        }
        if (digits.Count is < 13 or > 19) return false;

        int sum = 0;
        bool doubleIt = false;
        for (int i = digits.Count - 1; i >= 0; i--)
        {
            int d = digits[i];
            if (doubleIt)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }
            sum += d;
            doubleIt = !doubleIt;
        }
        return sum % 10 == 0;
    }
}

public static class RedactionPresets
{
    public const string EmailName = "Email";
    public const string PhoneName = "PhonePt";
    public const string IbanName = "Iban";
    public const string CardName = "CreditCard";

    public const string EmailPattern = @"(?<![A-Za-z0-9._%+\-])[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,24}(?![A-Za-z0-9\-])";
    public const string PhonePtPattern = @"(?<!\d)(?:\+351[\s\-]?)?(?:9[1236]\d[\s\-]?\d{3}[\s\-]?\d{3}|2\d[\s\-]?\d{3}[\s\-]?\d{3})(?!\d)";
    public const string IbanPattern = @"(?<![A-Za-z0-9])PT\d{2}[0-9\s]{19,31}\d(?![A-Za-z0-9])";
    public const string CreditCardPattern = @"(?<!\d)(?:\d[ \-]?){12,18}\d(?!\d)";

    public static RedactionPreset Email { get; } = new(EmailName, new RedactionRequest { Pattern = EmailPattern, UseRegex = true, Preset = EmailName });
    public static RedactionPreset PhonePt { get; } = new(PhoneName, new RedactionRequest { Pattern = PhonePtPattern, UseRegex = true, Preset = PhoneName });
    public static RedactionPreset Iban { get; } = new(IbanName, new RedactionRequest { Pattern = IbanPattern, UseRegex = true, Preset = IbanName });
    public static RedactionPreset CreditCard { get; } = new(CardName, new RedactionRequest { Pattern = CreditCardPattern, UseRegex = true, Preset = CardName });

    public static IReadOnlyList<RedactionPreset> All { get; } = [Email, PhonePt, Iban, CreditCard];
}

/// <summary>
/// Pure OCR text redaction engine: finds literal/regex matches per OCR line block, maps them to
/// proportional image rectangles (with safety slack for proportional fonts), applies padding/clamping,
/// validates IBAN/card presets and converts matches into editor annotations.
/// </summary>
public static class TextRedactionService
{
    public const string WarningRegexTimeout = "regex_timeout";
    public const string WarningInvalidRegex = "invalid_regex";
    private const double DedupOverlapThreshold = 0.85;
    private const double PartialHorizontalSlackRatio = 0.04;

    public static string NormalizeEffect(string? effect) => effect?.Trim().ToLowerInvariant() switch
    {
        "pixelate" => "Pixelate",
        "blur" => "Blur",
        _ => "Blackout"
    };

    public static RedactionSearchResult FindMatches(OcrResult? ocr, RedactionRequest request)
    {
        if (ocr is null || request is null) return new RedactionSearchResult([]);
        var matches = new List<RedactionMatch>();
        string? warning = SearchInto(ocr, request, matches, presetName: request.Preset);
        return new RedactionSearchResult(matches, warning);
    }

    public static RedactionSearchResult FindMatchesForPresets(OcrResult? ocr, IEnumerable<RedactionPreset> presets)
    {
        if (presets is null) return new RedactionSearchResult([]);
        return FindMatchesCombined(ocr, presets.Select(p => p.Request));
    }

    public static RedactionSearchResult FindMatchesCombined(OcrResult? ocr, IEnumerable<RedactionRequest> requests)
    {
        if (ocr is null || requests is null) return new RedactionSearchResult([]);
        var combined = new List<RedactionMatch>();
        string? firstWarning = null;
        foreach (RedactionRequest request in requests)
        {
            if (request is null) continue;
            var current = new List<RedactionMatch>();
            string? warning = SearchInto(ocr, request, current, presetName: request.Preset);
            if (warning is not null && firstWarning is null) firstWarning = warning;
            foreach (RedactionMatch candidate in current)
            {
                if (!combined.Any(existing => OverlapRatio(existing.Box, candidate.Box) > DedupOverlapThreshold))
                    combined.Add(candidate);
            }
        }
        return new RedactionSearchResult(combined, firstWarning);
    }

    private static string? SearchInto(OcrResult ocr, RedactionRequest request, List<RedactionMatch> output, string presetName)
    {
        string pattern = request.Pattern ?? "";
        if (pattern.Length == 0 || ocr.Blocks is null || ocr.Blocks.Count == 0) return null;

        int padding = Math.Clamp(request.PaddingPx, 0, 50);
        Regex? regex = null;
        if (request.UseRegex)
        {
            string effectivePattern = request.MatchWholeWord ? $@"\b(?:{pattern})\b" : pattern;
            RegexOptions options = RegexOptions.None;
            if (!request.CaseSensitive) options |= RegexOptions.IgnoreCase;
            try { regex = new Regex(effectivePattern, options, TimeSpan.FromMilliseconds(500)); }
            catch (ArgumentException) { return WarningInvalidRegex; }
        }

        foreach (OcrBlock block in ocr.Blocks)
        {
            if (block is null || string.IsNullOrEmpty(block.Text) || block.Width <= 0 || block.Height <= 0) continue;
            string text = block.Text;
            var spans = new List<(int Start, int Length)>();

            if (regex is not null)
            {
                try
                {
                    foreach (Match m in regex.Matches(text))
                    {
                        if (m.Success && m.Length > 0) spans.Add((m.Index, m.Length));
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    return WarningRegexTimeout;
                }
            }
            else
            {
                StringComparison comparison = request.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                int from = 0;
                while (from <= text.Length - pattern.Length)
                {
                    int idx = text.IndexOf(pattern, from, comparison);
                    if (idx < 0) break;
                    int end = idx + pattern.Length;
                    bool wholeWordOk = !request.MatchWholeWord
                        || ((idx == 0 || !IsWordChar(text[idx - 1])) && (end == text.Length || !IsWordChar(text[end])));
                    if (wholeWordOk) spans.Add((idx, pattern.Length));
                    from = idx + Math.Max(1, pattern.Length);
                }
            }

            foreach ((int start, int length) in spans)
            {
                string matchedText = text.Substring(start, length);
                if (request.Preset == RedactionPresets.CardName && !IsMaximalDigitRun(text, start, length)) continue;
                if (!PassesPresetValidator(request.Preset, matchedText)) continue;

                OcrBlock box = MapSpanToBox(block, text.Length, start, length, padding, ocr.ImageWidth, ocr.ImageHeight);
                if (output.Any(existing => OverlapRatio(existing.Box, box) > DedupOverlapThreshold)) continue;
                output.Add(new RedactionMatch { Box = box, MatchedText = matchedText, Enabled = true, PresetName = presetName });
            }
        }
        return null;
    }

    private static bool PassesPresetValidator(string? preset, string matchedText) => preset switch
    {
        RedactionPresets.IbanName => IbanValidator.IsValidPtIban(matchedText),
        RedactionPresets.CardName => LuhnValidator.IsValid(matchedText),
        _ => true
    };

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Rejects card candidates that are part of a longer digit/space group (e.g. inside an IBAN or phone).</summary>
    private static bool IsMaximalDigitRun(string text, int start, int length)
    {
        int before = start - 1;
        while (before >= 0 && (text[before] == ' ' || text[before] == '-')) before--;
        if (before >= 0 && char.IsDigit(text[before])) return false;
        int after = start + length;
        while (after < text.Length && (text[after] == ' ' || text[after] == '-')) after++;
        return after >= text.Length || !char.IsDigit(text[after]);
    }

    private static OcrBlock MapSpanToBox(OcrBlock block, int lineLength, int start, int length, int padding, int imageWidth, int imageHeight)
    {
        double x1, x2;
        if (start == 0 && length == lineLength)
        {
            x1 = block.X;
            x2 = block.X + block.Width;
        }
        else
        {
            double relStart = (double)start / lineLength;
            double relEnd = (double)(start + length) / lineLength;
            double slack = block.Width * PartialHorizontalSlackRatio;
            x1 = Math.Max(block.X, block.X + block.Width * relStart - slack);
            x2 = Math.Min(block.X + block.Width, block.X + block.Width * relEnd + slack);
        }
        double y1 = block.Y;
        double y2 = block.Y + block.Height;

        x1 -= padding; x2 += padding;
        y1 -= padding; y2 += padding;

        if (imageWidth > 0)
        {
            x1 = Math.Clamp(x1, 0, imageWidth);
            x2 = Math.Clamp(x2, 0, imageWidth);
        }
        if (imageHeight > 0)
        {
            y1 = Math.Clamp(y1, 0, imageHeight);
            y2 = Math.Clamp(y2, 0, imageHeight);
        }
        if (x2 <= x1) x2 = x1 + 1;
        if (y2 <= y1) y2 = y1 + 1;
        return new OcrBlock { Text = block.Text, X = x1, Y = y1, Width = x2 - x1, Height = y2 - y1, Confidence = block.Confidence };
    }

    public static double OverlapRatio(OcrBlock a, OcrBlock b)
    {
        double areaA = Math.Max(0, a.Width) * Math.Max(0, a.Height);
        double areaB = Math.Max(0, b.Width) * Math.Max(0, b.Height);
        double minArea = Math.Min(areaA, areaB);
        if (minArea <= 0) return 0;
        double left = Math.Max(a.X, b.X);
        double top = Math.Max(a.Y, b.Y);
        double right = Math.Min(a.X + a.Width, b.X + b.Width);
        double bottom = Math.Min(a.Y + a.Height, b.Y + b.Height);
        double inter = Math.Max(0, right - left) * Math.Max(0, bottom - top);
        return inter / minArea;
    }

    /// <summary>Builds the editor annotation (Blackout, Pixelate or Blur) for a confirmed match.</summary>
    public static Annotation CreateAnnotation(RedactionMatch match, RedactionRequest request, int imageWidth, int imageHeight)
    {
        string effect = NormalizeEffect(request.Effect);
        AnnotationKind kind = effect switch
        {
            "Pixelate" => AnnotationKind.Pixelate,
            "Blur" => AnnotationKind.Blur,
            _ => AnnotationKind.Blackout
        };
        int maxX = Math.Max(0, imageWidth - 1);
        int maxY = Math.Max(0, imageHeight - 1);
        int x = Math.Clamp((int)Math.Floor(match.Box.X), 0, maxX);
        int y = Math.Clamp((int)Math.Floor(match.Box.Y), 0, maxY);
        int right = imageWidth > 0
            ? Math.Clamp((int)Math.Ceiling(match.Box.X + match.Box.Width), x + 1, Math.Max(x + 1, imageWidth))
            : (int)Math.Ceiling(match.Box.X + match.Box.Width);
        int bottom = imageHeight > 0
            ? Math.Clamp((int)Math.Ceiling(match.Box.Y + match.Box.Height), y + 1, Math.Max(y + 1, imageHeight))
            : (int)Math.Ceiling(match.Box.Y + match.Box.Height);

        var annotation = new Annotation
        {
            Kind = kind,
            X = x,
            Y = y,
            Width = Math.Max(2, right - x),
            Height = Math.Max(2, bottom - y),
            Color = "#FF000000",
            FillColor = "#FF000000",
            PixelSize = kind == AnnotationKind.Pixelate ? Math.Clamp(request.PixelSize, 2, 200) : null,
            BlurRadius = kind == AnnotationKind.Blur ? Math.Clamp(request.BlurRadius, 1, 120) : null
        };
        return EditorDocument.Sanitize(annotation);
    }
}
