using System.Text;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Diagnostics;

public sealed record DiagnosticsSnapshot(
    string AppVersion,
    string OsDescription,
    string DataDirectory,
    string Language,
    string ExportFormat,
    string UploadType,
    string ScreenSummary,
    IReadOnlyList<string> HotkeyLines,
    IReadOnlyList<string> OcrLanguages,
    IReadOnlyList<string> RecentLogLines);

public static class DiagnosticsReport
{
    public static string Build(DiagnosticsSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== PrintSync Diagnostics ===");
        sb.AppendLine($"Timestamp: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"App version: {snapshot.AppVersion}");
        sb.AppendLine($"OS: {snapshot.OsDescription}");
        sb.AppendLine($"Data directory: {snapshot.DataDirectory}");
        sb.AppendLine($"UI language: {snapshot.Language}");
        sb.AppendLine($"Export format: {snapshot.ExportFormat}");
        sb.AppendLine($"Upload type: {snapshot.UploadType}");
        sb.AppendLine($"Screens: {AppLog.RedactSecrets(snapshot.ScreenSummary)}");
        sb.AppendLine("Hotkeys:");
        foreach (string line in snapshot.HotkeyLines) sb.AppendLine("  " + AppLog.RedactSecrets(line));
        sb.AppendLine("OCR languages available (Windows): " +
            (snapshot.OcrLanguages.Count > 0 ? string.Join(", ", snapshot.OcrLanguages) : "unknown / none reported"));
        sb.AppendLine("=== Recent log lines (secrets redacted) ===");
        foreach (string line in snapshot.RecentLogLines) sb.AppendLine(AppLog.RedactSecrets(line));
        return sb.ToString();
    }

    public static DiagnosticsSnapshot CollectCurrent(
        AppSettings settings,
        IReadOnlyList<string> hotkeyLines)
    {
        var ocrLanguages = new List<string>();
        try
        {
            foreach (var lang in Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages)
            {
                if (!string.IsNullOrWhiteSpace(lang.LanguageTag)) ocrLanguages.Add(lang.LanguageTag);
            }
        }
        catch
        {
            // Windows OCR language list may be unavailable; diagnostics still useful.
        }

        string screenDetail;
        try
        {
            screenDetail = $"VirtualScreen {System.Windows.SystemParameters.VirtualScreenWidth}x{System.Windows.SystemParameters.VirtualScreenHeight} at ({System.Windows.SystemParameters.VirtualScreenLeft},{System.Windows.SystemParameters.VirtualScreenTop})";
        }
        catch
        {
            screenDetail = "VirtualScreen metrics unavailable";
        }

        return new DiagnosticsSnapshot(
            AppVersion.Current,
            $"Windows {Environment.OSVersion.Version} ({Environment.Is64BitOperatingSystem.ToString().ToLowerInvariant()} bit)",
            AppSettings.DataDirectory,
            settings.Language,
            settings.ExportFormat,
            settings.UploadType,
            screenDetail,
            hotkeyLines,
            ocrLanguages,
            AppLog.ReadRecentLines(80));
    }
}
