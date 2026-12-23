using System.IO;
using System.Text.RegularExpressions;

namespace PrintSync.Services.Logging;

/// <summary>Application-wide log facade. Initialized on startup with the active DataDirectory.</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static FileLog? _log;
    private static string? _configuredDirectory;

    private static readonly Regex BearerRegex = new(
        @"(?i)\bBearer\s+[A-Za-z0-9._\-+/=]{4,}",
        RegexOptions.Compiled);

    private static readonly Regex AssignmentSecretRegex = new(
        @"(?i)\b(password|secret|secretkey|accesskey|token|api[_-]?key|deletehash)\b[""']?\s*[:=]\s*[""']?[^\s,;""'}]+",
        RegexOptions.Compiled);

    public static string LogDirectory =>
        _configuredDirectory ?? Path.Combine(AppSettings.DataDirectory, "logs");

    public static void Initialize(string? directory = null)
    {
        lock (Gate)
        {
            if (directory is not null) _configuredDirectory = directory;
            _log?.Dispose();
            _log = new FileLog(LogDirectory);
        }
    }

    private static FileLog? Instance
    {
        get
        {
            if (_log is null) Initialize();
            return _log;
        }
    }

    public static void Info(string message, Exception? exception = null) =>
        Instance?.Write("INFO", message, exception);

    public static void Warn(string message, Exception? exception = null) =>
        Instance?.Write("WARN", message, exception);

    public static void Error(string message, Exception? exception = null) =>
        Instance?.Write("ERROR", message, exception);

    public static List<string> ReadRecentLines(int count, string? contains = null) =>
        Instance?.ReadRecentLines(count, contains) ?? new List<string>();

    public static void Shutdown()
    {
        lock (Gate)
        {
            _log?.Dispose();
            _log = null;
        }
    }

    public static string RedactSecrets(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string masked = BearerRegex.Replace(text, "Bearer ***");
        return AssignmentSecretRegex.Replace(masked, match =>
        {
            string prefix = match.Value.Substring(0, match.Value.IndexOfAny(new[] { ':', '=' }) + 1);
            return prefix + "***";
        });
    }
}
