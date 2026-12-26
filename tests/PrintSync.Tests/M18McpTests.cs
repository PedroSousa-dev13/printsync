using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Ipc;
using PrintSync.Services.Mcp;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public sealed class M18McpTests
{
    private sealed class FakeOcrProvider : IOcrProvider
    {
        public string Name => "FakeOcr";
        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OcrResult
            {
                Text = "hello world",
                Lines = ["hello world"],
                Blocks = [new OcrBlock { Text = "hello", X = 3, Y = 4, Width = 30, Height = 12, Confidence = 0.91 }],
                ImageWidth = 100,
                ImageHeight = 50,
                ProviderName = "FakeOcr"
            });
    }

    private sealed class FakeHost : IDisposable
    {
        public AppSettings Settings { get; } = new();
        public List<WindowInfo> Windows { get; } = [];
        public WindowInfo? Active { get; set; }
        public List<MonitorInfo> Monitors { get; } =
            [new MonitorInfo(0, "\\\\.\\DISPLAY1", "Monitor 1", new Rectangle(0, 0, 1920, 1080), new Rectangle(0, 0, 1920, 1040), true, 1.0)];
        public Func<Rectangle, bool, Bitmap>? CaptureRegion { get; set; }
        public Func<WindowInfo, AppSettings, Bitmap>? CaptureWindow { get; set; }
        public Func<Task<byte[]?>>? Clipboard { get; set; }
        public Func<byte[], int, int, string, string, string, CaptureRecord?>? LibrarySaver { get; set; }
        public Func<CaptureRecipe, Task<RecipeRunResult>>? RecipeRunner { get; set; }
        public bool SupportsInteractiveRecipes { get; set; }
        public string CaptureDir { get; } = Path.Combine(Path.GetTempPath(), "PrintSync-McpTest-" + Guid.NewGuid().ToString("N"));

        public McpToolHost Build() => new()
        {
            SettingsProvider = () => Settings,
            WindowsProvider = () => Windows,
            ActiveWindowProvider = () => Active,
            MonitorsProvider = () => Monitors,
            ResolveWindow = hwnd => Windows.FirstOrDefault(w => w.Handle == hwnd),
            CaptureRegion = (r, c) => (CaptureRegion ?? ((rect, _) => MakeBitmap(rect.Width, rect.Height, Color.White)))(r, c),
            CaptureWindow = (w, s) => (CaptureWindow ?? ((win, _) => MakeBitmap(Math.Max(1, win.Rect.Width), Math.Max(1, win.Rect.Height), Color.White)))(w, s),
            ClipboardImageProvider = () => (Clipboard ?? (() => Task.FromResult<byte[]?>(null)))(),
            CaptureDirectoryProvider = () => CaptureDir,
            LibrarySaver = (png, w, h, mode, title, proc) => LibrarySaver?.Invoke(png, w, h, mode, title, proc),
            RecipeRunner = recipe => RecipeRunner is not null
                ? RecipeRunner(recipe)
                : Task.FromResult(new RecipeRunResult { Success = false, Error = "Recipe runner not configured." }),
            SupportsInteractiveRecipes = SupportsInteractiveRecipes
        };

        public void Dispose()
        {
            try { if (Directory.Exists(CaptureDir)) Directory.Delete(CaptureDir, true); } catch { }
        }
    }

    private static Bitmap MakeBitmap(int width, int height, Color color)
    {
        var bmp = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(color);
        return bmp;
    }

    private static void AssertColor(Color expected, Color actual) =>
        Assert.Equal(expected.ToArgb(), actual.ToArgb());

    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string? TextOf(JsonNode node, int index = 0) => node["content"]?[index]?["text"]?.GetValue<string>();

    private static bool IsError(JsonNode node) => node["isError"]?.GetValue<bool>() ?? false;

    private static Bitmap ImageFromNode(JsonNode node, int index = 1)
    {
        string base64 = node["content"]![index]!["data"]!.GetValue<string>();
        return new Bitmap(new MemoryStream(Convert.FromBase64String(base64), writable: false));
    }

    // ----- McpProtocol clientInfo -----

    [Fact]
    public void McpProtocol_CapturesSanitizedClientInfo()
    {
        string toolsJson = """[{"name":"fake","description":"t","inputSchema":{"type":"object"}}]""";
        var mcp = new McpProtocol((_, _) => Task.FromResult<JsonNode>(new JsonObject()), toolsJson);
        Assert.Null(mcp.ClientName);

        string raw = new string('A', 200) + "\n" + new string('B', 20);
        string init = mcp.HandleLine(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new { protocolVersion = "2024-11-05", clientInfo = new { name = " " + raw + " ", version = "1.0" } }
        }))!;
        Assert.Contains("\"protocolVersion\":\"2024-11-05\"", init);
        Assert.Equal(new string('A', 120), mcp.ClientName);
    }

    // ----- McpBridge -----

    [Fact]
    public async Task McpBridge_RoutesToLiveInstanceAndHandlesFallbacks()
    {
        var calls = new List<(string Cmd, string Payload)>();
        Func<string, object?, int, Task<IpcResponse>> live = (cmd, payload, _) =>
        {
            calls.Add((cmd, JsonSerializer.Serialize(payload)));
            if (cmd == "ping") return Task.FromResult(IpcResponse.Success("p", new { version = "1" }));
            return Task.FromResult(IpcResponse.Success("c",
                JsonNode.Parse("""{"content":[{"type":"text","text":"live"}],"isError":false}""")!));
        };
        bool localCalled = false;
        JsonElement args = Args("{}");

        JsonNode node = await McpBridge.CallWithFallbackAsync("pipe", "list_windows", args, "Claude",
            (_, _, _) => { localCalled = true; return Task.FromResult(McpBridge.ErrorNode("local")); }, live);
        Assert.False(localCalled);
        Assert.False(IsError(node));
        Assert.Equal("live", TextOf(node));
        Assert.Equal(2, calls.Count);
        Assert.Equal("ping", calls[0].Cmd);
        Assert.Contains("list_windows", calls[1].Payload);
        Assert.Contains("Claude", calls[1].Payload);

        JsonNode fallback = await McpBridge.CallWithFallbackAsync("pipe", "list_windows", args, "Claude",
            (_, _, client) => { localCalled = true; return Task.FromResult(McpBridge.ErrorNode("local:" + client)); },
            (_, _, _) => throw new IOException("no pipe"));
        Assert.True(localCalled);
        Assert.Equal("local:Claude", TextOf(fallback));

        localCalled = false;
        JsonNode rejected = await McpBridge.CallWithFallbackAsync("pipe", "capture_screen", args, null,
            (_, _, _) => { localCalled = true; return Task.FromResult(McpBridge.ErrorNode("local")); },
            (cmd, _, _) => Task.FromResult(cmd == "ping" ? IpcResponse.Success("p") : IpcResponse.Fail("c", "MCP disabled")));
        Assert.False(localCalled);
        Assert.True(IsError(rejected));
        Assert.Contains("MCP disabled", TextOf(rejected));

        localCalled = false;
        JsonNode timedOut = await McpBridge.CallWithFallbackAsync("pipe", "capture_screen", args, null,
            (_, _, _) => { localCalled = true; return Task.FromResult(McpBridge.ErrorNode("local")); },
            (cmd, _, _) => cmd == "ping"
                ? Task.FromResult(IpcResponse.Success("p"))
                : throw new TimeoutException("too slow"));
        Assert.False(localCalled);
        Assert.True(IsError(timedOut));
        Assert.Contains("did not respond", TextOf(timedOut));
    }

    [Fact]
    public async Task McpBridge_RealNamedPipeRoundtripWithLargePayload()
    {
        string pipeName = "PrintSyncMcpTest-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource();
        string bigBase64 = Convert.ToBase64String(new byte[3 * 1024 * 1024]);
        int mcpCalls = 0;

        Task serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested && mcpCalls < 2)
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 8,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(cts.Token).ConfigureAwait(false);
                byte[]? frame = await InstanceProtocol.ReadFrameAsync(server, InstanceProtocol.MaxPayloadBytes, cts.Token).ConfigureAwait(false);
                if (frame is null) continue;
                IpcRequest? req = InstanceProtocol.DecodeRequest(frame);
                if (req is null) continue;

                object? data = req.Cmd == "ping"
                    ? new { version = "test" }
                    : new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = bigBase64 }),
                        ["isError"] = false
                    };
                if (req.Cmd == "mcp_call") mcpCalls++;
                await InstanceProtocol.WriteFrameAsync(server, InstanceProtocol.EncodeResponse(req.Id, true, data), cts.Token).ConfigureAwait(false);
            }
        });

        try
        {
            JsonElement args = Args("{}");
            for (int i = 0; i < 2; i++)
            {
                JsonNode node = await McpBridge.CallWithFallbackAsync(pipeName, "capture_screen", args, "TestClient",
                    (_, _, _) => throw new InvalidOperationException("fallback should not run"),
                    timeoutMs: 10_000, handshakeTimeoutMs: 2_000);
                Assert.False(IsError(node));
                Assert.Equal(bigBase64, TextOf(node));
            }
        }
        finally
        {
            cts.Cancel();
            try { await serverTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }
    }

    // ----- McpPrivacy / WindowSessionRegistry -----

    [Fact]
    public void McpPrivacy_RedactRectanglesPaintsBlackClipped()
    {
        using var bitmap = MakeBitmap(100, 80, Color.White);
        int painted = McpPrivacy.RedactRectangles(bitmap, 0, 0,
            [new Rectangle(20, 10, 30, 25), new Rectangle(90, 60, 50, 50), new Rectangle(-10, 0, 5, 5)]);
        Assert.Equal(2, painted);
        AssertColor(Color.Black, bitmap.GetPixel(25, 15));
        AssertColor(Color.Black, bitmap.GetPixel(49, 34));
        AssertColor(Color.White, bitmap.GetPixel(50, 15));
        AssertColor(Color.Black, bitmap.GetPixel(99, 79)); // clipped part of the second rect
        AssertColor(Color.White, bitmap.GetPixel(60, 60));
    }

    [Fact]
    public void WindowSessionRegistry_RegistersExpiresAndValidates()
    {
        DateTime now = new(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
        var registry = new WindowSessionRegistry(isAlive: h => h == new IntPtr(11), utcNow: () => now,
            lifetime: TimeSpan.FromMinutes(15));
        string id = registry.Register(new IntPtr(11));
        Assert.Equal("w1", id);
        Assert.Equal("w1", registry.Register(new IntPtr(11)));
        Assert.True(registry.TryResolve(id, out IntPtr handle, out _));
        Assert.Equal(new IntPtr(11), handle);

        now = now.AddMinutes(14);
        Assert.True(registry.TryResolve(id, out _, out _));
        now = now.AddMinutes(2);
        Assert.False(registry.TryResolve(id, out _, out string? expired));
        Assert.Contains("expired", expired);

        string deadId = registry.Register(new IntPtr(22));
        Assert.False(registry.TryResolve(deadId, out _, out string? deadError));
        Assert.Contains("no longer exists", deadError);
        Assert.False(registry.TryResolve("w999", out _, out string? unknown));
        Assert.Contains("list_windows", unknown);
    }

    // ----- PrintSyncTools -----

    [Fact]
    public async Task PrintSyncTools_ListWindowsAssignsStableIdsAndFiltersMinimized()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        var registry = new WindowSessionRegistry(isAlive: _ => true);
        using var tools = new PrintSyncTools(ocr, host.Build(), registry);

        host.Windows.Add(new WindowInfo { Handle = new IntPtr(101), Title = "Docs", ProcessName = "notepad", Rect = new Rectangle(0, 0, 300, 200) });
        host.Windows.Add(new WindowInfo { Handle = new IntPtr(102), Title = "Vault", ProcessName = "KeePass", Rect = new Rectangle(10, 10, 200, 100), IsMinimized = true });
        host.Windows.Add(new WindowInfo { Handle = new IntPtr(103), Title = "Editor", ProcessName = "code", Rect = new Rectangle(400, 0, 500, 300) });
        host.Active = host.Windows[2];

        JsonNode result = await tools.CallAsync("list_windows", Args("{}"));
        Assert.False(IsError(result));
        JsonNode payload = JsonNode.Parse(TextOf(result)!)!;
        Assert.Equal(2, payload["windows"]!.AsArray().Count);
        Assert.Equal("w1", payload["windows"]![0]!["id"]!.GetValue<string>());
        Assert.Equal("notepad", payload["windows"]![0]!["processName"]!.GetValue<string>());
        Assert.False(payload["windows"]![0]!["active"]!.GetValue<bool>());
        Assert.True(payload["windows"]![1]!["active"]!.GetValue<bool>());
        Assert.Single(payload["monitors"]!.AsArray());
        Assert.Equal(1920, payload["monitors"]![0]!["bounds"]!["width"]!.GetValue<int>());

        JsonNode withMinimized = await tools.CallAsync("list_windows", Args("""{"include_minimized":true}"""));
        Assert.Equal(3, JsonNode.Parse(TextOf(withMinimized)!)!["windows"]!.AsArray().Count);
        Assert.Equal("w1", registry.Register(new IntPtr(101)));
    }

    [Fact]
    public async Task PrintSyncTools_CaptureScreen_RedactsSensitiveWindowsAndWarns()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var tools = new PrintSyncTools(ocr, host.Build(), new WindowSessionRegistry(isAlive: _ => true));
        host.Settings.PrivacyExcludedProcesses = ["KeePass"];
        host.Windows.Add(new WindowInfo
        {
            Handle = new IntPtr(55),
            Title = "KeePass Password Safe",
            ProcessName = "KeePass",
            Rect = new Rectangle(20, 30, 40, 25)
        });
        host.CaptureRegion = (r, _) => MakeBitmap(r.Width, r.Height, Color.White);

        string baseArgs = """{"region":{"x":0,"y":0,"width":100,"height":100},"save_to_library":false""";
        JsonNode warned = await tools.CallAsync("capture_screen", Args(baseArgs + "}"));
        Assert.False(IsError(warned));
        Assert.Contains("KeePass", TextOf(warned));
        using (Bitmap preview = ImageFromNode(warned))
            AssertColor(Color.White, preview.GetPixel(30, 40)); // warning only, pixels untouched

        JsonNode redacted = await tools.CallAsync("capture_screen", Args(baseArgs + ""","redact_sensitive_windows":true}"""));
        Assert.False(IsError(redacted));
        Assert.Equal(1, JsonNode.Parse(TextOf(redacted)!)!["redactedSensitiveWindows"]!.GetValue<int>());
        using (Bitmap preview = ImageFromNode(redacted))
        {
            AssertColor(Color.Black, preview.GetPixel(30, 40));
            AssertColor(Color.White, preview.GetPixel(80, 80));
        }
    }

    [Fact]
    public async Task PrintSyncTools_CaptureScreen_SupportsMonitorRegionCursorAndLibrarySave()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var tools = new PrintSyncTools(ocr, host.Build());

        Rectangle? captured = null;
        bool? cursor = null;
        host.CaptureRegion = (r, c) => { captured = r; cursor = c; return MakeBitmap(r.Width, r.Height, Color.CornflowerBlue); };
        host.LibrarySaver = (_, w, h, _, _, _) => new CaptureRecord { Id = 42, Width = w, Height = h };

        JsonNode byMonitor = await tools.CallAsync("capture_screen", Args("""{"monitor":0,"include_cursor":true}"""));
        Assert.False(IsError(byMonitor));
        Assert.Equal(new Rectangle(0, 0, 1920, 1080), captured);
        Assert.True(cursor);
        JsonNode summary = JsonNode.Parse(TextOf(byMonitor)!)!;
        Assert.True(summary["savedToLibrary"]!.GetValue<bool>());
        Assert.Equal(42, summary["libraryId"]!.GetValue<long>());
        Assert.True(File.Exists(summary["path"]!.GetValue<string>()));

        JsonNode invalidMonitor = await tools.CallAsync("capture_screen", Args("""{"monitor":9}"""));
        Assert.True(IsError(invalidMonitor));
        JsonNode invalidRegion = await tools.CallAsync("capture_screen", Args("""{"region":{"x":0,"y":0,"width":0,"height":10}}"""));
        Assert.True(IsError(invalidRegion));
    }

    [Fact]
    public async Task PrintSyncTools_CaptureWindow_BlocksSensitiveProcessAndResolvesId()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        var registry = new WindowSessionRegistry(isAlive: _ => true);
        using var tools = new PrintSyncTools(ocr, host.Build(), registry);

        var sensitive = new WindowInfo { Handle = new IntPtr(7), Title = "1Password", ProcessName = "1Password", Rect = new Rectangle(0, 0, 200, 150) };
        var docs = new WindowInfo { Handle = new IntPtr(8), Title = "API Docs - Chrome", ProcessName = "chrome", Rect = new Rectangle(10, 20, 320, 240) };
        host.Windows.Add(sensitive);
        host.Windows.Add(docs);
        host.Settings.PrivacyExcludedProcesses = ["1Password"];
        string docsId = registry.Register(docs.Handle);

        int captures = 0;
        host.CaptureWindow = (_, _) => { captures++; return MakeBitmap(320, 240, Color.Green); };

        JsonNode blocked = await tools.CallAsync("capture_window", Args("""{"process_name":"1Password"}"""));
        Assert.True(IsError(blocked));
        Assert.Contains("privacy", TextOf(blocked));
        Assert.Equal(0, captures);

        JsonNode byId = await tools.CallAsync("capture_window", Args($"{{\"window_id\":\"{docsId}\",\"save_to_library\":false}}"));
        Assert.False(IsError(byId), TextOf(byId));
        Assert.Equal(1, captures);
        Assert.Equal("window", JsonNode.Parse(TextOf(byId)!)!["mode"]!.GetValue<string>());

        JsonNode byRegex = await tools.CallAsync("capture_window", Args("""{"title_regex":"API Docs","save_to_library":false}"""));
        Assert.False(IsError(byRegex), TextOf(byRegex));
        Assert.Equal(2, captures);

        JsonNode ambiguous = await tools.CallAsync("capture_window", Args($$"""{"window_id":"{{docsId}}","title_regex":"Docs"}"""));
        Assert.True(IsError(ambiguous));
        Assert.Contains("exactly one", TextOf(ambiguous));
        Assert.Equal(2, captures);
    }

    [Fact]
    public async Task PrintSyncTools_CaptureLastRegionAndClipboard()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var tools = new PrintSyncTools(ocr, host.Build());
        host.Settings.LastCapturedRegion = "10,20,120,80";
        host.CaptureRegion = (r, _) => { Assert.Equal(new Rectangle(10, 20, 120, 80), r); return MakeBitmap(120, 80, Color.Yellow); };

        JsonNode last = await tools.CallAsync("capture_last_region", Args("""{"save_to_library":false}"""));
        Assert.False(IsError(last));
        Assert.Equal("last_region", JsonNode.Parse(TextOf(last)!)!["mode"]!.GetValue<string>());

        using var clip = MakeBitmap(60, 40, Color.Red);
        byte[] clipPng = ScreenCapture.ToPng(clip);
        host.Clipboard = () => Task.FromResult<byte[]?>(clipPng);
        JsonNode clipboard = await tools.CallAsync("capture_clipboard", Args("""{"save_to_library":false}"""));
        Assert.False(IsError(clipboard));
        Assert.Equal("clipboard", JsonNode.Parse(TextOf(clipboard)!)!["mode"]!.GetValue<string>());

        host.Clipboard = () => Task.FromResult<byte[]?>(null);
        Assert.True(IsError(await tools.CallAsync("capture_clipboard", Args("{}"))));
    }

    [Fact]
    public async Task PrintSyncTools_OcrImage_ValidatesBase64AndIncludeBoxes()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var tools = new PrintSyncTools(ocr, host.Build()) { MaxBase64Length = 64 };

        Assert.True(IsError(await tools.CallAsync("ocr_image", Args("""{"image_base64":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"}"""))));
        JsonNode plain = await tools.CallAsync("ocr_image", Args("""{"image_base64":"AAAA"}"""));
        Assert.False(IsError(plain));
        Assert.Equal("hello world", TextOf(plain));

        JsonNode boxes = await tools.CallAsync("ocr_image", Args("""{"image_base64":"AAAA","include_boxes":true}"""));
        Assert.False(IsError(boxes));
        JsonNode payload = JsonNode.Parse(TextOf(boxes)!)!;
        Assert.Equal("hello world", payload["text"]!.GetValue<string>());
        Assert.Equal(3, payload["blocks"]![0]!["x"]!.GetValue<double>());
        Assert.Equal(0.91, payload["blocks"]![0]!["confidence"]!.GetValue<double>(), 4);
        Assert.True(IsError(await tools.CallAsync("ocr_image", Args("{}"))));
    }

    [Fact]
    public async Task PrintSyncTools_RespectsMcpDisabled()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var tools = new PrintSyncTools(ocr, host.Build());
        host.Settings.McpEnabled = false;
        foreach (string tool in new[] { "list_windows", "capture_screen", "ocr_image", "list_recipes", "run_recipe" })
        {
            JsonNode result = await tools.CallAsync(tool, Args("{}"));
            Assert.True(IsError(result), tool);
            // The refusal is localized: match the active language's Mcp_DisabledMessage instead of a
            // hard-coded English word (the test machine may run in Portuguese).
            Assert.Contains(PrintSync.Services.Localization.Localizer.Instance.Get("Mcp_DisabledMessage"),
                TextOf(result), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PrintSyncTools_RunRecipeEnforcesMcpRulesAndListsEnabled()
    {
        using var host = new FakeHost();
        using var ocr = new OcrService([new FakeOcrProvider()]);
        using var tools = new PrintSyncTools(ocr, host.Build());
        int runs = 0;
        host.RecipeRunner = _ =>
        {
            runs++;
            return Task.FromResult(new RecipeRunResult
            {
                Success = true,
                TextResult = "done",
                StepsLog = [new RecipeStepLog { Index = 0, Type = "Capture", Status = "ok" }]
            });
        };

        var automatic = new CaptureRecipe { Id = "auto-1", Name = "Auto", McpEnabled = true, Mode = "fullscreen", PostAction = CaptureRecipe.PostCopy };
        var disabled = new CaptureRecipe { Id = "off-1", Name = "Off", McpEnabled = false, Mode = "fullscreen" };
        var interactive = new CaptureRecipe
        {
            Id = "int-1",
            Name = "Interactive",
            McpEnabled = true,
            Steps = [new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "region" }]
        };
        host.Settings.Recipes = [automatic, disabled, interactive];

        JsonNode listed = await tools.CallAsync("list_recipes", Args("{}"));
        Assert.False(IsError(listed));
        JsonNode recipes = JsonNode.Parse(TextOf(listed)!)!["recipes"]!;
        Assert.Equal(2, recipes.AsArray().Count);
        Assert.False(recipes[0]!["interactive"]!.GetValue<bool>());
        Assert.True(recipes[1]!["interactive"]!.GetValue<bool>());

        JsonNode ok = await tools.CallAsync("run_recipe", Args("""{"recipe":"Auto"}"""));
        Assert.False(IsError(ok));
        Assert.Equal("done", JsonNode.Parse(TextOf(ok)!)!["text"]!.GetValue<string>());
        Assert.Equal(1, runs);

        Assert.True(IsError(await tools.CallAsync("run_recipe", Args("""{"recipe":"Off"}"""))));
        Assert.True(IsError(await tools.CallAsync("run_recipe", Args("""{"recipe":"Interactive"}"""))));
        Assert.Equal(1, runs);

        host.Settings.McpAllowInteractiveRecipes = true;
        Assert.True(IsError(await tools.CallAsync("run_recipe", Args("""{"recipe":"Interactive"}""")))); // no live UI host
        host.SupportsInteractiveRecipes = true;
        using var liveTools = new PrintSyncTools(ocr, host.Build());
        JsonNode interactiveResult = await liveTools.CallAsync("run_recipe", Args("""{"recipe":"int-1"}"""));
        Assert.False(IsError(interactiveResult), TextOf(interactiveResult));
        Assert.Equal(2, runs);
        Assert.True(IsError(await tools.CallAsync("run_recipe", Args("""{"recipe":"Missing"}"""))));
    }
}
