using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using PrintSync.Services;
using PrintSync.Services.Destinations;
using PrintSync.Services.Integrations;

namespace PrintSync.Tests;

public sealed class M15ExternalCommandTests
{
    private static byte[] MakePng(int w, int h, Color color)
    {
        using var bmp = new Bitmap(w, h);
        using (Graphics g = Graphics.FromImage(bmp)) g.Clear(color);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [Fact]
    public void DefinitionNormalization_SanitizesIdsAndLimits()
    {
        var raw = new List<ExternalCommandDefinition?>
        {
            new() { Id = "bad id:1", Name = "  Paint  ", ExecutablePath = " mspaint.exe ", ArgumentsTemplate = null! },
            new() { Id = "badid1", Name = "Duplicate id drops", ExecutablePath = "other.exe" },
            new() { Id = "ok-2", Name = "", ExecutablePath = null! }
        };
        raw.AddRange(Enumerable.Range(0, 120).Select(i => new ExternalCommandDefinition { Id = $"cmd{i}", Name = $"C{i}" }));

        var normalized = ExternalCommandDefinition.NormalizeList(raw!);
        Assert.Equal(100, normalized.Count);
        Assert.Equal("badid1", normalized[0].Id);
        Assert.Equal("Paint", normalized[0].Name);
        Assert.Equal("mspaint.exe", normalized[0].ExecutablePath);
        Assert.Equal("{0}", normalized[0].ArgumentsTemplate);
        Assert.DoesNotContain(normalized, c => c.Name == "Duplicate id drops");
        Assert.Equal("Command", normalized[1].Name);
        Assert.Equal("", normalized[1].ExecutablePath);
    }

    [Fact]
    public void AppSettings_ExternalCommandsPersistAndExplicitEmptyListIsNotOverwritten()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PrintSync-ExtCmdSettings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var s = new AppSettings
            {
                ExternalCommands = [new ExternalCommandDefinition { Id = "my-cmd", Name = "My Tool", ExecutablePath = "C:\\tools\\tool.exe" }],
                AutoPostDestinations = ["copy_image", "external:my-cmd"]
            };
            s.Save(path);

            AppSettings loaded = AppSettings.Load(path);
            Assert.Single(loaded.ExternalCommands);
            Assert.Equal("My Tool", loaded.ExternalCommands[0].Name);
            Assert.Contains("external:my-cmd", loaded.AutoPostDestinations);

            // Explicit empty list stays empty (user deleted presets on purpose).
            File.WriteAllText(path, "{\"ExternalCommands\":[],\"AutoPostDestinations\":[\"copy_image\"]}");
            AppSettings emptyLoaded = AppSettings.Load(path);
            Assert.Empty(emptyLoaded.ExternalCommands);
            Assert.Equal(["copy_image"], emptyLoaded.AutoPostDestinations);

            // Legacy JSON without ExternalCommands migrates cleanly (MS Paint preset if installed).
            File.WriteAllText(path, "{\"ExportFormat\":\"png\"}");
            AppSettings legacy = AppSettings.Load(path);
            Assert.NotNull(legacy.ExternalCommands);
            Assert.All(legacy.ExternalCommands, c => Assert.True(c.Id is "ms-paint" or "paint-dotnet"));
            if (ExecutableResolver.ResolveMsPaint() is not null)
                Assert.Contains(legacy.ExternalCommands, c => c.Id == ExternalCommandDefinition.PaintPresetId && c.RunInBackground);

            // Unknown external IDs are pruned on Load.
            File.WriteAllText(path, "{\"ExternalCommands\":[],\"AutoPostDestinations\":[\"external:missing\"]}");
            Assert.DoesNotContain(AppSettings.Load(path).AutoPostDestinations, id => id.StartsWith("external:"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void OutcomeProcessor_UrlBeatsClipboardAndRejectsNonHttpSchemes()
    {
        var def = new ExternalCommandDefinition { ParseUriFromOutput = true, OutputToClipboard = true };
        var withUrl = new ProcessRunResult(0, "done: https://imgur.com/abc.png)\n", "", false);
        var d1 = ExternalCommandOutcomeProcessor.DecideOutput(def, withUrl);
        Assert.Equal("https://imgur.com/abc.png", d1.Url);
        Assert.Null(d1.TextToCopy);

        var withBadUrl = new ProcessRunResult(0, "javascript:alert(1)", "", false);
        var d2 = ExternalCommandOutcomeProcessor.DecideOutput(def, withBadUrl);
        Assert.Null(d2.Url);
        Assert.Equal("javascript:alert(1)", d2.TextToCopy); // plain text only, never a URL
    }

    [Fact]
    public void TryReadEditedPng_RequiresValidChangedImage()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ext-edit-{Guid.NewGuid():N}.png");
        byte[] original = MakePng(40, 30, Color.Red);
        byte[] edited = MakePng(80, 60, Color.Blue);
        try
        {
            File.WriteAllBytes(path, original);
            Assert.False(ExternalCommandOutcomeProcessor.TryReadEditedPng(path, original, out _, out _, out _));

            File.WriteAllBytes(path, edited);
            Assert.True(ExternalCommandOutcomeProcessor.TryReadEditedPng(path, original, out byte[]? result, out int w, out int h));
            Assert.NotNull(result);
            Assert.Equal(80, w);
            Assert.Equal(60, h);

            File.WriteAllText(path, "not an image at all");
            Assert.False(ExternalCommandOutcomeProcessor.TryReadEditedPng(path, original, out _, out _, out _));
        }
        finally { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    }

    private sealed class RecordingRunner : IProcessRunner
    {
        public ProcessRunRequest? LastRequest;
        public int Calls;
        public Func<ProcessRunRequest, ProcessRunResult> Behavior { get; set; } = _ => new ProcessRunResult(0, "", "", false);

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastRequest = request;
            return Task.FromResult(Behavior(request));
        }
    }

    [Fact]
    public async Task Handler_RunsWithoutShell_PassesTokensAndCleansTempForBlockingCommands()
    {
        var runner = new RecordingRunner();
        var def = new ExternalCommandDefinition
        {
            Id = "test1",
            Name = "Tool & Script",
            ExecutablePath = Environment.ProcessPath!,
            ArgumentsTemplate = "--input {0} --text \"a & b; c\"",
            RunInBackground = false,
            RedirectOutput = false
        };
        byte[] png = MakePng(50, 40, Color.Green);
        var ctx = new ExportContext { PngBytes = png, Width = 50, Height = 40, Settings = new AppSettings() };

        DestinationResult result = await new ExternalCommandDestinationHandler(def, runner).ExecuteAsync(ctx, CancellationToken.None);
        Assert.True(result.Success);
        Assert.Equal(1, runner.Calls);
        Assert.NotNull(runner.LastRequest);
        Assert.Contains("a & b; c", runner.LastRequest!.Arguments); // single literal token, never shell-split
        Assert.Contains(runner.LastRequest.Arguments, a => a.EndsWith(".png") && !File.Exists(a)); // temp file deleted after blocking run
        Assert.True(runner.LastRequest.WaitForExit);
        Assert.Equal("external:test1", new ExternalCommandDestinationHandler(def).Id);
    }

    [Fact]
    public async Task Handler_BackgroundLeavesTempForReaderAndSetsOpensWindow()
    {
        var runner = new RecordingRunner();
        var def = new ExternalCommandDefinition
        {
            Id = "paint-test",
            Name = "MS Paint",
            ExecutablePath = "mspaint.exe",
            RunInBackground = true,
            RedirectOutput = false
        };
        var ctx = new ExportContext { PngBytes = MakePng(30, 20, Color.Yellow), Width = 30, Height = 20, Settings = new AppSettings() };
        DestinationResult result = await new ExternalCommandDestinationHandler(def, runner).ExecuteAsync(ctx, CancellationToken.None);
        Assert.True(result.Success);
        Assert.True(result.OpensWindow);
        Assert.False(runner.LastRequest!.WaitForExit);
        Assert.False(runner.LastRequest.RedirectOutput);
        Assert.True(File.Exists(runner.LastRequest.Arguments.Single())); // still present for Paint; 24h sweeper cleans later
        try { File.Delete(runner.LastRequest.Arguments.Single()); } catch { }
    }

    [Fact]
    public async Task Handler_BlocksShellInterpretersByDefaultAndPropagatesErrorsAndEditedFile()
    {
        var runner = new RecordingRunner();
        var shellDef = new ExternalCommandDefinition { Id = "s1", Name = "Shell", ExecutablePath = "cmd.exe", ArgumentsTemplate = "/c dir" };
        var ctx = new ExportContext { PngBytes = MakePng(20, 20, Color.Black), Width = 20, Height = 20, Settings = new AppSettings() };
        Assert.False((await new ExternalCommandDestinationHandler(shellDef, runner).ExecuteAsync(ctx, CancellationToken.None)).Success);
        Assert.Equal(0, runner.Calls); // never spawned

        var missingDef = new ExternalCommandDefinition { Id = "m1", Name = "Missing", ExecutablePath = @"C:\missing-definitely-12345.exe" };
        Assert.False((await new ExternalCommandDestinationHandler(missingDef, runner).ExecuteAsync(ctx, CancellationToken.None)).Success);
        Assert.Equal(0, runner.Calls);

        ctx.Settings.AllowShellInterpreters = true;
        Assert.True((await new ExternalCommandDestinationHandler(shellDef, runner).ExecuteAsync(ctx, CancellationToken.None)).Success);
        Assert.Equal(1, runner.Calls);

        // Non-zero exit and timeout produce failure results.
        runner.Behavior = _ => new ProcessRunResult(2, "", "boom", false);
        var failDef = new ExternalCommandDefinition { Id = "f1", Name = "F", ExecutablePath = Environment.ProcessPath! };
        Assert.False((await new ExternalCommandDestinationHandler(failDef, runner).ExecuteAsync(ctx, CancellationToken.None)).Success);

        runner.Behavior = _ => new ProcessRunResult(-1, "", "", true);
        Assert.False((await new ExternalCommandDestinationHandler(failDef, runner).ExecuteAsync(ctx, CancellationToken.None)).Success);

        // ReturnEditedFile updates the pipeline context with the new image and invalidates cached path.
        byte[] editedBytes = MakePng(120, 90, Color.Purple);
        runner.Behavior = req =>
        {
            File.WriteAllBytes(req.Arguments.Single(a => a.EndsWith(".png")), editedBytes);
            return new ProcessRunResult(0, "", "", false);
        };
        var editDef = new ExternalCommandDefinition
        {
            Id = "e1",
            Name = "Editor",
            ExecutablePath = Environment.ProcessPath!,
            RunInBackground = false,
            ReturnEditedFile = true
        };
        ctx.OutputPath = @"C:\old\automatic.png";
        DestinationResult editResult = await new ExternalCommandDestinationHandler(editDef, runner).ExecuteAsync(ctx, CancellationToken.None);
        Assert.True(editResult.Success);
        Assert.Equal(120, ctx.Width);
        Assert.Equal(90, ctx.Height);
        Assert.Equal(editedBytes, ctx.PngBytes);
        Assert.Null(ctx.OutputPath);
    }

    [Fact]
    public void CatalogAndFactory_ExposeVisibleExternalCommandsWithFriendlyLabels()
    {
        var settings = new AppSettings
        {
            ExternalCommands =
            [
                new ExternalCommandDefinition { Id = "paint", Name = "MS Paint", ExecutablePath = "mspaint.exe", ShowInMenu = true },
                new ExternalCommandDefinition { Id = "hidden", Name = "Hidden", ExecutablePath = "h.exe", ShowInMenu = false }
            ]
        };
        var pickerIds = DestinationCatalog.BuildPickerOrder(settings);
        Assert.Contains("external:paint", pickerIds);
        Assert.DoesNotContain("external:hidden", pickerIds);
        Assert.Equal("MS Paint", DestinationCatalog.LabelFor("external:paint", settings));

        List<IDestinationHandler> handlers = CoreDestinationFactory.CreateHandlers(
            new DestinationDependencies { SettingsProvider = () => settings });
        Assert.Contains(handlers, h => h.Id == "external:paint");
        Assert.Contains(handlers, h => h.Id == "external:hidden"); // invocable in recipes even if hidden from menu
    }

    [Fact]
    public void CleanupOldTempFiles_DeletesOnlyExpiredCommandImagesAndIgnoresMissingDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PrintSync-ExtCmdCleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string oldFile = Path.Combine(dir, "cmd-old.png");
            string freshFile = Path.Combine(dir, "cmd-fresh.png");
            string otherFile = Path.Combine(dir, "keep.txt");
            File.WriteAllBytes(oldFile, [1, 2, 3]);
            File.WriteAllBytes(freshFile, [4, 5, 6]);
            File.WriteAllBytes(otherFile, [7, 8, 9]);
            DateTime oldTime = DateTime.UtcNow.AddDays(-2);
            File.SetLastWriteTimeUtc(oldFile, oldTime);
            File.SetLastWriteTimeUtc(otherFile, oldTime);

            ExternalCommandOutcomeProcessor.CleanupOldTempFiles(dir);

            Assert.False(File.Exists(oldFile));
            Assert.True(File.Exists(freshFile));
            Assert.True(File.Exists(otherFile));

            // Missing directories must be a silent no-op (first run or removed temp folders).
            ExternalCommandOutcomeProcessor.CleanupOldTempFiles(Path.Combine(dir, "does-not-exist"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
