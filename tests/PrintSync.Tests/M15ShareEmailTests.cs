using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PrintSync.Services;
using PrintSync.Services.Destinations;
using PrintSync.Services.GreenshotImport;
using PrintSync.Services.Integrations;

namespace PrintSync.Tests;

public class M15ShareEmailTests
{
    [Theory]
    [InlineData("a@x.pt; b@y.pt", new[] { "a@x.pt", "b@y.pt" })]
    [InlineData("a@x.pt, b@y.pt; a@x.pt", new[] { "a@x.pt", "b@y.pt" })]
    [InlineData("  ana@exemplo.pt \r\n bruno@exemplo.pt ", new[] { "ana@exemplo.pt", "bruno@exemplo.pt" })]
    [InlineData("", new string[0])]
    [InlineData(null, new string[0])]
    public void EmailService_ParseRecipients(string? input, string[] expected)
    {
        Assert.Equal(expected, EmailService.ParseRecipients(input));
    }

    [Fact]
    public void EmailService_MapiResultCodes_Mapping()
    {
        Assert.True(EmailService.DescribeMapiResult(0).Success);
        Assert.True(EmailService.DescribeMapiResult(1).Cancelled);
        Assert.False(EmailService.DescribeMapiResult(2).Success);
        Assert.False(EmailService.DescribeMapiResult(3).Cancelled);
        Assert.False(EmailService.DescribeMapiResult(14).Success);
        Assert.Contains("99", EmailService.DescribeMapiResult(99).Message);
    }

    [Fact]
    public void EmailService_BuildSubject_ExpandsTitleToken()
    {
        var settings = new AppSettings { TitleFixRules = [] };
        var ctx = new ExportContext { PngBytes = [1], Title = "Relatório final", Width = 10, Height = 20 };
        Assert.Equal("Relatório final", EmailService.BuildSubject("{title}", ctx, settings));
        Assert.Equal("Foto: Relatório final", EmailService.BuildSubject("Foto: {title}", ctx, settings));
        Assert.Equal("Relatório final", EmailService.BuildSubject("", ctx, settings));
        string safe = EmailService.BuildSubject("Olá\r\nmundo: 100%", ctx, settings);
        Assert.Equal("Olá mundo: 100%", safe);
        Assert.DoesNotContain("\r", safe);
        Assert.DoesNotContain("\n", safe);
    }

    [Fact]
    public void AppSettings_EmailNormalization()
    {
        Assert.Equal("mapi", AppSettings.NormalizeEmailMethod(" MAPI "));
        Assert.Equal("outlook", AppSettings.NormalizeEmailMethod(null));
        Assert.Equal("Text", AppSettings.NormalizeMailFormat("text"));
        Assert.Equal("Html", AppSettings.NormalizeMailFormat("html"));
    }

    [Fact]
    public void Catalog_IncludesEmailAndWinShare_RespectingModules()
    {
        var settings = new AppSettings();
        Assert.Contains("email", DestinationCatalog.BuildEditorOrder(settings));
        if (WindowsShareService.IsSupported())
            Assert.Contains("win_share", DestinationCatalog.BuildPickerOrder(settings));

        settings.ExcludedDestinations = ["email"];
        Assert.DoesNotContain("email", DestinationCatalog.BuildEditorOrder(settings));
        settings.ExcludedDestinations = [];
        settings.DisabledDestinationModules = ["win10extras"];
        Assert.DoesNotContain("win_share", DestinationCatalog.BuildPickerOrder(settings));
        Assert.False(string.IsNullOrWhiteSpace(PrintSync.Services.Localization.Localizer.Instance.Get("Dest_Email")));
        Assert.False(string.IsNullOrWhiteSpace(PrintSync.Services.Localization.Localizer.Instance.Get("Dest_WinShare")));
    }

    [Fact]
    public async Task DestinationHandlers_AreAvailableAndExecuteViaSeams()
    {
        var settings = new AppSettings { EmailMethod = "mapi" };
        var ctx = new ExportContext { PngBytes = [1, 2], Settings = settings };
        Assert.True(new EmailDestinationHandler().IsAvailable(settings, ctx));
        Assert.False(new EmailDestinationHandler().IsAvailable(settings, new ExportContext { PngBytes = [], Settings = settings }));

        bool invoked = false;
        var share = new WindowsShareDestinationHandler((bytes, title, ct) => { invoked = true; return Task.CompletedTask; });
        Assert.True(share.IsAvailable(settings, ctx));
        var res = await share.ExecuteAsync(ctx, CancellationToken.None);
        Assert.True(res.Success);
        Assert.True(invoked);
        Assert.True(res.OpensWindow);
    }

    [Fact]
    public void GreenshotIniImporter_ReadsMailKeys()
    {
        string ini = """
            [Core]
            MailApiTo=ana@exemplo.pt
            MailApiCC=bruno@exemplo.pt
            MailApiBCC=
            [Office]
            EmailSubjectPattern=${title}
            """;
        var current = new AppSettings();
        var preview = GreenshotImportPreview.Parse(ini, current);
        Assert.Equal("ana@exemplo.pt", preview.MailTo);
        Assert.Equal("bruno@exemplo.pt", preview.MailCc);
        Assert.Equal("{title}", preview.EmailSubjectPattern);
        var target = new AppSettings();
        preview.ApplyTo(target);
        Assert.Equal("ana@exemplo.pt", target.MailTo);
        Assert.Equal("{title}", target.EmailSubjectPattern);
    }

    [Fact]
    public void WindowsShare_CleanOldTempFiles_RemovesOnlyOldPngs()
    {
        string dir = Path.Combine(Path.GetTempPath(), "psync-share-clean-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string oldFile = Path.Combine(dir, "old.png");
            string newFile = Path.Combine(dir, "new.png");
            File.WriteAllBytes(oldFile, [1]);
            File.WriteAllBytes(newFile, [1]);
            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-3));
            WindowsShareService.CleanOldTempFiles(dir, maxAgeHours: 24);
            Assert.False(File.Exists(oldFile));
            Assert.True(File.Exists(newFile));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
