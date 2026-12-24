namespace PrintSync.Services.Cli;

/// <summary>Plain-text help and documented exit codes for the headless CLI.</summary>
public static class CliHelp
{
    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitInvalidArgs = 2;
    public const int ExitFileExists = 3;
    public const int ExitTargetNotFound = 4;

    public static string Build() =>
        """
        PrintSync CLI (headless automation)

        Usage:
          PrintSync.exe [--data-dir <dir>] <mode> [options]
          PrintSync.exe <image-file>                     Open image in the desktop app
          PrintSync.exe --minimized                      Start in the tray

        Capture modes:
          --capture screen                               Full virtual desktop (default)
          --capture screen --monitor N                   Specific monitor (see --list-windows)
          --capture region --region x,y,width,height     Screen rectangle in pixels
          --capture last_region                          Repeat the last captured region
          --capture window                               Foreground window (or use filters below)
          --capture window --title-regex <regex>         First window whose title matches (200 ms timeout)
          --capture window --process <name>              First window of that process (e.g. chrome)
          --capture active_window                        Alias for foreground window
          --capture clipboard                            Image currently on the clipboard

        Capture options:
          --out <file>          Output file. Existing files are never overwritten without --force
          --format <fmt>        png | jpg | webp | bmp | tiff (overrides extension/default format)
          --quality <1-100>     JPEG/WebP quality override
          --delay <seconds>     Wait before capturing (0-60)
          --include-cursor      Include the mouse cursor (screen/region/last_region)
          --copy                Also copy the captured image to the clipboard
          --with-ocr            Run local OCR on the capture and include "text" in the JSON result
          --json-blocks         With --with-ocr: include OCR blocks with coordinates/confidence
          --copy-text           With --with-ocr or --ocr: copy recognized text to the clipboard
          --no-library          Do not write emergency captures to the Library (recipe mode)
          --force               Allow overwriting an existing output file

        OCR:
          --ocr <image> [--out <text.txt>] [--copy | --copy-text] [--json-blocks] [--force]
                                Recognize text locally; optionally save UTF-8 text to a file

        Automation:
          --recipe <name|id>    Run a saved recipe headlessly (interactive steps auto-confirm per step)
          --list-recipes        Print saved recipes as JSON
          --list-windows        Print open windows and monitors as JSON
          --mcp                 Run the MCP stdio server
          --help                Show this help

        App control:
          --exit                Ask the running desktop app to exit
          --reload              Ask the running desktop app to reload settings.json
          --data-dir <dir>      Use an isolated settings/Library/logs directory

        Exit codes:
          0  Success
          1  Runtime error
          2  Invalid arguments
          3  Output file already exists (use --force)
          4  Target not found (window, monitor, recipe, last region, clipboard image)

        Examples:
          PrintSync.exe --capture screen --out C:\temp\shot.png
          PrintSync.exe --capture region --region 100,100,640,480 --format jpg --quality 85 --out C:\temp\part.jpg
          PrintSync.exe --capture window --process notepad --with-ocr --format jpg --out C:\temp\win.jpg
          PrintSync.exe --ocr C:\temp\shot.png --json-blocks --out C:\temp\shot.txt
          PrintSync.exe --recipe "Docs" --no-library
        """;
}
