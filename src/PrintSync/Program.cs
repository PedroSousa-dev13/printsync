using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using PrintSync.Services;
using PrintSync.Services.Cli;
using PrintSync.Services.Export;
using PrintSync.Services.Ipc;
using PrintSync.Services.Logging;
using PrintSync.Services.Mcp;
using PrintSync.Services.Ocr;

namespace PrintSync;

/// <summary>
/// Entry point: launches the single-instance WPF app by default (forwarding commands to an already
/// running instance for the same data directory), or runs headless CLI / MCP / IPC control commands.
/// </summary>
public static class Program
{
    private const int AttachParentProcess = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    [STAThread]
    public static int Main(string[] args)
    {
        CliOptions options = CliOptions.Parse(args);
        if (!string.IsNullOrWhiteSpace(options.DataDirectoryOverride))
            AppSettings.DataDirectoryOverride = options.DataDirectoryOverride;

        if (options.Mode == CliMode.RunApp)
            return RunDesktopApp(options);

        Console.OutputEncoding = System.Text.Encoding.UTF8;
        AttachConsole(AttachParentProcess); // Best-effort console attach for WinExe from cmd/PowerShell.

        try
        {
            int code = options.Mode switch
            {
                CliMode.Capture => RunCaptureAsync(options).GetAwaiter().GetResult(),
                CliMode.Ocr => RunOcrAsync(options).GetAwaiter().GetResult(),
                CliMode.ExitApp => RunIpcControlAsync("exit"),
                CliMode.ReloadConfig => RunIpcControlAsync("reload_settings"),
                CliMode.Mcp => RunMcp(),
                _ => 2
            };
            Console.Out.Flush();
            Console.Error.Flush();
            return code;
        }
        catch (Exception ex)
        {
            AppLog.Error("Headless CLI error", ex);
            Console.Error.WriteLine(JsonSerializer.Serialize(new { ok = false, error = ex.Message }));
            Console.Out.Flush();
            Console.Error.Flush();
            return 1;
        }
    }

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
                MessageBox.Show(
                    "PrintSync is already running, but it did not respond to the request. Please try again from the system tray.",
                    "PrintSync", MessageBoxButton.OK, MessageBoxImage.Information);
                return 1;
            }

            App.StartMinimized = options.StartMinimized;
            App.OpenFilePath = options.OpenFile;
            var app = new App();
            app.InitializeComponent();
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
            Console.WriteLine(JsonSerializer.Serialize(new { ok = response.Ok, running = true, error = response.Error }));
            return response.Ok ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        {
            // Idempotent control: asking to exit an app that is not running is already satisfied.
            Console.WriteLine(JsonSerializer.Serialize(new { ok = true, running = false }));
            return 0;
        }
    }

    private static int RunMcp()
    {
        using var tools = new PrintSyncTools();
        var protocol = new McpProtocol((name, argsJson) => tools.CallAsync(name, argsJson), PrintSyncTools.ToolsJson);
        protocol.Run(Console.In, Console.Out);
        return 0;
    }

    private static async Task<int> RunCaptureAsync(CliOptions options)
    {
        if (options.DelaySeconds > 0) await Task.Delay(TimeSpan.FromSeconds(options.DelaySeconds)).ConfigureAwait(false);

        AppSettings settings = AppSettings.Load();
        using Bitmap bmp = CaptureTargetBitmap(options.CaptureTarget);
        CliCaptureWriteResult result = CliCaptureWriter.Write(bmp, options, settings);
        if (!result.Written)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = false,
                error = result.Error,
                path = result.FullPath
            }));
            Console.Out.Flush();
            Console.Error.Flush();
            return result.ExitCode;
        }

        if (options.CopyToClipboard) Clipboard.SetImage(ScreenCapture.FromPng(ScreenCapture.ToPng(bmp)));

        if (options.OutputPath is null && settings.TemplateUsesCounter)
        {
            try { settings.Save(); } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true,
            path = result.FullPath,
            width = bmp.Width,
            height = bmp.Height,
            format = ImageEncoder.Extension(result.Format)
        }));
        Console.Out.Flush();
        Console.Error.Flush();
        return 0;
    }

    private static async Task<int> RunOcrAsync(CliOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.InputImage) || !File.Exists(options.InputImage))
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { ok = false, error = $"Image not found: {options.InputImage}" }));
            Console.Out.Flush();
            Console.Error.Flush();
            return 2;
        }

        byte[] png = await File.ReadAllBytesAsync(options.InputImage).ConfigureAwait(false);
        using var ocr = OcrService.CreateDefault();
        OcrResult result = await ocr.RecognizeAsync(png).ConfigureAwait(false);
        string text = result.Text.Trim();
        if (options.CopyToClipboard && text.Length > 0) Clipboard.SetText(text);

        Console.WriteLine(JsonSerializer.Serialize(new { ok = true, text, provider = result.ProviderName }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.Out.Flush();
        Console.Error.Flush();
        return 0;
    }

    private static Bitmap CaptureTargetBitmap(string target)
    {
        if (target == "window")
        {
            IntPtr hwnd = GetForegroundWindow();
            var info = WindowCapture.GetWindows().FirstOrDefault(w => w.Handle == hwnd);
            if (info is not null) return WindowCapture.Capture(info);
        }
        return ScreenCapture.CaptureVirtualScreen();
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
