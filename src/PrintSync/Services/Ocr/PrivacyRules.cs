namespace PrintSync.Services.Ocr;

/// <summary>Shared privacy rules for automatic OCR, MCP captures and AI policies.</summary>
public static class PrivacyRules
{
    /// <summary>True when the process/title matches the protected-process list (case-insensitive contains).</summary>
    public static bool IsSensitiveProcess(AppSettings? settings, string? processName, string? title)
    {
        IReadOnlyList<string>? excluded = settings?.PrivacyExcludedProcesses;
        if (excluded is null || excluded.Count == 0) return false;

        foreach (string raw in excluded)
        {
            string needle = (raw ?? "").Trim();
            if (needle.Length == 0) continue;
            if (!string.IsNullOrEmpty(processName) && processName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrEmpty(title) && title.Contains(needle, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>True when the capture belongs to a sensitive process/title excluded from automatic OCR.</summary>
    public static bool IsExcludedFromAutoOcr(AppSettings? settings, string? processName, string? title) =>
        settings is { ExcludeSensitiveFromOcr: true } && IsSensitiveProcess(settings, processName, title);
}
