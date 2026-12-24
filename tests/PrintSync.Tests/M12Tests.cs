using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Destinations;
using PrintSync.Services.GreenshotImport;
using PointF = System.Drawing.PointF;
using Forms = System.Windows.Forms;

namespace PrintSync.Tests;

[CollectionDefinition("M12IsolatedStatic", DisableParallelization = true)]
public sealed class M12IsolatedStaticCollection
{
}

[Collection("M12IsolatedStatic")]
public sealed class M12Tests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "PrintSync.M12.Tests." + Guid.NewGuid().ToString("N"));

    public M12Tests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        AppSettings.DataDirectoryOverride = null;
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of temp test files.
        }
    }

    private static byte[] MakePng(int width = 24, int height = 16)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        bmp.SetPixel(0, 0, Color.FromArgb(255, 10, 20, 30));
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    // ───────────────────────────── DestinationDispatcher ─────────────────────────────

    private sealed class FakeDestination : IDestinationHandler
    {
        private readonly Func<ExportContext, DestinationResult> _run;
        public FakeDestination(string id, Func<ExportContext, DestinationResult> run, bool available = true)
        {
            Id = id;
            _run = run;
            Available = available;
        }

        public string Id { get; }
        public bool Available { get; set; }
        public int Calls { get; private set; }
        public bool IsAvailable(AppSettings settings, ExportContext ctx) => Available;
        public Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
        {
            Calls++;
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_run(ctx));
        }
    }

    [Fact]
    public async Task Dispatcher_RunsSequentiallyInDefinedOrder()
    {
        var order = new List<string>();
        var d1 = new FakeDestination("copy_image", _ => { order.Add("first"); return DestinationResult.Ok("copy_image"); });
        var d2 = new FakeDestination("save_direct", _ => { order.Add("second"); return DestinationResult.Ok("save_direct", outputPath: "a.png"); });
        var d3 = new FakeDestination("copy_path", _ => { order.Add("third"); return DestinationResult.Ok("copy_path", clipboardText: "C:\\a.png"); });
        var dispatcher = new DestinationDispatcher([d1, d2, d3]);

        var ctx = new ExportContext { PngBytes = MakePng() };
        DestinationDispatchSummary summary = await dispatcher.RunAsync(new AppSettings(), ctx,
            ["save_direct", "copy_image", "copy_path", "unknown_id"], CancellationToken.None);

        Assert.Equal(["second", "first", "third"], order); // Follows requested destinationIds order, not registration order.
        Assert.Equal(3, summary.Results.Count);
        Assert.True(summary.AnySucceeded);
        Assert.False(summary.Cancelled);
        Assert.Equal("a.png", summary.LastOutputPath);
        Assert.Equal("C:\\a.png", summary.LastClipboardText);
    }

    [Fact]
    public async Task Dispatcher_FailureOrExceptionInFirstDoesNotAbortSecond()
    {
        var throwing = new FakeDestination("open_editor", _ => throw new InvalidOperationException("boom-editor"));
        var failing = new FakeDestination("upload", _ => DestinationResult.Fail("upload", "HTTP 403 forbidden"));
        var succeeding = new FakeDestination("copy_image", _ => DestinationResult.Ok("copy_image", "copied"));
        var dispatcher = new DestinationDispatcher([throwing, failing, succeeding]);

        DestinationDispatchSummary summary = await dispatcher.RunAsync(new AppSettings(), new ExportContext { PngBytes = MakePng() },
            ["open_editor", "upload", "copy_image"]);

        Assert.Equal(1, throwing.Calls);
        Assert.Equal(1, failing.Calls);
        Assert.Equal(1, succeeding.Calls);
        Assert.True(summary.AnySucceeded);
        Assert.Equal(3, summary.Results.Count);
        Assert.Equal(2, summary.Errors.Count);
        Assert.Contains("boom-editor", summary.Errors);
        Assert.Contains("HTTP 403 forbidden", summary.Errors);
    }

    [Fact]
    public async Task Dispatcher_OpenEditorMutationFlowsToSubsequentDestinations()
    {
        byte[] original = MakePng(10, 10);
        byte[] edited = MakePng(40, 25);

        var editorDeps = new DestinationDependencies
        {
            OpenEditorAsync = _ => Task.FromResult<byte[]?>(edited)
        };
        var editorHandler = new OpenEditorDestinationHandler(editorDeps);
        byte[]? seenBytes = null;
        int seenW = 0, seenH = 0;
        var next = new FakeDestination("save_direct", c =>
        {
            seenBytes = c.PngBytes;
            seenW = c.Width;
            seenH = c.Height;
            return DestinationResult.Ok("save_direct");
        });

        var dispatcher = new DestinationDispatcher([editorHandler, next]);
        var ctx = new ExportContext { PngBytes = original, Width = 10, Height = 10, OriginalPngBytes = original };
        DestinationDispatchSummary summary = await dispatcher.RunAsync(new AppSettings(), ctx, ["open_editor", "save_direct"]);

        Assert.True(summary.Results[0].OpensWindow);
        Assert.True(summary.AnyOpenedWindow);
        Assert.Same(edited, ctx.PngBytes);
        Assert.Same(edited, seenBytes);
        Assert.Equal(40, seenW);
        Assert.Equal(25, seenH);
        Assert.Equal(original, ctx.OriginalPngBytes);
    }

    [Fact]
    public async Task Dispatcher_SkipsUnavailableHandlers()
    {
        var unavailable = new FakeDestination("upload", _ => DestinationResult.Ok("upload")) { Available = false };
        var available = new FakeDestination("copy_image", _ => DestinationResult.Ok("copy_image"));
        var dispatcher = new DestinationDispatcher([unavailable, available]);

        var ctx = new ExportContext { PngBytes = MakePng() };
        Assert.Single(dispatcher.GetAvailableInOrder(new AppSettings(), ctx, ["upload", "copy_image"]));

        DestinationDispatchSummary summary = await dispatcher.RunAsync(new AppSettings(), ctx, ["upload", "copy_image"]);
        Assert.Equal(0, unavailable.Calls);
        Assert.Equal(1, available.Calls);
        Assert.Single(summary.Results);
    }

    [Fact]
    public async Task Dispatcher_CancelledResultStopsRemainingButKeepsEarlierResults()
    {
        var first = new FakeDestination("save_direct", _ => DestinationResult.Ok("save_direct", outputPath: "done.png"));
        var second = new FakeDestination("save_as", _ => DestinationResult.Cancel("save_as"));
        var third = new FakeDestination("copy_image", _ => DestinationResult.Ok("copy_image"));
        var dispatcher = new DestinationDispatcher([first, second, third]);

        DestinationDispatchSummary summary = await dispatcher.RunAsync(new AppSettings(), new ExportContext { PngBytes = MakePng() },
            ["save_direct", "save_as", "copy_image"]);

        Assert.True(summary.Cancelled);
        Assert.True(summary.AnySucceeded);
        Assert.Equal("done.png", summary.LastOutputPath);
        Assert.Equal(2, summary.Results.Count);
        Assert.Equal(0, third.Calls);
        Assert.Empty(summary.Errors); // Cancellation is not an error.
    }

    [Fact]
    public async Task Dispatcher_PreCancelledTokenStopsImmediately()
    {
        var handler = new FakeDestination("copy_image", _ => DestinationResult.Ok("copy_image"));
        var dispatcher = new DestinationDispatcher([handler]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        DestinationDispatchSummary summary = await dispatcher.RunAsync(new AppSettings(), new ExportContext { PngBytes = MakePng() },
            ["copy_image"], cts.Token);

        Assert.True(summary.Cancelled);
        Assert.Equal(0, handler.Calls);
        Assert.Empty(summary.Results);
    }

    [Fact]
    public void DestinationCatalog_HasCoreIdsInExpectedPickerOrder()
    {
        Assert.Equal(8, DestinationCatalog.PickerOrder.Length);
        Assert.Equal("open_editor", DestinationCatalog.PickerOrder[0]);
        Assert.Contains("print", DestinationCatalog.PickerOrder);
        Assert.All(AppSettings.KnownPostDestinationIds, id => Assert.Contains(id, DestinationCatalog.PickerOrder));
    }

    // ───────────────────────────── SaveDirect handler + output folder ─────────────────────────────

    [Fact]
    public async Task SaveDirect_WritesAutoRenamedFilesAndAdvancesCounterOnlyForCounterTemplates()
    {
        string outDir = Path.Combine(_tempDir, "Exports");
        string dataDir = Path.Combine(_tempDir, "AppData");
        AppSettings.DataDirectoryOverride = dataDir;
        try
        {
            var settings = new AppSettings
            {
                OutputDirectory = outDir,
                ExportFormat = AppSettings.ExportPng,
                OutputFileIfExists = AppSettings.FilePolicyAutoRename,
                FilenameTemplate = "{title}_{counter:000}",
                CleanWindowTitles = false,
                CopyPathToClipboardOnSave = false,
                FilenameCounter = 7
            };

            var handler = new SaveDirectDestinationHandler();
            var ctx1 = new ExportContext { Settings = settings, PngBytes = MakePng(), Width = 24, Height = 16, Title = "Relatório" };
            DestinationResult r1 = await handler.ExecuteAsync(ctx1, CancellationToken.None);

            Assert.True(r1.Success);
            Assert.NotNull(r1.OutputPath);
            Assert.Equal("Relatório_007.png", Path.GetFileName(r1.OutputPath));
            Assert.True(File.Exists(r1.OutputPath));
            Assert.Equal(8, settings.FilenameCounter);
            Assert.Equal(r1.OutputPath, settings.LastExportedFilePath);
            Assert.Equal(outDir, settings.LastExportDirectory);
            Assert.Null(r1.ClipboardText); // CopyPathToClipboardOnSave=false -> clipboard untouched.

            var ctx2 = new ExportContext { Settings = settings, PngBytes = MakePng(), Width = 24, Height = 16, Title = "Relatório" };
            DestinationResult r2 = await handler.ExecuteAsync(ctx2, CancellationToken.None);
            Assert.Equal("Relatório_008.png", Path.GetFileName(r2.OutputPath));
            Assert.Equal(9, settings.FilenameCounter);

            // Non-counter template: counter frozen, policy auto_renames instead.
            settings.FilenameTemplate = "fixed";
            int before = settings.FilenameCounter;
            var r3 = await handler.ExecuteAsync(new ExportContext { Settings = settings, PngBytes = MakePng(), Width = 24, Height = 16 }, CancellationToken.None);
            var r4 = await handler.ExecuteAsync(new ExportContext { Settings = settings, PngBytes = MakePng(), Width = 24, Height = 16 }, CancellationToken.None);
            Assert.Equal("fixed.png", Path.GetFileName(r3.OutputPath!));
            Assert.Equal("fixed (1).png", Path.GetFileName(r4.OutputPath!));
            Assert.Equal(before, settings.FilenameCounter);

            // Settings persisted atomically to the isolated DataDirectoryOverride, not real user settings.
            Assert.True(File.Exists(Path.Combine(dataDir, "settings.json")));
        }
        finally
        {
            AppSettings.DataDirectoryOverride = null;
        }
    }

    // ───────────────────────────── FilenameTemplate & TitleFixRules ─────────────────────────────

    [Fact]
    public void FilenameTemplate_LegacyDateTokensAndTokensExpand()
    {
        var now = new DateTime(2026, 12, 23, 16, 15, 30);
        var ctx = new FilenameContext
        {
            Now = now,
            Title = "Relatório Ação",
            AppName = "Chrome",
            Mode = "region",
            Width = 1280,
            Height = 720,
            Counter = 5
        };
        Assert.Equal("PrintSync_2026-12-23_16-15-30", FilenameTemplate.Expand("PrintSync_{yyyy-MM-dd_HH-mm-ss}", ctx));
        Assert.Equal("2026-12-23_16-15-30", FilenameTemplate.Expand("{yyyy-MM-dd}_{HH-mm-ss}", ctx));
        Assert.Equal("2026-12-23", FilenameTemplate.Expand("{yyyy-MM-dd}", ctx));
        Assert.Equal("2026", FilenameTemplate.Expand("{yyyy}", ctx));
        Assert.Equal("Relatório Ação_Chrome_region_1280x720", FilenameTemplate.Expand("{title}_{app}_{mode}_{width}x{height}", ctx));
        Assert.Contains(Environment.MachineName.Split('.')[0], new[] { Environment.MachineName });
        string machineAndUser = FilenameTemplate.Expand("{machine}_{user}", ctx);
        Assert.False(string.IsNullOrWhiteSpace(machineAndUser));
    }

    [Theory]
    [InlineData("{date:yyyy-MM-dd}", "2026-12-23")]
    [InlineData("{date:HH_mm_ss}", "16_15_30")]
    [InlineData("{counter}", "5")]
    [InlineData("{counter:000}", "005")]
    [InlineData("{counter:0000}", "0005")]
    [InlineData("{COUNTER:00}", "05")]
    public void FilenameTemplate_DateAndCounterFormats(string template, string expected)
    {
        var ctx = new FilenameContext { Now = new DateTime(2026, 12, 23, 16, 15, 30), Counter = 5 };
        Assert.Equal(expected, FilenameTemplate.Expand(template, ctx));
    }

    [Fact]
    public void FilenameTemplate_InvalidDateOrCounterFormatFallsBackLiterally()
    {
        var ctx = new FilenameContext { Now = new DateTime(2026, 12, 23, 16, 15, 30), Counter = 3 };
        string invalidCounter = FilenameTemplate.Expand("{counter:xyz-invalid}", ctx);
        Assert.False(string.IsNullOrWhiteSpace(invalidCounter));
        // Invalid custom format like >69 char single specifier triggers FormatException -> literal token fallback
        string invalidDate = FilenameTemplate.Expand("{date:" + new string('Q', 80) + "}", ctx);
        Assert.Contains("QQQ", invalidDate);
    }

    [Fact]
    public void FilenameTemplate_ConvertLegacyGreenshotPatternExpandsCleanly()
    {
        string converted = FilenameTemplate.ConvertLegacyTemplate("${capturetime:d\"yyyy-MM-dd HH_mm_ss\"}-${title}");
        Assert.Equal("{date:yyyy-MM-dd HH_mm_ss}-{title}", converted);

        var ctx = new FilenameContext
        {
            Now = new DateTime(2026, 12, 23, 16, 15, 30),
            Title = "Documentação API",
            Counter = 12
        };
        string expanded = FilenameTemplate.Expand(converted, ctx);
        Assert.Equal("2026-12-23 16_15_30-Documentação API", expanded);

        Assert.Equal("{date:yyyy-MM-dd}-{counter}", FilenameTemplate.ConvertLegacyTemplate("${capturetime:d\"yyyy-MM-dd\"}-${NUM}"));
        string numConverted = FilenameTemplate.ConvertLegacyTemplate("${title}-${NUM}");
        Assert.Equal("{title}-{counter}", numConverted);
        Assert.True(FilenameTemplate.UsesCounter(numConverted));
        Assert.True(FilenameTemplate.UsesCounter("shot_${num}"));
        Assert.False(FilenameTemplate.UsesCounter("shot_{date:yyyy}"));
    }

    [Fact]
    public void FilenameTemplate_ConvertLegacyCaptureTimeWithoutFormatUsesDefaultTimestamp()
    {
        string converted = FilenameTemplate.ConvertLegacyTemplate("${capturetime}_${title}");
        Assert.Equal("{yyyy-MM-dd_HH-mm-ss}_{title}", converted);
    }

    [Fact]
    public void TitleFixRules_ApplyRegexIgnoreCaseAndRemoveBrowserSuffixes()
    {
        var rules = TitleFixRules.Defaults();
        Assert.Equal("Documentação API", TitleFixRules.Apply("Documentação API - Google Chrome", rules, true));
        Assert.Equal("Relatório Q3", TitleFixRules.Apply("Relatório Q3 — Mozilla Firefox", rules, true));
        Assert.Equal("Docs", TitleFixRules.Apply("Docs - GOOGLE CHROME", rules, true));

        // Case-insensitive custom rule + cleanWindowTitles=false bypasses regex rules.
        var custom = new List<TitleFixRule> { new() { Pattern = " - chrome", Replacement = "" } };
        Assert.Equal("Docs", TitleFixRules.Apply("Docs - CHROME", custom, true));
        Assert.Equal("Docs - CHROME", TitleFixRules.Apply("Docs - CHROME", custom, false));
    }

    [Fact]
    public void TitleFixRules_CatastrophicRegexTimesOutWithoutThrowingOrBlocking()
    {
        var rules = new List<TitleFixRule>
        {
            new() { Pattern = "(a+)+$", Replacement = "x" },
            new() { Pattern = " - Google Chrome$", Replacement = "" }
        };
        string input = new string('a', 5000) + "!";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string result = TitleFixRules.Apply(input, rules, true);
        sw.Stop();

        Assert.Equal(512, result.Length); // TitleFixRules caps title length at 512 chars per rule pass.
        Assert.DoesNotContain("x", result);
        Assert.True(sw.ElapsedMilliseconds < 4000, $"Regex timeout took too long: {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void TitleFixRules_InvalidRegexSkippedAndNormalizedListCapsCount()
    {
        var rules = new List<TitleFixRule>
        {
            new() { Pattern = "[unclosed(", Replacement = "" },
            new() { Pattern = "   ", Replacement = "" },
            new() { Pattern = "foo$", Replacement = "" }
        };
        Assert.Equal("bar", TitleFixRules.Apply("barfoo", rules, true));
        var normalized = TitleFixRules.NormalizeList(Enumerable.Range(0, 100).Select(i => new TitleFixRule { Pattern = "p" + i }));
        Assert.Equal(32, normalized.Count);
    }

    [Fact]
    public void SanitizeFileName_ReplacesInvalidControlAndStripsUnicodeSpoofing()
    {
        string sanitized = FilenameTemplate.SanitizeFileName("a<b>:c/d\\e|f?g*h\"i\u202Eevil\u202C\u200B\uFEFF\u2066z\u2069");
        Assert.DoesNotContain('\u202E', sanitized);
        Assert.DoesNotContain('\u202C', sanitized);
        Assert.DoesNotContain('\u200B', sanitized);
        Assert.DoesNotContain('\uFEFF', sanitized);
        Assert.DoesNotContain('\u2066', sanitized);
        Assert.DoesNotContain('<', sanitized);
        Assert.DoesNotContain('/', sanitized);
        Assert.DoesNotContain('\\', sanitized);
        Assert.StartsWith("a_b", sanitized);
        Assert.DoesNotContain(sanitized, c => "<>:/\\|?*".Contains(c));

        string trailing = FilenameTemplate.SanitizeFileName("nome com ponto e espaço .  ...");
        Assert.False(trailing.EndsWith(' '));
        Assert.False(trailing.EndsWith('.'));
    }

    [Theory]
    [InlineData("CON.png", "_CON.png")]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("NUL.png", "_NUL.png")]
    [InlineData("LPT1.txt", "_LPT1.txt")]
    [InlineData("COM1.log", "_COM1.log")]
    [InlineData("PRN", "_PRN")]
    [InlineData("Console.png", "Console.png")]
    [InlineData("normal.txt", "normal.txt")]
    public void SanitizeFileName_PrefixesReservedWindowsNames(string input, string expected)
    {
        Assert.Equal(expected, FilenameTemplate.SanitizeFileName(input));
    }

    [Fact]
    public void SanitizeFileName_CapsLongNamesAndPreservesPortugueseAccents()
    {
        string longName = FilenameTemplate.SanitizeFileName(new string('x', 500));
        Assert.True(longName.Length <= FilenameTemplate.MaxBaseNameLength);
        string accent = FilenameTemplate.SanitizeFileName("Ação Não coração çãõéí");
        Assert.Equal("Ação Não coração çãõéí", accent);
    }

    [Fact]
    public void AppSettings_BuildFileName_DoesNotMutateCounterUnlessRequested()
    {
        var settings = new AppSettings { FilenameTemplate = "cap_{counter:00}", CleanWindowTitles = true, FilenameCounter = 4 };
        Assert.True(settings.TemplateUsesCounter);
        var now = new DateTime(2026, 1, 1, 12, 0, 0);
        Assert.Equal("cap_04", settings.BuildFileName(now));
        Assert.Equal(4, settings.FilenameCounter);
        Assert.Equal("cap_04", settings.BuildFileName(now, advanceCounter: true));
        Assert.Equal(5, settings.FilenameCounter);
    }

    // ───────────────────────────── OutputPathResolver ─────────────────────────────

    [Fact]
    public void OutputPathResolver_AutoRenamePicksNextFreeSuffix()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(_tempDir, "shot.png"),
            Path.Combine(_tempDir, "shot (1).png")
        };
        string? p0 = OutputPathResolver.Resolve(_tempDir, "shot", ".png", "auto_rename", existing.Contains);
        Assert.Equal(Path.Combine(_tempDir, "shot (2).png"), p0);
        existing.Add(p0!); // Now shot (2).png also exists on disk.
        string? p3 = OutputPathResolver.Resolve(_tempDir, "shot", "png", OutputPathResolver.AutoRename, existing.Contains);

        Assert.Equal(Path.Combine(_tempDir, "shot (3).png"), p3);
    }

    [Fact]
    public void OutputPathResolver_OverwriteIgnoresExistingWithoutPicker()
    {
        int pickerCalls = 0;
        string? result = OutputPathResolver.Resolve(_tempDir, "same", ".png", "overwrite", _ => true,
            _ => { pickerCalls++; return null; });
        Assert.Equal(Path.Combine(_tempDir, "same.png"), result);
        Assert.Equal(0, pickerCalls);
    }

    [Fact]
    public void OutputPathResolver_AskOnlyPromptsWhenFileExists()
    {
        int pickerCalls = 0;
        string? fresh = OutputPathResolver.Resolve(_tempDir, "fresh", ".png", "ask", _ => false,
            _ => { pickerCalls++; return null; });
        Assert.Equal(Path.Combine(_tempDir, "fresh.png"), fresh);
        Assert.Equal(0, pickerCalls);

        string chosenPath = Path.Combine(_tempDir, "chosen-name.png");
        string? chosen = OutputPathResolver.Resolve(_tempDir, "exists", ".png", "ask", _ => true,
            _ => { pickerCalls++; return chosenPath; });
        Assert.Equal(chosenPath, chosen);
        Assert.Equal(1, pickerCalls);

        string? cancelled = OutputPathResolver.Resolve(_tempDir, "exists", ".png", "ask", _ => true, _ => null);
        Assert.Null(cancelled);
    }

    [Theory]
    [InlineData("OVERWRITE", OutputPathResolver.Overwrite)]
    [InlineData("Ask", OutputPathResolver.Ask)]
    [InlineData("garbage", OutputPathResolver.AutoRename)]
    [InlineData(null, OutputPathResolver.AutoRename)]
    public void OutputPathResolver_NormalizePolicy(string? input, string expected) =>
        Assert.Equal(expected, OutputPathResolver.NormalizePolicy(input));

    // ───────────────────────────── Clipboard CF_HTML & DataObject (no OS clipboard) ─────────────────────────────

    [Theory]
    [InlineData("<p>Olá mundo ação</p>", "<p>Olá mundo ação</p>")]
    [InlineData("<div>Emoji 🚀🔥 &amp; acentos çãõ</div>", "<div>Emoji 🚀🔥 &amp; acentos çãõ</div>")]
    [InlineData("", "")]
    public void ClipboardHtmlBuilder_OffsetsAreByteExactUtf8(string htmlBody, string expectedFragment)
    {
        byte[] bytes = ClipboardHtmlBuilder.BuildFragmentBytes(htmlBody);
        string fullAsciiHeaderRegion = Encoding.UTF8.GetString(bytes);

        int startHtml = ParseHeaderInt(fullAsciiHeaderRegion, "StartHTML");
        int endHtml = ParseHeaderInt(fullAsciiHeaderRegion, "EndHTML");
        int startFragment = ParseHeaderInt(fullAsciiHeaderRegion, "StartFragment");
        int endFragment = ParseHeaderInt(fullAsciiHeaderRegion, "EndFragment");

        int expectedHeaderLen = Encoding.UTF8.GetByteCount(
            "Version:0.9\r\nStartHTML:0000000000\r\nEndHTML:0000000000\r\nStartFragment:0000000000\r\nEndFragment:0000000000\r\n");
        Assert.Equal(expectedHeaderLen, startHtml);
        Assert.Equal(Encoding.UTF8.GetByteCount(ClipboardHtmlBuilder.StartMarker), startFragment - startHtml);
        Assert.Equal(bytes.Length, endHtml);

        string htmlSlice = Encoding.UTF8.GetString(bytes, startHtml, endHtml - startHtml);
        Assert.Equal(ClipboardHtmlBuilder.StartMarker + htmlBody + ClipboardHtmlBuilder.EndMarker, htmlSlice);

        string fragmentSlice = Encoding.UTF8.GetString(bytes, startFragment, endFragment - startFragment);
        Assert.Equal(expectedFragment, fragmentSlice);
    }

    private static int ParseHeaderInt(string text, string key)
    {
        Match m = Regex.Match(text, key + @":(\d{10})\r\n", RegexOptions.CultureInvariant);
        Assert.True(m.Success, $"Header key {key} missing or malformed.");
        return int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public void ClipboardHtmlBuilder_ImageBodyEmbedsBase64AndEscapesAltText()
    {
        byte[] png = MakePng(4, 3);
        string body = ClipboardHtmlBuilder.BuildImageBody(png, "a\"b<c>&\"");
        Assert.Contains("<img src=\"data:image/png;base64,", body);
        Assert.Contains(Convert.ToBase64String(png), body);
        Assert.Contains("alt=\"", body);
        Assert.DoesNotContain("alt=\"a\"b", body);
    }

#pragma warning disable WFDEV005 // Testing classic WinForms format-name retrieval explicitly.
    [Fact]
    public void ClipboardHelper_BuildImageDataObject_ContainsFormatsWithoutTouchingOsClipboard()
    {
        byte[] png = MakePng(18, 12);

        var def = ClipboardHelper.BuildImageDataObject(png, null);
        try
        {
            Assert.True(def.GetDataPresent("PNG"));
            Assert.True(def.GetDataPresent(Forms.DataFormats.Bitmap));
            Assert.False(def.GetDataPresent(Forms.DataFormats.Html));
            var stream = Assert.IsAssignableFrom<Stream>(def.GetData("PNG"));
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            Assert.Equal(png, ms.ToArray());
            using var dibBmp = Assert.IsType<Bitmap>(def.GetData(Forms.DataFormats.Bitmap));
            Assert.Equal(18, dibBmp.Width);
            Assert.Equal(12, dibBmp.Height);
        }
        finally { ClipboardHelper.ReleasePayloadResources(def); }

        var pngOnly = ClipboardHelper.BuildImageDataObject(png, ["png"]);
        try
        {
            Assert.True(pngOnly.GetDataPresent("PNG"));
            Assert.False(pngOnly.GetDataPresent(Forms.DataFormats.Bitmap));
        }
        finally { ClipboardHelper.ReleasePayloadResources(pngOnly); }

        var htmlOnly = ClipboardHelper.BuildImageDataObject(png, ["html"]);
        try
        {
            Assert.True(htmlOnly.GetDataPresent(Forms.DataFormats.Html));
            Assert.False(htmlOnly.GetDataPresent("PNG"));
            Assert.Contains("<img src=\"data:image/png;base64,", (string?)htmlOnly.GetData(Forms.DataFormats.Html));
        }
        finally { ClipboardHelper.ReleasePayloadResources(htmlOnly); }
    }
#pragma warning restore WFDEV005

    [Fact]
    public void AppSettings_NormalizeClipboardFormatsMapsAliasesAndDeduplicates()
    {
        Assert.Equal(["PNG", "DIB"], AppSettings.NormalizeClipboardFormats(null));
        Assert.Equal(["DIB"], AppSettings.NormalizeClipboardFormats(["BITMAP", "bitmap"]));
        Assert.Equal(["HTML", "PNG"], AppSettings.NormalizeClipboardFormats(["HTML", "PNG", "HTML"]));
        Assert.Equal(["PNG", "DIB"], AppSettings.NormalizeClipboardFormats(["invalid"]));
    }

    // ───────────────────────────── TrayClickStateMachine ─────────────────────────────

    [Fact]
    public void TrayClickStateMachine_SingleClickWaitsWhenDoubleActionConfigured()
    {
        var sm = new TrayClickStateMachine();
        Assert.Empty(sm.OnLeftClick(1000, "show_main", "open_last_in_explorer"));
        Assert.True(sm.HasPendingSingleClick);
        Assert.Empty(sm.OnTimerTick(1200, "show_main")); // Before 450ms deadline
        Assert.Equal(["show_main"], sm.OnTimerTick(1450, "show_main"));
        Assert.False(sm.HasPendingSingleClick);
        Assert.Empty(sm.OnTimerTick(2000, "show_main"));
    }

    [Fact]
    public void TrayClickStateMachine_DoubleClickCancelsPendingSingleAndFiresOnlyDouble()
    {
        var sm = new TrayClickStateMachine();
        Assert.Empty(sm.OnLeftClick(0, "context_menu", "open_last_in_explorer"));
        Assert.Equal(["open_last_in_explorer"], sm.OnDoubleClick("open_last_in_explorer"));
        Assert.False(sm.HasPendingSingleClick);
        Assert.Empty(sm.OnTimerTick(5000, "context_menu"));
    }

    [Fact]
    public void TrayClickStateMachine_SingleClickImmediateWhenDoubleIsNone()
    {
        var sm = new TrayClickStateMachine();
        Assert.Equal(["context_menu"], sm.OnLeftClick(10, "context_menu", "none"));
        Assert.False(sm.HasPendingSingleClick);
        Assert.Empty(sm.OnDoubleClick("none"));
    }

    [Fact]
    public void AppSettings_TrayActionAndPostModeNormalization()
    {
        Assert.Equal("context_menu", AppSettings.NormalizeTrayAction("CONTEXT_MENU", "none"));
        Assert.Equal("open_last_in_explorer", AppSettings.NormalizeTrayAction("open_last_in_explorer", "none"));
        Assert.Equal("none", AppSettings.NormalizeTrayAction("bogus", "none"));
        Assert.Equal(12, AppSettings.SupportedTrayActions.Length);
        Assert.Contains("capture_text_mode", AppSettings.SupportedTrayActions);
        Assert.Equal("picker", AppSettings.NormalizePostCaptureMode("PICKER"));
        Assert.Equal("preview", AppSettings.NormalizePostCaptureMode("unknown"));
        Assert.Equal(["save_direct", "copy_image"],
            AppSettings.NormalizeAutoPostDestinations(["save_direct", "bogus", "save_direct", "copy_image"]));
    }

    // ───────────────────────────── FixedSizePreset & SelectionSession.SetSelection ─────────────────────────────

    [Theory]
    [InlineData("1280x720", true, 1280, 720)]
    [InlineData("1920 × 1080", true, 1920, 1080)]
    [InlineData(" 800X600 ", true, 800, 600)]
    [InlineData("10x10", false, 0, 0)]
    [InlineData("abc", false, 0, 0)]
    [InlineData("1920x", false, 0, 0)]
    [InlineData("", false, 0, 0)]
    public void FixedSizePreset_TryParse(string text, bool ok, int w, int h)
    {
        bool parsed = FixedSizePreset.TryParse(text, out Size size);
        Assert.Equal(ok, parsed);
        if (ok) Assert.Equal(new Size(w, h), size);
    }

    [Fact]
    public void FixedSizePreset_ParseListDedupesLimitsToNineAndFallsBackToDefaults()
    {
        var list = FixedSizePreset.ParseList(["100x100", "100x100", "200x200", "bad"]);
        Assert.Equal(2, list.Count);
        var fallback = FixedSizePreset.ParseList(["nope"]);
        Assert.Equal(FixedSizePreset.Defaults.Count, fallback.Count);
        var capped = FixedSizePreset.ParseList(Enumerable.Range(20, 30).Select(i => $"{i}x{i}"), maxItems: 9);
        Assert.Equal(9, capped.Count);
    }

    [Fact]
    public void FixedSizePreset_CenteredAtClampsInsideBounds()
    {
        Assert.Equal(new Rectangle(50, 25, 100, 50), FixedSizePreset.CenteredAt(new PointF(100, 50), new Size(100, 50), 800, 600));
        Assert.Equal(new Rectangle(0, 0, 100, 50), FixedSizePreset.CenteredAt(new PointF(0, 0), new Size(100, 50), 800, 600));
        Assert.Equal(new Rectangle(700, 550, 100, 50), FixedSizePreset.CenteredAt(new PointF(9999, 9999), new Size(100, 50), 800, 600));
        // Preset larger than monitor gets clamped to monitor bounds.
        Assert.Equal(new Rectangle(0, 0, 800, 600), FixedSizePreset.CenteredAt(new PointF(400, 300), new Size(2000, 1500), 800, 600));
    }

    [Fact]
    public void SelectionSession_SetSelectionClampsAndResetsDragState()
    {
        var session = new SelectionSession(1000, 800);
        session.SetSelection(new Rectangle(-200, 900, 300, 300));
        Assert.Equal(new Rectangle(0, 500, 300, 300), session.Selection);
        Assert.Equal(SelectionState.Adjusting, session.State);
    }

    // ───────────────────────────── HistoryStore uploads table ─────────────────────────────

    [Fact]
    public void HistoryStore_UploadsTableRoundtripAndSurvivesCaptureDeleteAndTrim()
    {
        string dbDir = Path.Combine(_tempDir, "dbtest");
        var store = new HistoryStore(maxItems: 2, dataDirectory: dbDir);
        {
            var cap = store.Add(MakePng(), 24, 16, "region", "test");
            store.SetOcrText(cap.Id, "texto OCR");
            var uploaded = store.AddUpload(new UploadRecord
            {
                CaptureId = cap.Id,
                Provider = "imgur",
                Url = "https://i.example/abc.png",
                DirectUrl = "https://i.example/abc-direct.png",
                RemoteId = "abc",
                DeleteToken = "tok",
                FileName = "capture.png",
                Timestamp = DateTimeOffset.Now
            });
            long upId = uploaded.Id;

            Assert.True(upId > 0);
            var recent = store.GetRecentUploads();
            Assert.Single(recent);
            Assert.Equal(cap.Id, recent[0].CaptureId);
            Assert.Equal("https://i.example/abc.png", recent[0].Url);
            Assert.Equal("tok", recent[0].DeleteToken);
            Assert.Equal(cap.FilePath, store.GetLatestCaptureFilePath());

            // Delete capture: upload record kept, capture_id set to NULL.
            store.Delete(cap.Id);
            recent = store.GetRecentUploads();
            Assert.Single(recent);
            Assert.Null(recent[0].CaptureId);

            // Trim overflow also nulls capture_id on linked uploads rather than deleting links.
            var c1 = store.Add(MakePng(), 24, 16, "region", "1");
            store.AddUpload(new UploadRecord { CaptureId = c1.Id, Provider = "custom", Url = "https://example.com/1", FileName = "1.png" });
            Thread.Sleep(15);
            store.Add(MakePng(), 24, 16, "region", "2");
            Thread.Sleep(15);
            store.Add(MakePng(), 24, 16, "region", "3"); // MaxItems=2 -> trims c1
            Assert.Equal(2, store.GetRecent().Count);
            Assert.Equal(2, store.GetRecentUploads().Count);
            Assert.Null(store.GetRecentUploads().Single(u => u.Url == "https://example.com/1").CaptureId);

            store.DeleteUpload(upId);
            Assert.Single(store.GetRecentUploads());
        }

        // Reopen DB: schema is idempotent (CREATE TABLE IF NOT EXISTS) and data persists.
        var reopened = new HistoryStore(maxItems: 5, dataDirectory: dbDir);
        Assert.Single(reopened.GetRecentUploads());
    }

    // ───────────────────────────── GreenshotIniImporter ─────────────────────────────

    private const string SampleGreenshotIni =
        """
        [Core]
        RegionHotkey=Ctrl + PrintScreen
        WindowHotkey=Alt + PrintScreen
        FullscreenHotkey=Alt + Ctrl + Return
        LastregionHotkey=Shift + PrintScreen
        IEHotkey=Ctrl + Shift + PrintScreen
        Destinations=Picker
        ClipboardFormats=PNG,DIB
        CaptureMousepointer=True
        CaptureDelay=100
        OutputFilePath=C:\Temp\GreenshotShots
        OutputFileAllowOverwrite=True
        OutputFileFilenamePattern=${capturetime:d"yyyy-MM-dd HH_mm_ss"}-${title}
        OutputFileCopyPathToClipboard=True
        WindowCaptureRemoveCorners=True
        ActiveTitleFixes=Chrome,Firefox
        TitleFixMatcher.Chrome= - Google Chrome.*
        TitleFixMatcher.Firefox= - Mozilla Firefox.*
        TitleFixReplacer.Chrome=
        LeftClickAction=SHOW_CONTEXT_MENU
        DoubleClickAction=OPEN_LAST_IN_EXPLORER
        MaxMenuItemLength=25
        LastCapturedRegion=1486,455,258,260
        NotificationSound=default
        PlayCameraSound=False
        ShowTrayNotification=True
        [ExternalCommand]
        Commands=MS Paint
        """;

    [Fact]
    public void GreenshotImporter_ParsesCoreFieldsAndPreservesLeadingSpaceInTitleFix()
    {
        var current = new AppSettings
        {
            Language = "pt-PT",
            HttpTokenProtected = "DPAPI:encrypted-secret-blob",
            PostCaptureMode = AppSettings.PostModePreview
        };
        var preview = GreenshotImportPreview.Parse(SampleGreenshotIni, current, "C:\\fake\\Greenshot.ini");

        Assert.Equal(AppSettings.PostModePicker, preview.PostCaptureMode);
        Assert.Equal("C:\\Temp\\GreenshotShots", preview.OutputDirectory);
        Assert.Equal("{date:yyyy-MM-dd HH_mm_ss}-{title}", preview.FilenameTemplate);
        Assert.Equal(AppSettings.FilePolicyOverwrite, preview.OutputFileIfExists);
        Assert.True(preview.CopyPathToClipboardOnSave);
        Assert.True(preview.CaptureMousepointer);
        Assert.Equal(100, preview.DelayMilliseconds);
        Assert.Equal(0, preview.DelaySeconds);
        Assert.True(preview.WindowTransparentCorners);
        Assert.False(preview.PlayCameraSound);
        Assert.True(preview.ShowToastNotifications);
        Assert.Equal("context_menu", preview.TrayLeftClickAction);
        Assert.Equal("open_last_in_explorer", preview.TrayDoubleClickAction);
        Assert.Equal(25, preview.WindowMenuMaxTitleLength);
        Assert.Equal("1486,455,258,260", preview.LastCapturedRegion);
        Assert.True(preview.CleanWindowTitles);

        Assert.Equal("Ctrl+PrintScreen", preview.HotkeyRegion);
        Assert.Equal("Alt+PrintScreen", preview.HotkeyWindow);
        Assert.Equal("Ctrl+Alt+Enter", preview.HotkeyFullscreen);
        Assert.Equal("Shift+PrintScreen", preview.HotkeyLastRegion);

        Assert.True(preview.HasIgnoredIeHotkey);
        Assert.Equal("Ctrl + Shift + PrintScreen", preview.IgnoredIeHotkeyValue);
        Assert.Single(preview.ExternalCommandsFound);
        Assert.Equal("MS Paint", preview.ExternalCommandsFound[0]);

        Assert.Equal(2, preview.TitleFixRules.Count);
        Assert.Equal(" - Google Chrome.*", preview.TitleFixRules[0].Pattern); // leading space preserved!
        Assert.Equal(" - Mozilla Firefox.*", preview.TitleFixRules[1].Pattern);

        Assert.NotEmpty(preview.BuildSummaryLines(current));
        string sample = preview.BuildSampleFileName();
        Assert.StartsWith("20", sample);
        Assert.DoesNotContain("Google Chrome", sample); // Leading-space Chrome rule cleans suffix.

        preview.ApplyTo(current);
        Assert.Equal("pt-PT", current.Language);
        Assert.Equal("DPAPI:encrypted-secret-blob", current.HttpTokenProtected);
        Assert.Equal(AppSettings.PostModePicker, current.PostCaptureMode);
        Assert.Equal("Ctrl+PrintScreen", current.Hotkeys.Region);
        Assert.Equal("Ctrl+Alt+Enter", current.Hotkeys.Fullscreen);
        Assert.Equal("Shift+PrintScreen", current.Hotkeys.Additional[HotkeySettings.ActionLastRegion]);
        Assert.True(current.WindowTransparentCorners);
        Assert.Equal("context_menu", current.TrayLeftClickAction);
        Assert.Equal("open_last_in_explorer", current.TrayDoubleClickAction);
    }

    [Fact]
    public void GreenshotImporter_MapsNonPickerDestinationsAndOverwriteFalseToAsk()
    {
        var ini = "[Core]\nDestinations=Editor,Clipboard,FileDefault\nOutputFileAllowOverwrite=False\n";
        var preview = GreenshotImportPreview.Parse(ini, new AppSettings());
        Assert.Equal(AppSettings.PostModeAuto, preview.PostCaptureMode);
        Assert.Equal(["open_editor", "copy_image", "save_direct"], preview.AutoPostDestinations);
        Assert.Equal(AppSettings.FilePolicyAsk, preview.OutputFileIfExists);
        Assert.False(preview.HasIgnoredIeHotkey);

        var unknown = GreenshotImportPreview.Parse("[Core]\nDestinations=SomethingExternal\n", new AppSettings());
        Assert.Equal(AppSettings.PostModePreview, unknown.PostCaptureMode);
    }

    [Fact]
    public void GreenshotImporter_DestinationsAndTrayActionsWhenDoubleClickNoneMapsToNone()
    {
        var preview = GreenshotImportPreview.Parse("[Core]\nLeftClickAction=OPEN_MAIN_WINDOW\nDoubleClickAction=NONE\n", new AppSettings());
        Assert.Equal("show_main", preview.TrayLeftClickAction);
        Assert.Equal("none", preview.TrayDoubleClickAction);
    }

    // ───────────────────────────── Recipes & Settings defaults ─────────────────────────────

    [Theory]
    [InlineData("preview", "preview")]
    [InlineData("copy", "copy")]
    [InlineData("edit", "edit")]
    [InlineData("picker", "picker")]
    [InlineData("save_direct", "save_direct")]
    [InlineData("upload", "upload")]
    [InlineData("something_unknown", "preview")]
    public void CaptureRecipe_SanitizeAcceptsM12PostActionsAndFallsBackForUnknown(string input, string expected)
    {
        var clean = CaptureRecipe.Sanitize(new CaptureRecipe { Name = "Test", PostAction = input, DelaySeconds = 3 });
        Assert.NotNull(clean);
        Assert.Equal(expected, clean.PostAction);
        Assert.Equal(3, clean.DelaySeconds);
    }

    [Fact]
    public void AppSettings_M12DefaultsAreSafeForUpgrades()
    {
        var s = new AppSettings();
        Assert.Equal("preview", s.PostCaptureMode);
        Assert.True(s.SaveToLibrary);
        Assert.Equal("auto_rename", s.OutputFileIfExists);
        Assert.True(s.CleanWindowTitles);
        Assert.False(s.PlayCameraSound);
        Assert.Equal("show_main", s.TrayLeftClickAction);
        Assert.Equal("none", s.TrayDoubleClickAction);
        Assert.Equal(["PNG", "DIB"], s.ClipboardFormats);
        Assert.NotEmpty(s.TitleFixRules);
    }
}
