using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Destinations;
using PrintSync.Services.Editor;
using PrintSync.Services.Localization;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public sealed class M17RecipesV2Tests
{
    private static Bitmap SolidBitmap(int w, int h, Color color)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.Clear(color);
        return bmp;
    }

    private sealed class FakeOcrProvider : IOcrProvider
    {
        public string Name => "Fake";
        public Func<OcrResult> ResultFactory { get; set; } = () => new OcrResult { Text = "olá mundo", Lines = ["olá mundo"], ProviderName = "Fake" };
        public int Calls;
        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(ResultFactory());
        }
    }

    private sealed class FakeDestination(string id, bool succeed = true, string? outputPath = null, string? url = null) : IDestinationHandler
    {
        public int Calls;
        public int LastWidth;
        public int LastHeight;
        public string Id => id;
        public bool IsAvailable(AppSettings settings, ExportContext ctx) => true;
        public Task<DestinationResult> ExecuteAsync(ExportContext ctx, CancellationToken ct)
        {
            Calls++;
            LastWidth = ctx.Width;
            LastHeight = ctx.Height;
            return Task.FromResult(succeed
                ? DestinationResult.Ok(id, "ok", outputPath: outputPath, url: url)
                : DestinationResult.Fail(id, "boom"));
        }
    }

    [Fact]
    public void Migration_LegacyRecipeToSteps_AndCustomStepsSurviveSanitizeClone()
    {
        var legacy = new CaptureRecipe { Name = "Docs", Mode = CaptureRecipe.ModeFullscreen, DelaySeconds = 2, PostAction = CaptureRecipe.PostCopy };
        CaptureRecipe clean = CaptureRecipe.Sanitize(legacy)!;
        Assert.False(string.IsNullOrWhiteSpace(clean.Id));
        Assert.False(clean.HasCustomSteps);

        List<RecipeStep> migrated = RecipeMigrator.ToSteps(clean);
        Assert.Equal(2, migrated.Count);
        Assert.Equal(RecipeStep.TypeCapture, migrated[0].Type);
        Assert.Equal("fullscreen", migrated[0].Mode);
        Assert.Equal(2000, migrated[0].DelayMs);
        Assert.Equal(RecipeStep.TypePost, migrated[1].Type);
        Assert.Equal(CaptureRecipe.PostCopy, migrated[1].PostAction);

        var custom = new CaptureRecipe
        {
            Name = "Custom",
            Hotkey = "ctrl+alt+r",
            McpEnabled = true,
            Steps =
            [
                new RecipeStep { Type = "Capture", Mode = "REGION", DelayMs = -50 },
                new RecipeStep { Type = "UnknownType" },
                new RecipeStep { Type = "Redact", PresetName = "email", Effect = "pixelate", PaddingPx = 500, OnError = "continue", RelativeAnchor = "weird" },
                new RecipeStep { Type = "Annotate", RelativeAnchor = "BOTTOM_RIGHT", Annotations = [new Annotation { Kind = AnnotationKind.Text, Text = "WM", Width = 100, Height = 30 }] }
            ]
        };
        CaptureRecipe normalized = CaptureRecipe.NormalizeList([custom]).Single();
        Assert.True(normalized.HasCustomSteps);
        Assert.Equal(3, normalized.Steps.Count); // unknown step dropped
        Assert.Equal("region", normalized.Steps[0].Mode);
        Assert.Equal(0, normalized.Steps[0].DelayMs);
        Assert.Equal("Email", normalized.Steps[1].PresetName);
        Assert.Equal("Pixelate", normalized.Steps[1].Effect);
        Assert.Equal(50, normalized.Steps[1].PaddingPx);
        Assert.Equal("continue", normalized.Steps[1].OnError);
        Assert.Equal("bottom_right", normalized.Steps[2].RelativeAnchor);
        Assert.True(HotkeyBinding.TryParse("ctrl+alt+r", out var hk));
        Assert.Equal(hk.ToString(), normalized.Hotkey);
        Assert.Contains("Capture", normalized.Describe("region", "copy"));

        CaptureRecipe copy = normalized.Clone();
        copy.Steps[2].Annotations[0] = copy.Steps[2].Annotations[0] with { Text = "CHANGED" };
        Assert.Equal("WM", normalized.Steps[2].Annotations[0].Text); // deep clone

        // Duplicate ids are reassigned in NormalizeList.
        var a = CaptureRecipe.Sanitize(new CaptureRecipe { Id = "same", Name = "A" })!;
        var b = CaptureRecipe.Sanitize(new CaptureRecipe { Id = "same", Name = "B" })!;
        var list = CaptureRecipe.NormalizeList([a, b]);
        Assert.NotEqual(list[0].Id, list[1].Id);
    }

    [Fact]
    public void AnchorResolver_PositionsWatermarkRelatively()
    {
        var ann = new Annotation { Kind = AnnotationKind.Text, Text = "WM", Width = 200, Height = 40, X = 5, Y = 5 };
        Annotation p1080 = RecipeAnchorResolver.Position(ann, "bottom_right", -20, -20, 1920, 1080);
        Assert.Equal(1700, p1080.X);
        Assert.Equal(1020, p1080.Y);

        Annotation p600 = RecipeAnchorResolver.Position(ann, "bottom_right", -20, -20, 800, 600);
        Assert.Equal(580, p600.X);
        Assert.Equal(540, p600.Y);

        Annotation center = RecipeAnchorResolver.Position(ann, "center", 0, 0, 1920, 1080);
        Assert.Equal(860, center.X);
        Assert.Equal(520, center.Y);

        Annotation topLeft = RecipeAnchorResolver.Position(ann, "top_left", 10, 12, 800, 600);
        Assert.Equal(10, topLeft.X);
        Assert.Equal(12, topLeft.Y);

        Annotation none = RecipeAnchorResolver.Position(ann, "", 50, 50, 800, 600);
        Assert.Equal(5, none.X);
        Assert.Equal(5, none.Y);
    }

    [Fact]
    public async Task Pipeline_RunsSequence_AppliesEffectAndPassesImageToDestination()
    {
        var ocrProvider = new FakeOcrProvider();
        using var ocr = new OcrService([ocrProvider]);
        var fakeDest = new FakeDestination("fake_dest", outputPath: @"C:\out\x.png", url: "https://example.com/x.png");
        int captureCalls = 0;

        var recipe = new CaptureRecipe
        {
            Name = "Pipeline",
            Steps =
            [
                new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "fullscreen" },
                new RecipeStep { Type = RecipeStep.TypeEffect, EffectName = "Resize", EffectParam1 = 200, EffectParam2 = 0 },
                new RecipeStep { Type = RecipeStep.TypeOcr, Target = "status" },
                new RecipeStep { Type = RecipeStep.TypeDestination, DestinationId = "fake_dest" }
            ]
        };
        var deps = new RecipePipelineDependencies
        {
            Ocr = ocr,
            Headless = true,
            Handlers = [fakeDest],
            CaptureAsync = (_, _) => { captureCalls++; return Task.FromResult<Bitmap?>(SolidBitmap(400, 300, Color.White)); }
        };

        RecipeRunResult result = await RecipePipelineRunner.RunAsync(recipe, deps);

        Assert.True(result.Success, result.Error);
        Assert.Equal(1, captureCalls);
        Assert.Equal("olá mundo", result.TextResult);
        Assert.Equal(@"C:\out\x.png", result.SavedPath);
        Assert.Equal("https://example.com/x.png", result.Url);
        Assert.Equal(1, fakeDest.Calls);
        Assert.Equal(200, fakeDest.LastWidth);
        Assert.Equal(150, fakeDest.LastHeight);
        Assert.Equal(4, result.StepsLog.Count);
        Assert.All(result.StepsLog, l => Assert.Equal("ok", l.Status));
        using var decoded = new Bitmap(new MemoryStream(result.ImagePng!, false));
        Assert.Equal(200, decoded.Width);
        Assert.Equal(150, decoded.Height);
    }

    [Theory]
    [InlineData(1920, 1080, 1850, 1040)]
    [InlineData(800, 600, 730, 560)]
    public async Task Pipeline_AnnotateBottomRight_PaintsPixelsAtExpectedCorner(int width, int height, int checkX, int checkY)
    {
        var recipe = new CaptureRecipe
        {
            Name = "Watermark",
            Steps =
            [
                new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "fullscreen" },
                new RecipeStep
                {
                    Type = RecipeStep.TypeAnnotate,
                    RelativeAnchor = "bottom_right",
                    OffsetX = -10,
                    OffsetY = -10,
                    Annotations = [new Annotation { Kind = AnnotationKind.Rectangle, X = 0, Y = 0, Width = 120, Height = 60, Color = "#FFFF0000", FillColor = "#FFFF0000" }]
                }
            ]
        };
        var deps = new RecipePipelineDependencies
        {
            Headless = true,
            CaptureAsync = (_, _) => Task.FromResult<Bitmap?>(SolidBitmap(width, height, Color.White))
        };
        RecipeRunResult result = await RecipePipelineRunner.RunAsync(recipe, deps);
        Assert.True(result.Success, result.Error);
        using var bmp = new Bitmap(new MemoryStream(result.ImagePng!, false));
        Assert.Equal(width, bmp.Width);
        Color corner = bmp.GetPixel(checkX, checkY);
        Assert.True(corner.R > 200 && corner.G < 60 && corner.B < 60, $"Expected red watermark pixel at ({checkX},{checkY}) but got {corner}.");
        Color background = bmp.GetPixel(10, 10);
        Assert.True(background.R > 240 && background.G > 240 && background.B > 240);
    }

    [Fact]
    public async Task Pipeline_AbortSavesEmergency_ContinueKeepsGoing()
    {
        var fail = new FakeDestination("fail_dest", succeed: false);
        var ok = new FakeDestination("ok_dest");
        byte[]? emergency = null;

        CaptureRecipe BuildRecipe(string onError) => new()
        {
            Name = "Errors",
            Steps =
            [
                new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "fullscreen" },
                new RecipeStep { Type = RecipeStep.TypeDestination, DestinationId = "fail_dest", OnError = onError },
                new RecipeStep { Type = RecipeStep.TypeDestination, DestinationId = "ok_dest" }
            ]
        };
        RecipePipelineDependencies BuildDeps() => new()
        {
            Headless = true,
            Handlers = [fail, ok],
            EmergencySave = (png, _) => emergency = png,
            CaptureAsync = (_, _) => Task.FromResult<Bitmap?>(SolidBitmap(100, 80, Color.White))
        };

        RecipeRunResult aborted = await RecipePipelineRunner.RunAsync(BuildRecipe("abort"), BuildDeps());
        Assert.False(aborted.Success);
        Assert.True(aborted.EmergencySaved);
        Assert.NotNull(emergency);
        Assert.Equal(0, ok.Calls);
        Assert.Equal(["ok", "failed"], aborted.StepsLog.Select(l => l.Status));

        emergency = null;
        fail = new FakeDestination("fail_dest", succeed: false);
        ok = new FakeDestination("ok_dest");
        RecipeRunResult continued = await RecipePipelineRunner.RunAsync(BuildRecipe("continue"), BuildDeps());
        Assert.True(continued.Success, continued.Error);
        Assert.False(continued.EmergencySaved);
        Assert.Null(emergency);
        Assert.Equal(1, ok.Calls);
        Assert.Equal(["ok", "failed", "ok"], continued.StepsLog.Select(l => l.Status));
    }

    [Fact]
    public async Task Pipeline_RedactStep_AppliesBlackout_AndFailsWhenRequiredButNoMatch()
    {
        var provider = new FakeOcrProvider
        {
            ResultFactory = () => new OcrResult
            {
                Text = "teste@exemplo.pt",
                Lines = ["teste@exemplo.pt"],
                Blocks = [new OcrBlock { Text = "teste@exemplo.pt", X = 20, Y = 20, Width = 160, Height = 30 }],
                ImageWidth = 400, ImageHeight = 100, ProviderName = "Fake"
            }
        };
        using var ocr = new OcrService([provider]);
        var recipe = new CaptureRecipe
        {
            Name = "Redact",
            Steps =
            [
                new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "fullscreen" },
                new RecipeStep { Type = RecipeStep.TypeRedact, PresetName = "Email", Effect = "Blackout", PaddingPx = 0 }
            ]
        };
        var deps = new RecipePipelineDependencies
        {
            Ocr = ocr,
            Headless = true,
            CaptureAsync = (_, _) => Task.FromResult<Bitmap?>(SolidBitmap(400, 100, Color.White))
        };
        RecipeRunResult result = await RecipePipelineRunner.RunAsync(recipe, deps);
        Assert.True(result.Success, result.Error);
        using var bmp = new Bitmap(new MemoryStream(result.ImagePng!, false));
        Color center = bmp.GetPixel(100, 35);
        Assert.Equal(Color.FromArgb(255, 0, 0, 0), center);

        provider.ResultFactory = () => new OcrResult { Text = "", Blocks = [], ImageWidth = 400, ImageHeight = 100, ProviderName = "Fake" };
        var strict = new CaptureRecipe
        {
            Name = "Strict",
            Steps =
            [
                new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "fullscreen" },
                new RecipeStep { Type = RecipeStep.TypeRedact, Pattern = "segredo", FailIfNoMatches = true }
            ]
        };
        RecipeRunResult failed = await RecipePipelineRunner.RunAsync(strict, deps);
        Assert.False(failed.Success);
        Assert.Contains(Localizer.Instance.Get("Recipe_Error_NoRedactionMatches"), failed.Error);
    }

    [Fact]
    public async Task Pipeline_UserPromptHeadless_UsesAutoConfirmSetting()
    {
        CaptureRecipe BuildRecipe(bool autoConfirm) => new()
        {
            Name = "Prompt",
            Steps =
            [
                new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "fullscreen" },
                new RecipeStep { Type = RecipeStep.TypeUserPrompt, PromptText = "Continue?", AutoConfirmInHeadless = autoConfirm }
            ]
        };
        var deps = new RecipePipelineDependencies
        {
            Headless = true,
            CaptureAsync = (_, _) => Task.FromResult<Bitmap?>(SolidBitmap(40, 30, Color.White))
        };

        RecipeRunResult cancelled = await RecipePipelineRunner.RunAsync(BuildRecipe(false), deps);
        Assert.False(cancelled.Success);
        Assert.True(cancelled.Cancelled);
        Assert.Equal("cancelled", cancelled.StepsLog[^1].Status);

        RecipeRunResult ok = await RecipePipelineRunner.RunAsync(BuildRecipe(true), deps);
        Assert.True(ok.Success, ok.Error);
    }

    [Fact]
    public async Task Pipeline_CaptureCancelled_ReturnsCancelledResult()
    {
        var recipe = new CaptureRecipe
        {
            Name = "Cancel",
            Steps = [new RecipeStep { Type = RecipeStep.TypeCapture, Mode = "region" }]
        };
        var deps = new RecipePipelineDependencies
        {
            Headless = true,
            CaptureAsync = (_, _) => Task.FromResult<Bitmap?>(null)
        };
        RecipeRunResult result = await RecipePipelineRunner.RunAsync(recipe, deps);
        Assert.False(result.Success);
        Assert.True(result.Cancelled);
        Assert.Single(result.StepsLog);
        Assert.Equal("cancelled", result.StepsLog[0].Status);
    }
}
