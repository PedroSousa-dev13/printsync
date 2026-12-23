using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using PrintSync.Services;
using PrintSync.Services.Cli;
using PrintSync.Services.Export;
using PrintSync.Services.Mcp;
using PrintSync.Services.Ocr;

namespace PrintSync;

/// <summary>
/// Entry point: launches the WPF app by default, or runs headless CLI / MCP stdio commands
/// when invoked with --capture, --ocr or --mcp.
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
        if (options.Mode == CliMode.RunApp)
        {
            App.StartMinimized = options.StartMinimized;
            App.OpenFilePath = options.OpenFile;
            var app = new App();
            app.InitializeComponent();
            app.Run();
            return 0;
        }

        Console.OutputEncoding = System.Text.Encoding.UTF8;
        AttachConsole(AttachParentProcess); // Best-effort console attach for WinExe from cmd/PowerShell.

        try
        {
            switch (options.Mode)
            {
                case CliMode.Capture:
                    return RunCaptureAsync(options).GetAwaiter().GetResult();
                case CliMode.Ocr:
                    return RunOcrAsync(options).GetAwaiter().GetResult();
                case CliMode.Mcp:
                {
                    using var tools = new PrintSyncTools();
                    var protocol = new McpProtocol((name, argsJson) => tools.CallAsync(name, argsJson), PrintSyncTools.ToolsJson);
                    protocol.Run(Console.In, Console.Out);
                    return 0;
                }
                default:
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { ok = false, error = ex.Message }));
            return 1;
        }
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
