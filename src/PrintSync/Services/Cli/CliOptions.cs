namespace PrintSync.Services.Cli;

public enum CliMode { RunApp, Capture, Ocr, Mcp }

/// <summary>Parsed command-line request for CLI/MCP automation mode.</summary>
public sealed record CliOptions(CliMode Mode, string CaptureTarget, string? OutputPath, int DelaySeconds, string? InputImage, bool CopyToClipboard)
{
    public static CliOptions Parse(string[] args)
    {
        string? capture = null;
        string? outPath = null;
        int delay = 0;
        string? ocrPath = null;
        bool mcp = false;
        bool copy = false;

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
            }
        }

        if (mcp) return new CliOptions(CliMode.Mcp, "", null, 0, null, false);
        if (ocrPath is not null) return new CliOptions(CliMode.Ocr, "", outPath, delay, ocrPath, copy);
        if (capture is not null)
        {
            string target = capture is "window" or "window-foreground" ? "window" : "screen";
            return new CliOptions(CliMode.Capture, target, outPath, delay, null, copy);
        }
        return new CliOptions(CliMode.RunApp, "", null, 0, null, false);
    }
}
