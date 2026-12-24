using System.IO;
using System.Text.RegularExpressions;
using PrintSync.Services.Export;

namespace PrintSync.Services.Cli;

public enum CliMode { RunApp, Capture, Ocr, Mcp, ExitApp, ReloadConfig, Help, ListWindows, ListRecipes, Recipe }

/// <summary>Parsed command-line request for CLI/MCP automation mode (v2 flags are init-only to keep legacy constructor compatibility).</summary>
public sealed record CliOptions(CliMode Mode, string CaptureTarget, string? OutputPath, int DelaySeconds, string? InputImage, bool CopyToClipboard, bool StartMinimized = false, string? OpenFile = null)
{
    /// <summary>Allows overwriting an existing --out file. Without this flag existing files are never overwritten.</summary>
    public bool Force { get; init; }

    /// <summary>Optional isolated data directory (--data-dir): separates settings, library, logs, mutex and IPC pipe.</summary>
    public string? DataDirectoryOverride { get; init; }

    public string? RegionSpec { get; init; }
    public int? MonitorIndex { get; init; }
    public string? WindowTitleRegex { get; init; }
    public string? WindowProcess { get; init; }
    public bool IncludeCursor { get; init; }
    /// <summary>Explicit export format override (canonical extension: png/jpg/webp/bmp/tiff).</summary>
    public string? Format { get; init; }
    public int? Quality { get; init; }
    public bool WithOcr { get; init; }
    public bool CopyText { get; init; }
    public bool NoLibrary { get; init; }
    public string? RecipeName { get; init; }
    public bool ListRecipes { get; init; }
    public bool ListWindows { get; init; }
    public bool ShowHelp { get; init; }
    public bool JsonBlocks { get; init; }
    /// <summary>Set when arguments are invalid; callers must print an error and exit with code 2.</summary>
    public string? Error { get; init; }

