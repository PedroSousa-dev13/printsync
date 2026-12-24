using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PrintSync.Services;

/// <summary>A user-configurable regex rule that cleans window titles before they enter filenames.</summary>
public sealed class TitleFixRule
{
    public string Pattern { get; set; } = "";
    public string Replacement { get; set; } = "";
}

/// <summary>Builds and applies <see cref="TitleFixRule"/> lists safely (timeout + parse protection).</summary>
public static class TitleFixRules
{
    private static readonly ConcurrentDictionary<string, Regex?> Cache = new(StringComparer.Ordinal);
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(200);

    public static List<TitleFixRule> Defaults() =>
    [
        new() { Pattern = @" - Google Chrome$", Replacement = "" },
        new() { Pattern = @" - Mozilla Firefox$", Replacement = "" },
        new() { Pattern = @" - Microsoft Edge$", Replacement = "" },
        new() { Pattern = @" — Mozilla Firefox$", Replacement = "" },
        new() { Pattern = @" — Google Chrome$", Replacement = "" }
    ];

    public static List<TitleFixRule> NormalizeList(IEnumerable<TitleFixRule>? rules, int maxRules = 32)
    {
        var result = new List<TitleFixRule>();
        if (rules is null) return result;
        foreach (TitleFixRule? r in rules)
        {
            if (r is null || string.IsNullOrWhiteSpace(r.Pattern)) continue;
            string pattern = r.Pattern.Trim();
            if (pattern.Length > 300) pattern = pattern[..300];
            result.Add(new TitleFixRule { Pattern = pattern, Replacement = r.Replacement ?? "" });
            if (result.Count >= maxRules) break;
        }
        return result;
    }

    public static string Apply(string? title, IEnumerable<TitleFixRule>? rules, bool cleanWindowTitles)
    {
        string cleaned = RemoveInvisibleAndControl(title ?? "").Normalize(NormalizationForm.FormC).Trim();
        if (string.IsNullOrWhiteSpace(cleaned) || !cleanWindowTitles || rules is null) return cleaned;

        foreach (TitleFixRule rule in NormalizeList(rules))
        {
            try
            {
                Regex? regex = GetRegex(rule.Pattern);
                if (regex is null) continue;
                cleaned = regex.Replace(cleaned, rule.Replacement);
                if (cleaned.Length > 512) cleaned = cleaned[..512];
            }
            catch (Exception ex) when (ex is RegexMatchTimeoutException or RegexParseException or ArgumentException)
            {
                // A pathological user regex must never block or crash a capture.
                Logging.AppLog.Warn($"TitleFix rule timed out or failed ('{Truncate(rule.Pattern, 60)}'): {ex.GetType().Name}");
            }
        }
        return cleaned.Trim();
    }

    private static Regex? GetRegex(string pattern) =>
        Cache.GetOrAdd(pattern, p =>
        {
            try
            {
                return new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
            }
            catch (ArgumentException)
            {
                return null; // Invalid regex cached as null so we do not retry on every capture.
            }
        });

