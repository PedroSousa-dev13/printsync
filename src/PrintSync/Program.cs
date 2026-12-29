using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Cli;
using PrintSync.Services.Destinations;
using PrintSync.Services.Export;
using PrintSync.Services.Ipc;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Mcp;
using PrintSync.Services.Ocr;
using PrintSync.Services.Theme;

namespace PrintSync;

/// <summary>
/// Entry point: launches the single-instance WPF app by default (forwarding commands to an already
/// running instance for the same data directory), or runs headless CLI / MCP / IPC control commands.
/// </summary>
public static class Program
{
    private const int AttachParentProcess = -1;
    private static readonly JsonSerializerOptions JsonOut = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private sealed class CliExitException(int exitCode, string error) : Exception(error)
    {
        public int ExitCode { get; } = exitCode;
    }

    [STAThread]
    public static int Main(string[] args)
    {
        CliOptions options = CliOptions.Parse(args);
        if (!string.IsNullOrWhiteSpace(options.DataDirectoryOverride))
            AppSettings.DataDirectoryOverride = options.DataDirectoryOverride;

        if (options.Mode == CliMode.RunApp && options.Error is null)
            return RunDesktopApp(options);

        Console.OutputEncoding = Encoding.UTF8;
        AttachConsole(AttachParentProcess); // Best-effort console attach for WinExe from cmd/PowerShell.

        int code;
        try
        {
            if (options.Error is not null)
            {
                WriteJson(new { ok = false, error = options.Error, code = "invalid_arguments" });
                code = CliHelp.ExitInvalidArgs;
            }
            else
            {
                code = options.Mode switch
                {
                    CliMode.Help => RunHelp(),
                    CliMode.ListWindows => RunListWindows(),
                    CliMode.ListRecipes => RunListRecipes(),
                    CliMode.Recipe => RunRecipeAsync(options).GetAwaiter().GetResult(),
                    CliMode.Capture => RunCaptureAsync(options).GetAwaiter().GetResult(),
                    CliMode.Ocr => RunOcrAsync(options).GetAwaiter().GetResult(),
                    CliMode.ExitApp => RunIpcControlAsync("exit"),
                    CliMode.ReloadConfig => RunIpcControlAsync("reload_settings"),
                    CliMode.Mcp => RunMcp(),
                    _ => CliHelp.ExitInvalidArgs
                };
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Headless CLI error", ex);
            Console.Error.WriteLine(JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOut));
            code = CliHelp.ExitError;
        }

        Console.Out.Flush();
        Console.Error.Flush();
        // Exit immediately after flushing: ONNX/WinForms background threads must never keep a CLI script waiting.
        Environment.Exit(code);
        return code;
    }

    private static void WriteJson(object payload) => Console.WriteLine(JsonSerializer.Serialize(payload, JsonOut));

    private static int RunDesktopApp(CliOptions options)
    {
        Directory.CreateDirectory(AppSettings.DataDirectory);
        AppLog.Initialize();
        AppLog.Info($"Launch requested (version={AppVersion.Current}, dataDir={AppSettings.DataDirectory}, minimized={options.StartMinimized})");

        var mutex = new Mutex(initiallyOwned: false, name: InstanceIdentity.MutexName);
        bool ownsMutex = false;
        try
        {
            try { ownsMutex = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { ownsMutex = true; }

            if (!ownsMutex)
            {
                if (options.StartMinimized)
                {
                    AppLog.Info("Another instance is already running; --minimized launch exits quietly.");
                    return 0;
                }

                AppLog.Info("Another instance is running; forwarding command via IPC.");
                string cmd = options.OpenFile is not null ? "open_file" : "show";
                object? payload = options.OpenFile is not null ? new { path = options.OpenFile } : null;

                IpcResponse? response = null;
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    try
                    {
                        response = IpcClient.SendAsync(InstanceIdentity.PipeName, cmd, payload, timeoutMs: 5000)
                            .GetAwaiter().GetResult();
                        break;
                    }
                    catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
                    {
                        AppLog.Warn($"IPC forward attempt {attempt} failed: {ex.Message}");
                        if (attempt < 3) Thread.Sleep(600);
                    }
                }

                if (response is not null && response.Ok) return 0;
                try { Localizer.Instance.SetLanguagePreference(AppSettings.Load().Language); }
                catch (Exception ex) { AppLog.Warn("Could not load the language preference for the duplicate-instance dialog", ex); }
                MessageBox.Show(
                    Localizer.Instance.Get("Program_AlreadyRunningNoResponse"),
                    "PrintSync", MessageBoxButton.OK, MessageBoxImage.Information);
                return 1;
            }

            App.StartMinimized = options.StartMinimized;
            App.OpenFilePath = options.OpenFile;
            var app = new App();
            app.InitializeComponent();
            ThemeService.Apply(AppSettings.Load().UiTheme);
            var main = new MainWindow();
            app.MainWindow = main;

            if (options.StartMinimized)
            {
                // Create the HWND (running OnSourceInitialized to register hotkeys/IPC) without showing the window.
                _ = new WindowInteropHelper(main).EnsureHandle();
            }
            else
            {
                main.Show();
            }

            int exitCode = app.Run();
            AppLog.Info($"Application exited with code {exitCode}");
            return exitCode;
        }
        catch (Exception ex)
        {
            AppLog.Error("Fatal error starting desktop app", ex);
            return 1;
        }
        finally
        {
            AppLog.Shutdown();
            if (ownsMutex)
            {
                try { mutex.ReleaseMutex(); } catch { }
            }
            mutex.Dispose();
        }
    }