    public static bool TryParseRegion(string? spec, out int x, out int y, out int width, out int height)
    {
        x = y = width = height = 0;
        if (string.IsNullOrWhiteSpace(spec)) return false;
        string[] parts = spec.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4) return false;
        if (!int.TryParse(parts[0], out x) || !int.TryParse(parts[1], out y) ||
            !int.TryParse(parts[2], out width) || !int.TryParse(parts[3], out height))
            return false;
        if (width <= 0 || height <= 0 || width > 1_000_000 || height > 1_000_000) return false;
        if (Math.Abs((long)x) > 1_000_000 || Math.Abs((long)y) > 1_000_000) return false;
        return true;
    }

    public static CliOptions Parse(string[] args)
    {
        string? openFile = null;
        string? capture = null;
        string? outPath = null;
        int delay = 0;
        string? ocrPath = null;
        bool mcp = false, copy = false, minimized = false, force = false, exit = false, reload = false;
        bool help = false, listWindows = false, listRecipes = false, includeCursor = false, withOcr = false, copyText = false;
        bool noLibrary = false, jsonBlocks = false;
        string? dataDir = null, regionSpec = null, windowTitleRegex = null, windowProcess = null, format = null, recipeName = null, error = null;
        int? monitorIndex = null, quality = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? NextValue() => i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;

            switch (a)
            {
                case "--help":
                case "-h":
                case "/?":
                    help = true;
                    break;
                case "--mcp": mcp = true; break;
                case "--ocr":
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) ocrPath = args[++i];
                    else ocrPath = "";
                    break;
                case "--capture":
                    capture = NextValue()?.ToLowerInvariant() ?? "screen";
                    break;
                case "--out":
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) outPath = args[++i];
                    break;
                case "--delay":
                    if (i + 1 < args.Length && int.TryParse(args[i + 1], out int d)) { delay = Math.Clamp(d, 0, 60); i++; }
                    break;
                case "--region":
                {
                    string? value = NextValue();
                    if (value is null || !TryParseRegion(value, out _, out _, out _, out _))
                        error ??= "Invalid --region value. Expected x,y,width,height with positive width/height.";
                    else regionSpec = value;
                    break;
                }
                case "--monitor":
                {
                    string? value = NextValue();
                    if (value is null || !int.TryParse(value, out int m) || m < 0) error ??= "Invalid --monitor value. Expected a non-negative integer.";
                    else monitorIndex = m;
                    break;
                }
                case "--title-regex":
                {
                    string? value = NextValue();
                    if (string.IsNullOrEmpty(value)) { error ??= "Missing value for --title-regex."; break; }
                    try { _ = new Regex(value, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); windowTitleRegex = value; }
                    catch (ArgumentException) { error ??= "Invalid --title-regex pattern."; }
                    break;
                }
                case "--process":
                {
                    string? value = NextValue();
                    if (string.IsNullOrWhiteSpace(value)) error ??= "Missing value for --process.";
                    else windowProcess = value.Trim();
                    break;
                }
                case "--include-cursor": includeCursor = true; break;
                case "--format":
                {
                    string? value = NextValue()?.ToLowerInvariant();
                    if (value is "png" or "jpg" or "jpeg" or "webp" or "bmp" or "tif" or "tiff")
                        format = ImageEncoder.Extension(ImageEncoder.Parse(value));
                    else error ??= "Invalid --format value. Use png, jpg, webp, bmp or tiff.";
                    break;
                }
                case "--quality":
                {
                    string? value = NextValue();
                    if (value is null || !int.TryParse(value, out int q) || q is < 1 or > 100)
                        error ??= "Invalid --quality value. Expected an integer between 1 and 100.";
                    else quality = q;
                    break;
                }
                case "--with-ocr": withOcr = true; break;
                case "--copy-text": copyText = true; break;
                case "--no-library": noLibrary = true; break;
                case "--json-blocks": jsonBlocks = true; break;
                case "--recipe":
                {
                    string? value = NextValue();
                    if (string.IsNullOrWhiteSpace(value)) error ??= "Missing value for --recipe.";
                    else recipeName = value.Trim();
                    break;
                }
                case "--list-recipes": listRecipes = true; break;
                case "--list-windows": listWindows = true; break;
                case "--copy": copy = true; break;
                case "--force": force = true; break;
                case "--minimized": minimized = true; break;
                case "--exit": exit = true; break;
                case "--reload": reload = true; break;
                case "--data-dir":
                    if (i + 1 < args.Length) dataDir = args[++i];
                    break;
                default:
                    if (!a.StartsWith("--", StringComparison.Ordinal) && openFile is null && File.Exists(a))
                        openFile = a;
                    break;
            }
        }

        CliMode mode = help ? CliMode.Help
            : listWindows ? CliMode.ListWindows
            : listRecipes ? CliMode.ListRecipes
            : recipeName is not null ? CliMode.Recipe
            : mcp ? CliMode.Mcp
            : exit ? CliMode.ExitApp
            : reload ? CliMode.ReloadConfig
            : ocrPath is not null ? CliMode.Ocr
            : capture is not null ? CliMode.Capture
            : CliMode.RunApp;

        string target = string.Empty;
        if (mode == CliMode.Capture)
        {
            target = capture switch
            {
                "screen" or "fullscreen" => "screen",
                "region" => "region",
                "last" or "last_region" => "last_region",
                "window" or "window-foreground" or "active_window" => "window",
                "clipboard" => "clipboard",
                _ => "invalid"
            };
            if (target == "invalid")
            {
                target = "screen";
                error ??= $"Unknown --capture target '{capture}'. Use screen, region, last_region, window, active_window or clipboard.";
            }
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
            DataDirectoryOverride = dataDir,
            RegionSpec = regionSpec,
            MonitorIndex = monitorIndex,
            WindowTitleRegex = windowTitleRegex,
            WindowProcess = windowProcess,
            IncludeCursor = includeCursor,
            Format = format,
            Quality = quality,
            WithOcr = withOcr,
            CopyText = copyText,
            NoLibrary = noLibrary,
            RecipeName = recipeName,
            ListRecipes = listRecipes,
            ListWindows = listWindows,
            ShowHelp = help,
            JsonBlocks = jsonBlocks,
            Error = error
        };
        return result;
    }
}
