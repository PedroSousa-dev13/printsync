using System.Drawing;
using System.IO;
using PrintSync.Services;
using PrintSync.Services.Config;
using PrintSync.Services.Ocr;

namespace PrintSync.Tests;

public sealed class OcrCopyBehaviorTests
{
    [Fact]
    public void NewSettings_DefaultToInteractiveAreaSelection()
    {
        var settings = new AppSettings();
        Assert.False(settings.AutoCopyOcrText);
    }

    [Fact]
    public void Load_LegacySettingsWithoutAutoCopyField_DefaultsToInteractive()
    {
        string dir = Path.Combine(Path.GetTempPath(), "printsync-autocopy-" + Guid.NewGuid().ToString("N"));
        string file = Path.Combine(dir, "settings.json");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(file, "{\"DelaySeconds\": 2}");
            AppSettings loaded = AppSettings.Load(file);
            Assert.False(loaded.AutoCopyOcrText);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void SaveLoadAndProfile_RoundTripAutoCopyPreference()
    {
        string dir = Path.Combine(Path.GetTempPath(), "printsync-autocopy-" + Guid.NewGuid().ToString("N"));
        string settingsFile = Path.Combine(dir, "settings.json");
        string profileFile = Path.Combine(dir, "profile.json");
        try
        {
            Directory.CreateDirectory(dir);
            var settings = new AppSettings { AutoCopyOcrText = true };
            settings.Save(settingsFile);
            Assert.True(AppSettings.Load(settingsFile).AutoCopyOcrText);

            ProfileService.Export(settings, profileFile);
            AppSettings imported = ProfileService.ParseImport(profileFile);
            Assert.True(imported.AutoCopyOcrText);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ShouldShowRegionPicker_IsDefaultAndFallsBackWhenThereAreNoBlocks()
    {
        var result = new OcrResult
        {
            Text = "hello world",
            Blocks = [new OcrBlock { Text = "hello world", X = 0, Y = 0, Width = 80, Height = 18 }]
        };

        Assert.True(TextAreaSelection.ShouldShowRegionPicker(autoCopy: false, result));
        Assert.False(TextAreaSelection.ShouldShowRegionPicker(autoCopy: true, result));
        Assert.False(TextAreaSelection.ShouldShowRegionPicker(autoCopy: false, new OcrResult { Text = "hello world" }));
    }

    [Fact]
    public void ResolveAreaText_FallsBackToBlocksWhenTextIsMissing()
    {
        var result = new OcrResult
        {
            Text = "",
            Blocks = [new OcrBlock { Text = "Alpha", X = 0, Y = 0, Width = 40, Height = 16 }]
        };

        Assert.Equal("Alpha", TextAreaSelection.ResolveAreaText(result));
        Assert.Equal("", TextAreaSelection.ResolveAreaText(null));
    }

    [Fact]
    public void ResolveAreaText_JoinsWordBlocksIntoVisualLines()
    {
        var result = new OcrResult
        {
            Text = "Ainda" + Environment.NewLine + "sem" + Environment.NewLine + "resultados" + Environment.NewLine + "escolhe um provider",
            Blocks =
            [
                new OcrBlock { Text = "Ainda", X = 10, Y = 10, Width = 80, Height = 30 },
                new OcrBlock { Text = "sem", X = 100, Y = 12, Width = 60, Height = 28 },
                new OcrBlock { Text = "resultados", X = 170, Y = 10, Width = 150, Height = 30 },
                new OcrBlock { Text = "escolhe", X = 20, Y = 60, Width = 70, Height = 20 },
                new OcrBlock { Text = "um", X = 95, Y = 60, Width = 30, Height = 20 },
                new OcrBlock { Text = "provider", X = 130, Y = 60, Width = 80, Height = 20 }
            ]
        };

        Assert.Equal(
            "Ainda sem resultados" + Environment.NewLine + "escolhe um provider",
            TextAreaSelection.ResolveAreaText(result));
    }

    [Fact]
    public void SelectableBlocks_FilterEmptyAndInvalidBounds()
    {
        var result = new OcrResult
        {
            Blocks =
            [
                new OcrBlock { Text = "ok", X = 1, Y = 2, Width = 10, Height = 12 },
                new OcrBlock { Text = "  ", X = 0, Y = 0, Width = 10, Height = 10 },
                new OcrBlock { Text = "zero", X = 0, Y = 0, Width = 0, Height = 10 }
            ]
        };

        List<OcrBlock> blocks = TextAreaSelection.SelectableBlocks(result);
        Assert.Single(blocks);
        Assert.Equal("ok", blocks[0].Text);
    }

    [Fact]
    public async Task CropAndRecognizeAreaAsync_ReturnsCropAndOcrResult()
    {
        using var source = new Bitmap(120, 60);
        using (Graphics g = Graphics.FromImage(source)) g.Clear(Color.White);
        byte[] png = ScreenCapture.ToPng(source);

        var provider = new RecordingOcrProvider();
        using var ocr = new OcrService([provider]);
        (byte[] croppedPng, OcrResult result) = await TextAreaSelection.CropAndRecognizeAreaAsync(
            ocr, png, new Rectangle(15, 10, 40, 20));

        using var ms = new MemoryStream(croppedPng);
        using var cropped = new Bitmap(ms);
        Assert.Equal(40, cropped.Width);
        Assert.Equal(20, cropped.Height);
        Assert.Equal("area text", result.Text);
        Assert.Equal(40, provider.LastWidth);
        Assert.Equal(20, provider.LastHeight);
    }

    private sealed class RecordingOcrProvider : IOcrProvider
    {
        public string Name => "RecordingOCR";
        public int LastWidth;
        public int LastHeight;

        public Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            using var ms = new MemoryStream(pngBytes);
            using var bmp = new Bitmap(ms);
            LastWidth = bmp.Width;
            LastHeight = bmp.Height;
            return Task.FromResult(new OcrResult { Text = "area text", Lines = ["area text"], ProviderName = Name });
        }
    }
}
