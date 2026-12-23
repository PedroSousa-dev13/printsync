namespace PrintSync.Services.Capture;

public sealed class WindowCaptureRule
{
    public string ProcessName { get; set; } = "";
    /// <summary>"Screen", "PrintWindow" or "Auto".</summary>
    public string ModeOverride { get; set; } = "Screen";
    /// <summary>Optional override for transparent corners (null = follow global setting).</summary>
    public bool? RemoveCorners { get; set; }
}

/// <summary>Pure matching and normalization for per-process window capture rules.</summary>
public static class WindowCaptureRules
{
    public const string ModeScreen = "Screen";
    public const string ModePrintWindow = "PrintWindow";
    public const string ModeAuto = "Auto";

    public static string NormalizeModeOverride(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "screen" or "asdisplayed" or "as_displayed" => ModeScreen,
        "printwindow" or "print_window" => ModePrintWindow,
        _ => ModeAuto
    };

    public static string StripExeExtension(string? name)
    {
        string s = (name ?? "").Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        return s.Trim();
    }

    public static WindowCaptureRule? FindRule(IEnumerable<WindowCaptureRule>? rules, string? processName)
    {
        string target = StripExeExtension(processName);
        if (target.Length == 0 || rules is null) return null;

        foreach (var rule in rules)
        {
            if (rule is null) continue;
            string candidate = StripExeExtension(rule.ProcessName);
            if (candidate.Length == 0) continue;
            if (candidate.Equals(target, StringComparison.OrdinalIgnoreCase))
                return rule;
        }
        return null;
    }

    public static List<WindowCaptureRule> NormalizeList(IEnumerable<WindowCaptureRule>? rules)
    {
        var result = new List<WindowCaptureRule>();
        if (rules is null) return result;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in rules)
        {
            string name = StripExeExtension(r?.ProcessName);
            if (name.Length == 0 || !seen.Add(name)) continue;
            result.Add(new WindowCaptureRule
            {
                ProcessName = name,
                ModeOverride = NormalizeModeOverride(r?.ModeOverride),
                RemoveCorners = r?.RemoveCorners
            });
            if (result.Count >= 64) break;
        }
        return result;
    }
}
