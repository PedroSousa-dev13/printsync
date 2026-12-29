using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PrintSync.Controls;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Cli;
using PrintSync.Services.Diagnostics;
using PrintSync.Services.Ipc;
using PrintSync.Services.Logging;

namespace PrintSync.Tests;

public sealed class M10Tests : IDisposable
{
    private readonly string _tempDir;

    public M10Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "PrintSync.M10.Tests." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // ---------- Logging & redaction ----------

    [Fact]
    public async Task FileLogConcurrentWritesPreserveAllLinesAndCanBeReadWhileOpen()
    {
        string dir = Path.Combine(_tempDir, "logs");
        using var log = new FileLog(dir);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (int i = 0; i < 25; i++)
                log.Write("info", $"worker={worker} seq={i}");
        })));

        var all = log.ReadRecentLines(500);
        Assert.Equal(200, all.Count);
        Assert.All(all, line =>
        {
            Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} \[INFO\] \[T\d+\] worker=\d seq=\d+$", line);
        });

        var filtered = log.ReadRecentLines(10, "worker=3");
        Assert.NotEmpty(filtered);
        Assert.All(filtered, line => Assert.Contains("worker=3", line));
        Assert.True(log.ReadRecentLines(10, "worker=3").Count <= 10);

        // External reader must be able to open the active log file concurrently.
        string file = Directory.GetFiles(dir, "PrintSync-*.log").Single();
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Assert.True(fs.Length > 0);
    }

    [Fact]
    public void FileLogReadRecentLinesLimitsLargeFileToTailWithoutPartialFirstLine()
    {
        string dir = Path.Combine(_tempDir, "biglogs");
        Directory.CreateDirectory(dir);
        string todayFile = Path.Combine(dir, $"PrintSync-{DateTime.Now:yyyyMMdd}.log");
        const int lineCount = 160_000;
        string padding = new string('x', 40);
        using (var writer = new StreamWriter(todayFile, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            for (int i = 0; i < lineCount; i++)
                writer.WriteLine($"line={i:D6} {padding}");
        }

        using var log = new FileLog(dir);
        var lines = log.ReadRecentLines(lineCount);

        Assert.NotEmpty(lines);
        Assert.True(lines.Count < lineCount); // Large files are read from a bounded tail only.
        Assert.All(lines, line => Assert.Matches(@"^line=\d{6} x{40}$", line));
        Assert.Equal($"line={lineCount - 1:D6} {padding}", lines[^1]);

        var filtered = log.ReadRecentLines(5, $"line={lineCount - 3:D6}");
        Assert.Single(filtered);
        Assert.Equal($"line={lineCount - 3:D6} {padding}", filtered[0]);
    }

    [Fact]
    public void FileLogDeletesExpiredFilesOnStartup()
    {
        string dir = Path.Combine(_tempDir, "oldlogs");
        Directory.CreateDirectory(dir);
        string oldFile = Path.Combine(dir, "PrintSync-20200101.log");
        string recentFile = Path.Combine(dir, $"PrintSync-{DateTime.Now:yyyyMMdd}.log");
        File.WriteAllText(oldFile, "ancient");
        File.WriteAllText(recentFile, "today");
        File.SetLastWriteTime(oldFile, DateTime.Now.AddDays(-40));

        using var log = new FileLog(dir, maxDays: 14);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(recentFile));
    }

    [Fact]
    public void RedactSecretsMasksBearerTokensAndAssignmentsIncludingJson()
    {
        string input = "Auth: Bearer abcDEF123._-+/= password=hunter2 token: xyz987 {\"api_key\":\"sk-live-1234\"} normal=keep";
        string redacted = AppLog.RedactSecrets(input);

        Assert.DoesNotContain("abcDEF123", redacted);
        Assert.DoesNotContain("hunter2", redacted);
        Assert.DoesNotContain("xyz987", redacted);
        Assert.DoesNotContain("sk-live-1234", redacted);
        Assert.Contains("Bearer ***", redacted);
        Assert.Contains("normal=keep", redacted);
        Assert.Equal("", AppLog.RedactSecrets(null));
    }

    [Fact]
    public void DiagnosticsReportBuildsRedactedSummary()
    {
        var snapshot = new DiagnosticsSnapshot(
            "1.2.0", "Windows 10.0.26300 (64 bit)", "C:\\Data", "en", "png", "http",
            "VirtualScreen 1920x1080", new[] { "region: Ctrl+Shift+S -> OK (token=abc12345)" },
            new[] { "en-US" }, new[] { "line with secret=topsecret99" });

        string report = DiagnosticsReport.Build(snapshot);
        Assert.Contains("PrintSync Diagnostics", report);
        Assert.Contains("1.2.0", report);
        Assert.Contains("en-US", report);
        Assert.DoesNotContain("abc12345", report);
        Assert.DoesNotContain("topsecret99", report);
    }

    // ---------- Instance identity & IPC framing ----------

    [Fact]
    public void InstanceIdentityScopesByNormalizedDataDirectory()
    {
        string a = Path.Combine(_tempDir, "ProfileA");
        string aVariant = Path.Combine(_tempDir.ToUpperInvariant(), "profilea") + Path.DirectorySeparatorChar;
        string b = Path.Combine(_tempDir, "ProfileB");

        Assert.Equal(InstanceIdentity.ComputeScopeHash(a), InstanceIdentity.ComputeScopeHash(aVariant));
        Assert.NotEqual(InstanceIdentity.ComputeScopeHash(a), InstanceIdentity.ComputeScopeHash(b));
        Assert.StartsWith(@"Local\PrintSync.SingleInstance.", InstanceIdentity.MutexName);
        Assert.StartsWith("PrintSync.Ipc.", InstanceIdentity.PipeName);
    }

    [Fact]
    public async Task ProtocolFrameRoundTripAndCleanEof()
    {
        using var stream = new MemoryStream();
        byte[] p1 = InstanceProtocol.EncodeRequest("id-1", "open_file", new { path = "C:\\img ação.png" });
        byte[] p2 = InstanceProtocol.EncodeResponse("id-1", true, new { opened = true });

        await InstanceProtocol.WriteFrameAsync(stream, p1);
        await InstanceProtocol.WriteFrameAsync(stream, p2);
        stream.Position = 0;

        byte[]? r1 = await InstanceProtocol.ReadFrameAsync(stream);
        byte[]? r2 = await InstanceProtocol.ReadFrameAsync(stream);
        byte[]? eof = await InstanceProtocol.ReadFrameAsync(stream);

        Assert.NotNull(r1);
        Assert.NotNull(r2);
        Assert.Null(eof);

        IpcRequest? req = InstanceProtocol.DecodeRequest(r1);
        Assert.NotNull(req);
        Assert.Equal("id-1", req.Id);
        Assert.Equal("open_file", req.Cmd);
        Assert.Equal("C:\\img ação.png", req.Args!.Value.GetProperty("path").GetString());

        IpcResponse? resp = InstanceProtocol.DecodeResponse(r2);
        Assert.NotNull(resp);
        Assert.True(resp.Ok);
        Assert.True(resp.Data!.Value.GetProperty("opened").GetBoolean());
    }

    [Fact]
    public async Task ProtocolRejectsInvalidLengthsBeforeAllocationAndPartialHeaders()
    {
        foreach (int badLength in new[] { 0, -1, int.MaxValue })
        {
            byte[] header = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(header, badLength);
            using var ms = new MemoryStream(header);
            await Assert.ThrowsAsync<InvalidDataException>(() => InstanceProtocol.ReadFrameAsync(ms, maxPayloadBytes: 1024));
        }

        // Oversized relative to custom lower cap also rejected.
        using (var ms = new MemoryStream())
        {
            await InstanceProtocol.WriteFrameAsync(ms, new byte[128]);
            ms.Position = 0;
            await Assert.ThrowsAsync<InvalidDataException>(() => InstanceProtocol.ReadFrameAsync(ms, maxPayloadBytes: 64));
        }

        // Partial header (2 of 4 bytes) then EOF -> EndOfStreamException, not clean disconnect.
        using (var partial = new MemoryStream(new byte[] { 0, 0 }))
        {
            await Assert.ThrowsAsync<EndOfStreamException>(() => InstanceProtocol.ReadFrameAsync(partial));
        }

        // Header says 10 bytes, only 3 arrive -> EndOfStreamException.
        byte[] hdr = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(hdr, 10);
        using (var partialBody = new MemoryStream(hdr.Concat(new byte[3]).ToArray()))
        {
            await Assert.ThrowsAsync<EndOfStreamException>(() => InstanceProtocol.ReadFrameAsync(partialBody));
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            InstanceProtocol.WriteFrameAsync(Stream.Null, ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void ProtocolRejectsMalformedJsonEnvelopesGracefully()
    {
        Assert.Null(InstanceProtocol.DecodeRequest("not json"u8.ToArray()));
        Assert.Null(InstanceProtocol.DecodeRequest("{\"cmd\":\"show\"}"u8.ToArray())); // missing id
        Assert.Null(InstanceProtocol.DecodeResponse("{broken"u8.ToArray()));
    }

    [Fact]
    public async Task IpcClientToMissingPipeThrowsTimeoutOrIoSoExitIsIdempotent()
    {
        string missingPipe = "PrintSync.Missing." + Guid.NewGuid().ToString("N");
        Exception? caught = null;
        try
        {
            await IpcClient.SendAsync(missingPipe, "exit", timeoutMs: 400);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
        {
            caught = ex;
        }
        Assert.NotNull(caught);
    }

    [Fact]
    public async Task IpcServerAndClientRoundTripOverRealNamedPipe()
    {
        string pipeName = "PrintSync.Test." + Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

            _ = RunPipeScenarioAsync(pipeName, dispatcher).ContinueWith(t =>
            {
                if (t.IsFaulted) completion.SetException(t.Exception!.GetBaseException());
                else completion.SetResult(true);
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.FromCurrentSynchronizationContext());

            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        await completion.Task.WaitAsync(TimeSpan.FromSeconds(20));
    }

    private static async Task RunPipeScenarioAsync(string pipeName, Dispatcher dispatcher)
    {
        var seen = new List<string>();
        using var server = new IpcServer(pipeName, dispatcher, request =>
        {
            seen.Add(request.Cmd);
            if (request.Cmd == "fail") return Task.FromResult(IpcResponse.Fail(request.Id, "boom"));
            string? echo = request.Args is JsonElement el && el.ValueKind == JsonValueKind.Object &&
                           el.TryGetProperty("value", out JsonElement v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;
            return Task.FromResult(IpcResponse.Success(request.Id, new { handledBy = "ui", echo }));
        });
        server.Start();

        IpcResponse ping = await IpcClient.SendAsync(pipeName, "ping", new { value = "olá mundo" }, timeoutMs: 8000);
        Assert.True(ping.Ok, ping.Error);
        Assert.Equal("olá mundo", ping.Data!.Value.GetProperty("echo").GetString());
        Assert.Equal("ui", ping.Data.Value.GetProperty("handledBy").GetString());

        IpcResponse fail = await IpcClient.SendAsync(pipeName, "fail", timeoutMs: 8000);
        Assert.False(fail.Ok);
        Assert.Equal("boom", fail.Error);
        Assert.Equal(new[] { "ping", "fail" }, seen);
    }

    // ---------- Hotkeys v2 ----------

    private sealed class FakeHotkeyNative : IHotkeyNative
    {
        public readonly List<(int id, uint mods, uint vk)> Registered = new();
        public readonly List<int> Unregistered = new();
        public Func<uint, uint, uint?>? FailWhen { get; set; }

        public bool Register(IntPtr hWnd, int id, uint fsModifiers, uint vk, out uint lastError)
        {
            uint? err = FailWhen?.Invoke(fsModifiers, vk);
            if (err.HasValue)
            {
                lastError = err.Value;
                return false;
            }
            Registered.Add((id, fsModifiers, vk));
            lastError = 0;
            return true;
        }

        public bool Unregister(IntPtr hWnd, int id)
        {
            Unregistered.Add(id);
            return true;
        }
    }

    [Fact]
    public void HotkeyManagerIsolatesExternalConflictsAndMapsDynamicIds()
    {
        var native = new FakeHotkeyNative();
        // Alt+PrintScreen (window_pick) owned by another app (e.g. Greenshot) -> Win32 error 1409,
        // while Shift+PrintScreen (last_region) with the same VK but different modifiers still succeeds.
        native.FailWhen = (mods, vk) =>
            vk == 0x2C && (mods & HotkeyBinding.ModAlt) != 0 ? HotkeyManager.ErrorHotkeyAlreadyRegistered : null;
        var mgr = new HotkeyManager(new IntPtr(1234), native);

        var report = mgr.Apply(new Dictionary<string, HotkeyBinding>
        {
            ["region"] = HotkeyBinding.TryParse("Ctrl+Shift+S", out var r) ? r : default,
            ["window_pick"] = new HotkeyBinding(HotkeyBinding.ModAlt, 0x2C),
            ["last_region"] = new HotkeyBinding(HotkeyBinding.ModShift, 0x2C)
        });

        Assert.False(report.AllSucceeded);
        Assert.Equal(HotkeyManager.ErrorHotkeyAlreadyRegistered, report.FailedErrors["window_pick"]);
        Assert.Equal(2, report.RegisteredActions.Count);
        Assert.DoesNotContain("window_pick", report.RegisteredActions);

        int regionId = native.Registered.Single(x => x.vk == 'S').id;
        Assert.True(mgr.TryGetAction(regionId, out string action));
        Assert.Equal("region", action);
        Assert.False(mgr.TryGetAction(99999, out _));

        // Re-apply unregisters previously registered IDs cleanly.
        var report2 = mgr.Apply(new Dictionary<string, HotkeyBinding>
        {
            ["region"] = new HotkeyBinding(HotkeyBinding.ModControl, 0x41)
        });
        Assert.True(report2.AllSucceeded);
        Assert.All(native.Unregistered, id => Assert.True(id >= 100));
        Assert.False(mgr.TryGetAction(regionId, out _));

        // Invalid binding (bare letter without modifier) rejected with error 87 without calling Win32.
        int beforeCount = native.Registered.Count;
        var report3 = mgr.Apply(new Dictionary<string, HotkeyBinding>
        {
            ["bad"] = new HotkeyBinding(0, 'A')
        });
        Assert.Equal(87u, report3.FailedErrors["bad"]);
        Assert.Equal(beforeCount, native.Registered.Count);
    }

    [Fact]
    public void HotkeySettingsAdditionalNormalizationAndResolveAll()
    {
        var hs = new HotkeySettings
        {
            Region = "Ctrl+Shift+S",
            Fullscreen = "Ctrl+Shift+F",
            Window = "Ctrl+Shift+W",
            Additional = new Dictionary<string, string>
            {
                [HotkeySettings.ActionLastRegion] = "shift+printscreen",
                [HotkeySettings.ActionActiveWindow] = "Alt+PrintScreen",
                [HotkeySettings.ActionClipboardImage] = "Ctrl+Shift+S", // conflicts with region -> disabled
                ["unknown_action"] = "Ctrl+F9"                          // unsupported key -> ignored
            }
        };

        var all = hs.ResolveAll();
        Assert.Equal(5, all.Count); // region, fullscreen, window_pick + last_region + active_window
        Assert.Equal("Shift+PrintScreen", all[HotkeySettings.ActionLastRegion].ToString());
        Assert.Equal("Alt+PrintScreen", all[HotkeySettings.ActionActiveWindow].ToString());
        Assert.False(all.ContainsKey(HotkeySettings.ActionClipboardImage));
        Assert.False(all.ContainsKey("unknown_action"));

        // Legacy 3-tuple remains unaffected.
        var legacy = hs.Resolve();
        Assert.Equal("Ctrl+Shift+S", legacy.Region.ToString());
    }

    [Fact]
    public void HotkeyCaptureLogicHandlesSystemKeyAltAndModifiers()
    {
        Assert.True(HotkeyCaptureLogic.IsPureModifierKey(0x10));
        Assert.True(HotkeyCaptureLogic.IsPureModifierKey(0xA2));
        Assert.True(HotkeyCaptureLogic.IsPureModifierKey(0x5B));
        Assert.False(HotkeyCaptureLogic.IsPureModifierKey(0x2C));

        Assert.Null(HotkeyCaptureLogic.BuildBinding(0xA0, HotkeyBinding.ModShift));
        Assert.True(HotkeyCaptureLogic.IsEscapeCancel(0x1B, 0));
        Assert.False(HotkeyCaptureLogic.IsEscapeCancel(0x1B, HotkeyBinding.ModControl));
        Assert.True(HotkeyCaptureLogic.IsClearKey(0x08, 0));
        Assert.True(HotkeyCaptureLogic.IsClearKey(0x2E, 0));
        Assert.False(HotkeyCaptureLogic.IsClearKey(0x2E, HotkeyBinding.ModControl));

        uint ctrlShift = HotkeyCaptureLogic.ModifiersFromWpf(ModifierKeys.Control | ModifierKeys.Shift);
        Assert.Equal(HotkeyBinding.ModControl | HotkeyBinding.ModShift, ctrlShift);

        // Key.System + Alt + PrintScreen mapping: HotkeyCaptureBox adds ModAlt for Key.System.
        uint modsForSystemKey = HotkeyBinding.ModAlt;
        var binding = HotkeyCaptureLogic.BuildBinding(0x2C, modsForSystemKey);
        Assert.NotNull(binding);
        Assert.True(binding.Value.IsValid);
        Assert.Equal("Alt+PrintScreen", binding.Value.ToString());

        // Newly supported keys parse round-trip.
        foreach (string name in new[] { "Enter", "Left", "Up", "Right", "Down", "Home", "End", "PageUp", "PageDown", "Insert", "Delete", "Minus", "Equals" })
        {
            int? vk = HotkeyBinding.VirtualKeyFromName(name);
            Assert.NotNull(vk);
            Assert.Equal(name, HotkeyBinding.VirtualKeyName(vk.Value));
            Assert.True(HotkeyBinding.TryParse("Ctrl+" + name, out _));
        }
    }

    private sealed class TestCaptureBox : HotkeyCaptureBox
    {
        public void Feed(KeyEventArgs args) => OnPreviewKeyDown(args);
    }

    [Fact]
    public void HotkeyCaptureBoxCapturesKeySystemAltChordClearsAndEscapes()
    {
        RunInSta(() =>
        {
            var box = new TestCaptureBox { Text = "Ctrl+Shift+S" };

            static KeyEventArgs MakeKey(Key key)
            {
                // KeyEventArgs ctor requires a non-null PresentationSource; construct uninitialized and set _key.
                var args = (KeyEventArgs)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(KeyEventArgs))!;
                for (Type? t = args.GetType(); t is not null; t = t.BaseType)
                {
                    var f = t.GetField("_key", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (f is not null) { f.SetValue(args, key); args.RoutedEvent = Keyboard.KeyDownEvent; return args; }
                }
                throw new InvalidOperationException("_key field not found on KeyEventArgs");
            }

            // Key.System -> Alt modifier + virtual key mapping verified purely (no WPF input source needed):
            uint sysMods = HotkeyCaptureLogic.EffectiveModifiers(true, HotkeyCaptureLogic.ModifiersFromWpf(ModifierKeys.None));
            var sysBinding = HotkeyCaptureLogic.BuildBinding(0x2C, sysMods);
            Assert.Equal("Alt+PrintScreen", sysBinding!.Value.ToString());

            box.Feed(MakeKey(Key.Back));
            Assert.Equal("", box.Text);

            box.Feed(MakeKey(Key.F9));
            Assert.Equal("F9", box.Text);

            // Bare letter without modifier is invalid -> Text unchanged.
            box.Feed(MakeKey(Key.A));
            Assert.Equal("F9", box.Text);

            // Pure modifier key alone is ignored.
            box.Feed(MakeKey(Key.LeftCtrl));
            Assert.Equal("F9", box.Text);

            var enterAlt = HotkeyCaptureLogic.BuildBinding(0x0D, HotkeyCaptureLogic.EffectiveModifiers(true, 0));
            Assert.Equal("Alt+Enter", enterAlt!.Value.ToString());

            // Esc reverts to value on focus (defaults to "" when not focused).
            box.Feed(MakeKey(Key.Escape));
            Assert.Equal("", box.Text);
        });
    }

    [Fact]
    public void AppSettingsV111BackwardCompatibilityAndAtomicSave()
    {
        string path = Path.Combine(_tempDir, "settings.json");
        string v111Json = """
        {
          "DelaySeconds": 1,
          "FilenameTemplate": "shot_{counter:000}",
          "FilenameCounter": 7,
          "MaxHistory": 42,
          "Hotkeys": { "Region": "Ctrl+Alt+R", "Fullscreen": "Ctrl+Alt+F", "Window": "Ctrl+Alt+W" }
        }
        """;
        File.WriteAllText(path, v111Json);

        AppSettings loaded = AppSettings.Load(path);
        Assert.Equal(1000, loaded.EffectiveDelayMilliseconds);
        Assert.Equal(7, loaded.FilenameCounter);
        Assert.Equal("Ctrl+Alt+R", loaded.Hotkeys.Region);
        Assert.Equal("shot_007", loaded.BuildFileName(DateTime.Now));

        loaded.DelayMilliseconds = 250;
        loaded.DelaySeconds = 0;
        loaded.Hotkeys.Additional[HotkeySettings.ActionLastRegion] = "Shift+PrintScreen";
        loaded.Save(path);

        Assert.False(File.Exists(path + ".tmp"), "Atomic Save must clean up .tmp file");
        using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
        {
            Assert.Equal(250, doc.RootElement.GetProperty("DelayMilliseconds").GetInt32());
        }

        AppSettings reloaded = AppSettings.Load(path);
        Assert.Equal(250, reloaded.EffectiveDelayMilliseconds);
        Assert.Equal("Shift+PrintScreen", reloaded.Hotkeys.Additional[HotkeySettings.ActionLastRegion]);
        Assert.Equal("Ctrl+Alt+R", reloaded.Hotkeys.Region);
    }

    [Theory]
    [InlineData(new string[] { "--exit", "--data-dir", @"C:\tmp\ps" }, CliMode.ExitApp, false, @"C:\tmp\ps")]
    [InlineData(new string[] { "--reload" }, CliMode.ReloadConfig, false, null)]
    [InlineData(new string[] { "--minimized", "--data-dir", @"C:\tmp\ps2" }, CliMode.RunApp, true, @"C:\tmp\ps2")]
    public void CliOptionsParsesIpcControlAndDataDir(string[] args, CliMode expectedMode, bool expectedMinimized, string? expectedDataDir)
    {
        CliOptions opt = CliOptions.Parse(args);
        Assert.Equal(expectedMode, opt.Mode);
        Assert.Equal(expectedMinimized, opt.StartMinimized);
        Assert.Equal(expectedDataDir, opt.DataDirectoryOverride);
    }

    [Fact]
    public void PixelRegionHelperFormatsParsesAndIntersects()
    {
        string text = PixelRegionHelper.Format(-100, 50, 640, 480);
        Assert.Equal("-100,50,640,480", text);
        Assert.True(PixelRegionHelper.TryParse(text, out Rectangle rect));
        Assert.Equal(new Rectangle(-100, 50, 640, 480), rect);

        Assert.False(PixelRegionHelper.TryParse("0,0,0,100", out _));
        Assert.False(PixelRegionHelper.TryParse("1,2,3", out _));
        Assert.False(PixelRegionHelper.TryParse(null, out _));
        Assert.False(PixelRegionHelper.TryParse("1.5,2,3,4", out _));

        Assert.Equal(new Rectangle(0, 0, 50, 40),
            PixelRegionHelper.Intersect(new Rectangle(-10, -5, 60, 45), new Rectangle(0, 0, 100, 100)));
        Assert.Null(PixelRegionHelper.Intersect(new Rectangle(200, 200, 10, 10), new Rectangle(0, 0, 100, 100)));
    }

    private static void RunInSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(15));
        if (error is not null) throw new Xunit.Sdk.XunitException("STA assertion failed: " + error);
    }
}
