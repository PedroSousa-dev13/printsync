using System.IO;

namespace PrintSync.Services.Cli;

public enum CliMode { RunApp, Capture, Ocr, Mcp, ExitApp, ReloadConfig }

/// <summary>Parsed command-line request for CLI/MCP automation mode.</summary>
public sealed record CliOptions(CliMode Mode, string CaptureTarget, string? OutputPath, int DelaySeconds, string? InputImage, bool CopyToClipboard, bool StartMinimized = false, string? OpenFile = null)
{
    /// <summary>Allows overwriting an existing --out file. Without this flag existing files are never overwritten.</summary>
    public bool Force { get; init; }

    /// <summary>Optional isolated data directory (--data-dir): separates settings, library, logs, mutex and IPC pipe.</summary>
    public string? DataDirectoryOverride { get; init; }

    public static CliOptions Parse(string[] args)
    {
        string? openFile = null;
        string? capture = null;
        string? outPath = null;
        int delay = 0;
        string? ocrPath = null;
        bool mcp = false;
        bool copy = false;
        bool minimized = false;
        bool force = false;
        bool exit = false;
        bool reload = false;
        string? dataDir = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "--mcp":
                    mcp = true;
                    break;
                case "--ocr":
                    if (i + 1 < args.Length) ocrPath = args[++i];
                    break;
                case "--capture":
                    capture = i + 1 < args.Length ? args[++i].ToLowerInvariant() : "screen";
                    break;
                case "--out":
                    if (i + 1 < args.Length) outPath = args[++i];
                    break;
                case "--delay":
                    if (i + 1 < args.Length && int.TryParse(args[++i], out int d)) delay = Math.Clamp(d, 0, 60);
                    break;
                case "--copy":
                    copy = true;
                    break;
                case "--force":
                    force = true;
                    break;
                case "--minimized":
                    minimized = true;
                    break;
                case "--exit":
                    exit = true;
                    break;
                case "--reload":
                    reload = true;
                    break;
                case "--data-dir":
                    if (i + 1 < args.Length) dataDir = args[++i];
                    break;
                default:
                    // Positional file path (from "Open with PrintSync" shell association).
                    if (!a.StartsWith("--", StringComparison.Ordinal) && openFile is null && File.Exists(a))
                        openFile = a;
                    break;
            }
        }

        CliMode mode = mcp ? CliMode.Mcp
            : exit ? CliMode.ExitApp
            : reload ? CliMode.ReloadConfig
            : ocrPath is not null ? CliMode.Ocr
            : capture is not null ? CliMode.Capture
            : CliMode.RunApp;

        string target = string.Empty;
        if (mode == CliMode.Capture)
        {
            target = capture is "window" or "window-foreground" ? "window" : "screen";
        }

        var result = new CliOptions(
            mode,
            target,
            (mode == CliMode.Ocr || mode == CliMode.Capture) ? outPath : null,
            mode == CliMode.Ocr || mode == CliMode.Capture ? delay : 0,
            mode == CliMode.Ocr ? ocrPath : null,
            mode == CliMode.Ocr || mode == CliMode.Capture ? copy : false,
            mode == CliMode.RunApp && minimized,
            mode == CliMode.RunApp ? openFile : null)
        {
            Force = force,
            DataDirectoryOverride = dataDir
        };
        return result;
    }
}
