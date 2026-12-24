using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PrintSync.Services.Config;
using PrintSync.Services.Performance;

namespace PrintSync.Tests;

public sealed class M19PerformanceProfileTests
{
    [Fact]
    public void DiffCalculator_DetectsStableAndChangingFrames()
    {
        byte[] a = [10, 20, 30, 40];
        byte[] b = [12, 20, 30, 40];
        Assert.Equal(0.5, DiffCalculator.MeanAbsoluteDifference(a, b), 5);
        Assert.Equal(0, DiffCalculator.MeanAbsoluteDifference(a, a), 5);
        Assert.Equal(0, DiffCalculator.MeanAbsoluteDifference([], []), 5);

        Assert.False(DiffCalculator.IsStable([0.2, 0.3]));
        Assert.True(DiffCalculator.IsStable([0.2, 0.3, 0.1]));
        Assert.False(DiffCalculator.IsStable([0.2, 9.0, 0.1]));
        Assert.True(DiffCalculator.IsStable([0.2, 0.2, 0.2], threshold: 1.0));
        Assert.False(DiffCalculator.IsStable([0.2, 0.2, 0.2], threshold: 0.1));
    }

    [Fact]
    public async Task ScreenStabilizer_BecomesStableWhenFramesStopChanging()
    {
        int call = 0;
        byte[] moving = [0, 0, 0, 0];
        byte[] still = [50, 50, 50, 50];
        var stabilizer = new ScreenStabilizer(() =>
        {
            call++;
            // First 3 frames change, then settle on identical frames.
            return call <= 3 ? [.. moving, (byte)(call * 40), 0, 0, 0] : still;
        });

        bool stable = await stabilizer.WaitUntilStableAsync(timeoutMs: 3000, stableMs: 100, sampleIntervalMs: 20);
        Assert.True(stable);
        Assert.True(call >= 6);
    }

    [Fact]
    public async Task ScreenStabilizer_GivesUpOnContinuousMotion()
    {
        int call = 0;
        var stabilizer = new ScreenStabilizer(() => [(byte)(call++ * 37), 1, 2, 3]);
        bool stable = await stabilizer.WaitUntilStableAsync(timeoutMs: 400, stableMs: 100, sampleIntervalMs: 20);
        Assert.False(stable);
    }

    [Theory]
    [InlineData("auto", "auto")]
    [InlineData(" ON ", "on")]
    [InlineData("off", "off")]
    [InlineData("true", "on")]
    [InlineData("bogus", "auto")]
    [InlineData(null, "auto")]
    public void PerformanceTuning_NormalizesRdpMode(string? input, string expected) =>
        Assert.Equal(expected, PerformanceTuning.NormalizeRdpMode(input));

    [Fact]
    public void PerformanceTuning_EffectiveOptimizeForRdp_RespectsOverrideAndSession()
    {
        Assert.True(PerformanceTuning.EffectiveOptimizeForRdp("on", terminalServerSession: false));
        Assert.False(PerformanceTuning.EffectiveOptimizeForRdp("off", terminalServerSession: true));
        Assert.True(PerformanceTuning.EffectiveOptimizeForRdp("auto", terminalServerSession: true));
        Assert.False(PerformanceTuning.EffectiveOptimizeForRdp("auto", terminalServerSession: false));
    }

    [Fact]
    public void UiAutomationSnapService_PureHelpers()
    {
        int self = Environment.ProcessId;
        Assert.True(UiAutomationSnapService.IsExcludedProcess(self, "PrintSync", []));
        Assert.True(UiAutomationSnapService.IsExcludedProcess(999, "chrome.exe", ["Chrome"]));
        Assert.False(UiAutomationSnapService.IsExcludedProcess(999, "notepad", ["Chrome"]));
        Assert.False(UiAutomationSnapService.IsExcludedProcess(999, "notepad", null));

        Assert.True(UiAutomationSnapService.ShouldClimb(new Rectangle(10, 10, 2, 20)));
        Assert.False(UiAutomationSnapService.ShouldClimb(new Rectangle(10, 10, 8, 20)));

        var clamped = UiAutomationSnapService.ClampToWindow(
            new Rectangle(0, 0, 500, 500), new Rectangle(100, 100, 200, 200));
        Assert.Equal(new Rectangle(100, 100, 200, 200), clamped);
    }