    internal static string RemoveInvisibleAndControl(string value)
    {
        if (value.Length == 0) return "";
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (IsSpoofingOrControl(c)) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsSpoofingOrControl(char c) =>
        char.IsControl(c) ||
        (c >= '\u202A' && c <= '\u202E') ||
        (c >= '\u2066' && c <= '\u2069') ||
        c is '\u200B' or '\u200E' or '\u200F' or '\uFEFF';

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

public sealed record FilenameContext
{
    public DateTime Now { get; init; } = DateTime.Now;
    public string Title { get; init; } = "";
    public string AppName { get; init; } = "";
    public string Mode { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public int Counter { get; init; } = 1;
}

/// <summary>
/// Filename template expansion (clean-room): supports legacy tokens, {date:FORMAT}, {counter}/{counter:000},
/// {title}, {app}, {mode}, {width}, {height}, {machine}, {user}, legacy Greenshot-style ${...} conversion,
/// smart title cleanup and Windows-safe filename sanitization.
/// </summary>
public static class FilenameTemplate
{
    public const string DefaultTemplate = "PrintSync_{yyyy-MM-dd_HH-mm-ss}";
    public const int MaxBaseNameLength = 120;

    internal static readonly Regex CounterTokenRegex = new(
        @"\{counter(?::(?<fmt>[^{}]+))?\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DateTokenRegex = new(
        @"\{date:(?<fmt>[^}]+)\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex LegacyCaptureTimeRegex = new(
        @"\$\{capturetime(?:\s*:\s*(?:[dD]\s*""(?<quoted>[^""]*)""|(?<raw>[^}]+)))?\}",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly char[] InvalidChars = BuildInvalidChars();

    private static char[] BuildInvalidChars()
    {
        var set = new HashSet<char>(Path.GetInvalidFileNameChars())
        {
            '/', '\\', ':', '*', '?', '"', '<', '>', '|'
        };
        return set.ToArray();
    }

    public static string CleanTitle(string? title, IEnumerable<TitleFixRule>? rules, bool cleanWindowTitles) =>
        TitleFixRules.Apply(title, rules, cleanWindowTitles);

    private static string CleanSubjectToken(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return "";
        string clean = TitleFixRules.RemoveInvisibleAndControl(value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' '));
        var sb = new StringBuilder(clean.Length);
        bool lastSpace = false;
        foreach (char c in clean)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!lastSpace) sb.Append(' ');
                lastSpace = true;
            }
            else
            {
                sb.Append(c);
                lastSpace = false;
            }
        }
        string trimmed = sb.ToString().Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    public static string Expand(
        string? template,
        FilenameContext ctx,
        IEnumerable<TitleFixRule>? titleRules = null,
        bool cleanWindowTitles = true,
        bool forFileName = true)
    {
        string tpl = string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template;
        if (tpl.Contains("${", StringComparison.Ordinal)) tpl = ConvertLegacyTemplate(tpl);

        int counter = Math.Max(1, ctx.Counter);
        string cleanTitle = CleanTitle(ctx.Title, titleRules, cleanWindowTitles);
        string titleToken = forFileName ? SanitizeFileName(cleanTitle, maxLength: 80, fallback: "") : CleanSubjectToken(cleanTitle, 120);
        string appToken = forFileName ? SanitizeFileName(ctx.AppName, maxLength: 60, fallback: "") : CleanSubjectToken(ctx.AppName, 60);
        string modeToken = forFileName ? SanitizeFileName(ctx.Mode, maxLength: 40, fallback: "") : CleanSubjectToken(ctx.Mode, 40);

        string expanded = CounterTokenRegex.Replace(tpl, match =>
        {
            string fmt = match.Groups["fmt"].Success ? match.Groups["fmt"].Value : "";
            try
            {
                return fmt.Length > 0
                    ? counter.ToString(fmt, CultureInfo.InvariantCulture)
                    : counter.ToString(CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return match.Value;
            }
        });

        expanded = DateTokenRegex.Replace(expanded, match =>
        {
            string fmt = match.Groups["fmt"].Value;
            try
            {
                return ctx.Now.ToString(fmt, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return match.Value;
            }
        });

        expanded = expanded
            .Replace("{yyyy-MM-dd_HH-mm-ss}", ctx.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture))
            .Replace("{yyyy-MM-dd}", ctx.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Replace("{HH-mm-ss}", ctx.Now.ToString("HH-mm-ss", CultureInfo.InvariantCulture))
            .Replace("{yyyy}", ctx.Now.ToString("yyyy", CultureInfo.InvariantCulture))
            .Replace("{title}", titleToken)
            .Replace("{app}", appToken)
            .Replace("{mode}", modeToken)
            .Replace("{width}", ctx.Width.ToString(CultureInfo.InvariantCulture))
            .Replace("{height}", ctx.Height.ToString(CultureInfo.InvariantCulture))
            .Replace("{machine}", SanitizeFileName(Environment.MachineName, 60, "pc"))
            .Replace("{user}", SanitizeFileName(Environment.UserName, 60, "user"));

        string fallback = "PrintSync_" + ctx.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        if (!forFileName)
        {
            string subject = CleanSubjectToken(expanded, 200);
            return subject.Length > 0 ? subject : fallback;
        }
        return SanitizeFileName(expanded, MaxBaseNameLength, fallback);
    }

    public static bool UsesCounter(string? template) =>
        !string.IsNullOrWhiteSpace(template) &&
        (CounterTokenRegex.IsMatch(template) ||
         template.Contains("${NUM}", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Converts legacy Greenshot-style filename tokens (${title}, ${NUM}, ${capturetime}, ${capturetime:d"..."})
    /// into PrintSync {tokens}. Plain PrintSync templates pass through unchanged.
    /// </summary>
    public static string ConvertLegacyTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template)) return DefaultTemplate;

        string result = LegacyCaptureTimeRegex.Replace(template, match =>
        {
            Group quoted = match.Groups["quoted"];
            Group raw = match.Groups["raw"];
            string fmt = quoted.Success ? quoted.Value : raw.Success ? raw.Value.Trim() : "";
            if (string.IsNullOrWhiteSpace(fmt)) return "{yyyy-MM-dd_HH-mm-ss}";
            // Escape double quotes inside .NET custom date format strings to single quotes so the braces remain balanced.
            fmt = fmt.Replace("\"", "'");
            return "{date:" + fmt + "}";
        });

        result = Regex.Replace(result, @"\$\{title\}", "{title}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        result = Regex.Replace(result, @"\$\{num\}", "{counter}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        result = Regex.Replace(result, @"\$\{app\}", "{app}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return result;
    }

    /// <summary>
    /// Produces a Windows-safe file name component (no path separators): removes invisible RTL/zero-width
    /// spoofing characters, replaces invalid/control characters with '_', trims trailing spaces/dots,
    /// prefixes reserved device names (CON.png, NUL, COM1...) with '_' and caps length.
    /// </summary>
    public static string SanitizeFileName(string? name, int maxLength = MaxBaseNameLength, string fallback = "PrintSync")
    {
        int cap = Math.Clamp(maxLength, 16, 200);
        string cleaned = TitleFixRules.RemoveInvisibleAndControl(name ?? "");
        try { cleaned = cleaned.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { /* keep un-normalized if exotic surrogate state */ }

        var sb = new StringBuilder(cleaned.Length);
        foreach (char c in cleaned)
        {
            sb.Append(InvalidChars.Contains(c) || char.IsControl(c) ? '_' : c);
        }

        string result = sb.ToString().Trim().TrimEnd(' ', '.');
        if (result.Length > cap)
            result = result[..cap].TrimEnd(' ', '.', '_') is { Length: > 0 } trimmed ? trimmed : result[..cap];

        if (result.Length == 0) result = fallback;

        // Windows reserves device names even with an extension (e.g. CON.png, NUL.txt).
        string stem = result.Split('.')[0].TrimEnd(' ', '.');
        if (ReservedNames.Contains(stem))
            result = "_" + result;

        return result;
    }
}