    private static int RunIpcControlAsync(string command)
    {
        try
        {
            IpcResponse response = IpcClient.SendAsync(InstanceIdentity.PipeName, command, null, timeoutMs: 3000)
                .GetAwaiter().GetResult();
            WriteJson(new { ok = response.Ok, running = true, error = response.Error });
            return response.Ok ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        {
            // Idempotent control: asking to exit an app that is not running is already satisfied.
            WriteJson(new { ok = true, running = false });
            return 0;
        }
    }

    private static int RunMcp()
    {
        PrintSyncTools? localTools = null;
        try
        {
            McpProtocol? protocol = null;
            protocol = new McpProtocol(
                (name, args) => McpBridge.CallWithFallbackAsync(
                    InstanceIdentity.PipeName,
                    name,
                    args,
                    protocol?.ClientName,
                    (tool, toolArgs, clientName) =>
                    {
                        // Only created when no live desktop instance answers the handshake.
                        localTools ??= new PrintSyncTools(null, new McpToolHost
                        {
                            RecipeRunner = RunStandaloneMcpRecipeAsync
                        });
                        return localTools.CallAsync(tool, toolArgs, clientName);
                    }),
                PrintSyncTools.ToolsJson);
            protocol.Run(Console.In, Console.Out);
            return 0;
        }
        finally
        {
            localTools?.Dispose();
        }
    }

    private static async Task<RecipeRunResult> RunStandaloneMcpRecipeAsync(CaptureRecipe recipe)
    {
        AppSettings settings = AppSettings.Load();
        using var ocr = OcrService.CreateDefault();
        using var upload = new UploadService();
        var history = new HistoryStore(settings.MaxHistory);
        var destDeps = new DestinationDependencies
        {
            SettingsProvider = () => settings,
            History = history,
            Ocr = ocr,
            Upload = upload
        };
        var deps = new RecipePipelineDependencies
        {
            Ocr = ocr,
            Headless = true,
            SettingsProvider = () => settings,
            DestinationDeps = destDeps,
            CaptureAsync = (step, ct) => CaptureStandaloneMcpRecipeStepAsync(step, settings, ct),
            EmergencySave = (png, title) =>
            {
                using var bmp = new Bitmap(new MemoryStream(png, writable: false));
                history.Add(png, bmp.Width, bmp.Height, "Recipe", title ?? "", "");
            }
        };
        return await RecipePipelineRunner.RunAsync(recipe.Clone(), deps).ConfigureAwait(false);
    }

    private static async Task<Bitmap?> CaptureStandaloneMcpRecipeStepAsync(RecipeStep step, AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (step.Mode)
        {
            case "clipboard":
            {
                byte[]? png = await ClipboardHelper.TryGetImageAsync().ConfigureAwait(false);
                if (png is null || png.Length == 0) throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_ClipboardNoImage"));
                return new Bitmap(new MemoryStream(png, writable: false));
            }
            case "last_region":
                return CaptureLastRegion(settings, settings.CaptureMousepointer, out _);
            case "fullscreen":
                return ScreenCapture.CaptureVirtualScreen();
            default:
                throw new InvalidOperationException(Localizer.Instance.Get("Recipe_Error_InteractiveCaptureRequiresDesktop"));
        }
    }

    private static int RunHelp()
    {
        Console.WriteLine(CliHelp.Build());
        return CliHelp.ExitOk;
    }

    private static int RunListWindows()
    {
        List<WindowInfo> windows = WindowCapture.GetWindows();
        WindowInfo? active = WindowCapture.GetActiveWindowInfo();
        var monitors = Monitors.GetMonitors();
        WriteJson(new
        {
            ok = true,
            windows = windows.Select((w, i) => new
            {
                id = "w" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                title = w.Title,
                processName = w.ProcessName,
                bounds = new { x = w.Rect.X, y = w.Rect.Y, width = w.Rect.Width, height = w.Rect.Height },
                minimized = WindowCapture.IsWindowMinimized(w.Handle),
                active = active is not null && active.Handle == w.Handle
            }),
            monitors = monitors.Select(m => new
            {
                index = m.Index,
                x = m.Bounds.X,
                y = m.Bounds.Y,
                width = m.Bounds.Width,
                height = m.Bounds.Height,
                primary = m.IsPrimary,
                dpi = m.DpiScale
            })
        });
        return CliHelp.ExitOk;
    }

    private static int RunListRecipes()
    {
        AppSettings settings = AppSettings.Load();
        WriteJson(new
        {
            ok = true,
            recipes = settings.Recipes.Select(r => new
            {
                id = r.Id,
                name = r.Name,
                hotkey = r.Hotkey,
                mcpEnabled = r.McpEnabled,
                showInTrayMenu = r.ShowInTrayMenu,
                steps = RecipeMigrator.ToSteps(r).Select(s => s.Describe()).ToList()
            })
        });
        return CliHelp.ExitOk;
    }

    private static async Task<int> RunRecipeAsync(CliOptions options)
    {
        AppSettings settings = AppSettings.Load();
        CaptureRecipe? recipe = settings.Recipes.FirstOrDefault(r =>
            r.Name.Equals(options.RecipeName, StringComparison.OrdinalIgnoreCase) ||
            r.Id.Equals(options.RecipeName, StringComparison.OrdinalIgnoreCase));
        if (recipe is null)
        {
            WriteJson(new { ok = false, error = "recipe_not_found", recipe = options.RecipeName });
            return CliHelp.ExitTargetNotFound;
        }

        using var ocr = OcrService.CreateDefault();
        using var upload = new UploadService();
        var history = new HistoryStore(settings.MaxHistory);
        var destDeps = new DestinationDependencies
        {
            SettingsProvider = () => settings,
            History = history,
            Ocr = ocr,
            Upload = upload
        };
        var deps = new RecipePipelineDependencies
        {
            Ocr = ocr,
            Headless = true,
            SettingsProvider = () => settings,
            DestinationDeps = destDeps,
            CaptureAsync = (step, ct) => CaptureForRecipeStepAsync(step, options, settings, ct),
            EmergencySave = options.NoLibrary ? null : (png, title) =>
            {
                using var bmp = new Bitmap(new MemoryStream(png, writable: false));
                history.Add(png, bmp.Width, bmp.Height, "Recipe", title, "");
            }
        };

        RecipeRunResult result = await RecipePipelineRunner.RunAsync(recipe.Clone(), deps).ConfigureAwait(false);
        if (options.CopyText && !string.IsNullOrWhiteSpace(result.TextResult))
            await ClipboardHelper.CopyTextAsync(result.TextResult).ConfigureAwait(false);

        WriteJson(new
        {
            ok = result.Success,
            cancelled = result.Cancelled,
            error = result.Error,
            path = result.SavedPath,
            url = result.Url,
            text = result.TextResult,
            emergencySaved = result.EmergencySaved,
            steps = result.StepsLog.Select(l => new
            {
                index = l.Index,
                type = l.Type,
                status = l.Status,
                message = l.Message,
                elapsedMs = l.ElapsedMs
            })
        });
        return result.Success ? CliHelp.ExitOk : CliHelp.ExitError;
    }

    private static async Task<Bitmap?> CaptureForRecipeStepAsync(RecipeStep step, CliOptions options, AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (step.Mode)
        {
            case "clipboard":
            {
                byte[]? png = await ClipboardHelper.TryGetImageAsync().ConfigureAwait(false);
                if (png is null || png.Length == 0) throw new CliExitException(CliHelp.ExitTargetNotFound, "clipboard_no_image");
                return new Bitmap(new MemoryStream(png, writable: false));
            }
            case "last_region":
                return CaptureLastRegion(settings, options.IncludeCursor, out _);
            case "window":
                return CaptureWindowTarget(options, settings);
            case "fullscreen":
                return CaptureScreenTarget(options, settings);
            default:
                if (!CliOptions.TryParseRegion(options.RegionSpec, out int rx, out int ry, out int rw, out int rh))
                    throw new CliExitException(CliHelp.ExitInvalidArgs, "interactive_region_requires_desktop_app_or_region_flag");
                return ScreenCapture.CaptureRegion(rx, ry, rw, rh, options.IncludeCursor);
        }
    }

    private static async Task<int> RunCaptureAsync(CliOptions options)
    {
        if (options.DelaySeconds > 0) await Task.Delay(TimeSpan.FromSeconds(options.DelaySeconds)).ConfigureAwait(false);
        AppSettings settings = AppSettings.Load();

        try
        {
            using Bitmap bmp = await CaptureCliBitmapAsync(options, settings).ConfigureAwait(false);
            CliCaptureWriteResult result = CliCaptureWriter.Write(bmp, options, settings);
            if (!result.Written)
            {
                WriteJson(new { ok = false, error = result.Error, path = result.FullPath });
                return result.ExitCode;
            }

            byte[] png = ScreenCapture.ToPng(bmp);
            if (options.CopyToClipboard)
                await ClipboardHelper.CopyImageAsync(png, settings.ClipboardFormats).ConfigureAwait(false);

            if (options.OutputPath is null && settings.TemplateUsesCounter)
            {
                try { settings.Save(); } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            }

            var payload = new Dictionary<string, object?>
            {
                ["ok"] = true,
                ["path"] = result.FullPath,
                ["width"] = bmp.Width,
                ["height"] = bmp.Height,
                ["format"] = ImageEncoder.Extension(result.Format)
            };

            if (options.WithOcr)
            {
                using var ocr = OcrService.CreateDefault();
                OcrResult ocrResult = await ocr.RecognizeAsync(png).ConfigureAwait(false);
                string text = ocrResult.Text.Trim();
                payload["text"] = text;
                if (options.JsonBlocks) payload["blocks"] = ProjectBlocks(ocrResult);
                if (options.CopyText && text.Length > 0)
                    await ClipboardHelper.CopyTextAsync(text).ConfigureAwait(false);
            }

            WriteJson(payload);
            return CliHelp.ExitOk;
        }
        catch (CliExitException ex)
        {
            WriteJson(new { ok = false, error = ex.Message });
            return ex.ExitCode;
        }
    }

    private static async Task<Bitmap> CaptureCliBitmapAsync(CliOptions options, AppSettings settings)
    {
        // An explicit --region always selects a region capture, even if --capture screen was left as default.
        if (options.CaptureTarget == "region" || options.RegionSpec is not null)
        {
            if (!CliOptions.TryParseRegion(options.RegionSpec, out int x, out int y, out int w, out int h))
                throw new CliExitException(CliHelp.ExitInvalidArgs, "region_requires_coordinates");
            return ScreenCapture.CaptureRegion(x, y, w, h, options.IncludeCursor);
        }

        switch (options.CaptureTarget)
        {
            case "last_region":
                return CaptureLastRegion(settings, options.IncludeCursor, out _);
            case "clipboard":
            {
                byte[]? png = await ClipboardHelper.TryGetImageAsync().ConfigureAwait(false);
                if (png is null || png.Length == 0) throw new CliExitException(CliHelp.ExitTargetNotFound, "clipboard_no_image");
                return new Bitmap(new MemoryStream(png, writable: false));
            }
            case "window":
                return CaptureWindowTarget(options, settings);
            default:
                return CaptureScreenTarget(options, settings);
        }
    }

    private static Bitmap CaptureScreenTarget(CliOptions options, AppSettings settings)
    {
        _ = settings;
        if (options.MonitorIndex is int monitorIndex)
        {
            MonitorInfo? monitor = Monitors.GetMonitors().FirstOrDefault(m => m.Index == monitorIndex);
            if (monitor is null) throw new CliExitException(CliHelp.ExitTargetNotFound, "monitor_not_found");
            return ScreenCapture.CaptureRegion(monitor.Bounds.X, monitor.Bounds.Y, monitor.Bounds.Width, monitor.Bounds.Height, options.IncludeCursor);
        }
        return options.IncludeCursor
            ? ScreenCapture.CaptureRegion(WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY, WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight, true)
            : ScreenCapture.CaptureVirtualScreen();
    }

    private static Bitmap CaptureLastRegion(AppSettings settings, bool includeCursor, out Rectangle clipped)
    {
        var virtualBounds = new Rectangle(WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY, WindowCapture.VirtualScreenWidth, WindowCapture.VirtualScreenHeight);
        if (!PixelRegionHelper.TryParse(settings.LastCapturedRegion, out Rectangle region) ||
            PixelRegionHelper.Intersect(region, virtualBounds) is not Rectangle result)
            throw new CliExitException(CliHelp.ExitTargetNotFound, "no_last_region");
        clipped = result;
        return ScreenCapture.CaptureRegion(result.X, result.Y, result.Width, result.Height, includeCursor);
    }

    private static Bitmap CaptureWindowTarget(CliOptions options, AppSettings settings)
    {
        WindowInfo? target = FindWindowForCli(options);
        if (target is null) throw new CliExitException(CliHelp.ExitTargetNotFound, "window_not_found");
        return WindowCapture.Capture(target, settings);
    }

    private static WindowInfo? FindWindowForCli(CliOptions options)
    {
        bool hasFilter = !string.IsNullOrWhiteSpace(options.WindowTitleRegex) || !string.IsNullOrWhiteSpace(options.WindowProcess);
        if (!hasFilter) return WindowCapture.GetActiveWindowInfo();

        Regex? titleRegex = null;
        if (!string.IsNullOrWhiteSpace(options.WindowTitleRegex))
            titleRegex = new Regex(options.WindowTitleRegex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        string process = (options.WindowProcess ?? "").Trim();
        if (process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) process = process[..^4];

        foreach (WindowInfo window in WindowCapture.GetWindows())
        {
            if (titleRegex is not null)
            {
                bool matched;
                try { matched = titleRegex.IsMatch(window.Title ?? ""); }
                catch (RegexMatchTimeoutException) { matched = false; }
                if (!matched) continue;
            }
            if (process.Length > 0 && !string.Equals(window.ProcessName, process, StringComparison.OrdinalIgnoreCase)) continue;
            return window;
        }
        return null;
    }

    private static async Task<int> RunOcrAsync(CliOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.InputImage) || !File.Exists(options.InputImage))
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { ok = false, error = $"Image not found: {options.InputImage}" }, JsonOut));
            return CliHelp.ExitInvalidArgs;
        }

        string? textPath = null;
        if (!string.IsNullOrWhiteSpace(options.OutputPath))
        {
            textPath = Path.GetFullPath(options.OutputPath);
            if (!options.Force && File.Exists(textPath))
            {
                WriteJson(new { ok = false, error = "file_exists", path = textPath });
                return CliHelp.ExitFileExists;
            }
        }

        byte[] png = await File.ReadAllBytesAsync(options.InputImage).ConfigureAwait(false);
        using var ocr = OcrService.CreateDefault();
        OcrResult result = await ocr.RecognizeAsync(png).ConfigureAwait(false);
        string text = result.Text.Trim();
        if ((options.CopyToClipboard || options.CopyText) && text.Length > 0)
            await ClipboardHelper.CopyTextAsync(text).ConfigureAwait(false);

        if (textPath is not null)
        {
            string? dir = Path.GetDirectoryName(textPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(textPath, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);
        }

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["text"] = text,
            ["provider"] = result.ProviderName
        };
        if (textPath is not null) payload["textPath"] = textPath;
        if (options.JsonBlocks) payload["blocks"] = ProjectBlocks(result);
        WriteJson(payload);
        return CliHelp.ExitOk;
    }

    private static object ProjectBlocks(OcrResult result) => result.Blocks.Select(b => new
    {
        text = b.Text,
        x = Math.Round(b.X, 2),
        y = Math.Round(b.Y, 2),
        width = Math.Round(b.Width, 2),
        height = Math.Round(b.Height, 2),
        confidence = b.Confidence
    }).ToList();
}