    [Fact]
    public void ProfileExport_ScrubsAllSecretsAndMarksCleared()
    {
        var settings = new AppSettings
        {
            HttpTokenProtected = "SUPER_SECRET_HTTP",
            WebhookTokenProtected = "SUPER_SECRET_WEBHOOK",
            S3SecretKeyProtected = "SUPER_SECRET_S3",
            S3AccessKey = "SUPER_SECRET_ACCESS",
            OutputDirectory = "D:\\Captures",
            CaptureWaitEnabled = true
        };

        string json = ProfileService.BuildExportJson(settings);
        Assert.DoesNotContain("SUPER_SECRET_HTTP", json);
        Assert.DoesNotContain("SUPER_SECRET_WEBHOOK", json);
        Assert.DoesNotContain("SUPER_SECRET_S3", json);
        Assert.DoesNotContain("SUPER_SECRET_ACCESS", json);
        Assert.Contains("\"OutputDirectory\": \"D:\\\\Captures\"", json);
        Assert.Contains("\"CaptureWaitEnabled\": true", json);

        Assert.True(ProfileService.IsSecretField("HttpTokenProtected"));
        Assert.True(ProfileService.IsSecretField("S3AccessKey"));
        Assert.False(ProfileService.IsSecretField("OutputDirectory"));

        JsonObject obj = JsonNode.Parse(json)!.AsObject();
        Assert.True(obj["secrets_cleared"]!.GetValue<bool>());
    }

    [Fact]
    public void ProfileImport_SanitizesSecretsAndCreatesBackup()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PrintSync-Profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string settingsPath = Path.Combine(dir, "settings.json");
            string profilePath = Path.Combine(dir, "profile.json");
            File.WriteAllText(settingsPath, "{\"OutputDirectory\":\"C:\\\\Original\"}");
            File.WriteAllText(profilePath,
                "{\"OutputDirectory\":\"C:\\\\Imported\",\"HttpTokenProtected\":\"LEAKED_TOKEN\",\"CaptureWaitTimeoutMs\":1500}");

            AppSettings imported = ProfileService.ParseImport(profilePath);
            Assert.Equal("C:\\Imported", imported.OutputDirectory);
            Assert.Equal("", imported.HttpTokenProtected);
            Assert.Equal(1500, imported.CaptureWaitTimeoutMs);

            string backup = ProfileService.CreateBackup(settingsPath);
            Assert.True(File.Exists(backup));
            Assert.Contains("C:\\\\Original", File.ReadAllText(backup));

            ProfileImportPreview preview = ProfileService.Describe(imported);
            Assert.True(preview.SecretsCleared);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void AppSettings_M19Settings_RoundTripAndNormalize()
    {
        var settings = new AppSettings
        {
            OptimizeForRdp = "on",
            MinimizeWorkingSetSize = true,
            PrewarmOcr = false,
            CaptureWaitEnabled = true,
            CaptureWaitTimeoutMs = 2500,
            CaptureWaitStableMs = 600,
            UiSnappingEnabled = true,
            UiAutomationExcludedProcesses = ["chrome.exe", "Code"],
            HideTrayIcon = true,
            DisableSettings = true
        };
        string json = JsonSerializer.Serialize(settings);

        string dir = Path.Combine(Path.GetTempPath(), "PrintSync-M19Settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, json.Replace("\"on\"", "\"bogus\"")
                .Replace("\"CaptureWaitTimeoutMs\":2500", "\"CaptureWaitTimeoutMs\":99999")
                .Replace("\"CaptureWaitStableMs\":600", "\"CaptureWaitStableMs\":1"));

            AppSettings loaded = AppSettings.Load(path);
            Assert.Equal("auto", loaded.OptimizeForRdp);
            Assert.True(loaded.MinimizeWorkingSetSize);
            Assert.False(loaded.PrewarmOcr);
            Assert.True(loaded.CaptureWaitEnabled);
            Assert.Equal(30000, loaded.CaptureWaitTimeoutMs);
            Assert.Equal(50, loaded.CaptureWaitStableMs);
            Assert.True(loaded.UiSnappingEnabled);
            Assert.Equal(["chrome", "Code"], loaded.UiAutomationExcludedProcesses);
            Assert.True(loaded.HideTrayIcon);
            Assert.True(loaded.DisableSettings);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
