using System.Drawing;
using System.IO;
using PrintSync.Services.Capture;

namespace PrintSync.Services.Mcp;

/// <summary>
/// Injectable operations used by <see cref="PrintSyncTools"/>. The live MainWindow supplies
/// delegates bound to its in-memory settings, Library and recipe pipeline; the standalone
/// --mcp fallback uses the defaults below.
/// </summary>
public sealed class McpToolHost
{
    public Func<AppSettings> SettingsProvider { get; init; } = static () => AppSettings.Load();

    public Func<IReadOnlyList<WindowInfo>> WindowsProvider { get; init; } = static () => WindowCapture.GetWindows();

    public Func<WindowInfo?> ActiveWindowProvider { get; init; } = static () => WindowCapture.GetActiveWindowInfo();

    /// <summary>Resolves a live HWND to a fresh WindowInfo (used for window_id lookups).</summary>
    public Func<IntPtr, WindowInfo?> ResolveWindow { get; init; } = static hwnd => WindowCapture.GetWindowInfo(hwnd);

    public Func<IReadOnlyList<MonitorInfo>> MonitorsProvider { get; init; } = static () => Monitors.GetMonitors();

    public Func<Rectangle, bool, Bitmap> CaptureRegion { get; init; } =
        static (rect, cursor) => ScreenCapture.CaptureRegion(rect.X, rect.Y, rect.Width, rect.Height, cursor);

    public Func<WindowInfo, AppSettings, Bitmap> CaptureWindow { get; init; } =
        static (window, settings) => WindowCapture.Capture(window, settings);

    public Func<Task<byte[]?>> ClipboardImageProvider { get; init; } = static () => ClipboardHelper.TryGetImageAsync();

    /// <summary>Directory where MCP captures are written (default: DataDirectory/McpCaptures).</summary>
    public Func<string> CaptureDirectoryProvider { get; init; } =
        static () => Path.Combine(AppSettings.DataDirectory, "McpCaptures");

    /// <summary>Adds a capture to the Library; null when running standalone without a Library store.</summary>
    public Func<byte[], int, int, string, string, string, CaptureRecord?>? LibrarySaver { get; init; }

    /// <summary>Runs a recipe (live instance or standalone headless runner); null when recipes cannot run.</summary>
    public Func<CaptureRecipe, Task<RecipeRunResult>>? RecipeRunner { get; init; }

    /// <summary>True only in the live desktop instance, where interactive capture overlays can be shown.</summary>
    public bool SupportsInteractiveRecipes { get; init; }
}
