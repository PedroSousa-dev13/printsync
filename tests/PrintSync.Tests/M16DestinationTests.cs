using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using PrintSync.Services;
using PrintSync.Services.Destinations;
using PrintSync.Services.Export;
using PrintSync.Services.Integrations;
using PrintSync.Services.Integrations.Com;
using PrintSync.Services.Integrations.Office;

namespace PrintSync.Tests;

public class M16DestinationTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastBody { get; private set; }
        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return _respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static UploadRequest SampleRequest() =>
        new([1, 2, 3, 4], "shot.png", "image/png", "png", 100, 50);

    [Fact]
    public void DestinationRegistry_ModuleAndDestinationSwitches()
    {
        var settings = new AppSettings();
        Assert.True(DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.Office));
        Assert.True(DestinationRegistry.IsDestinationEnabled(settings, "office_word"));
        Assert.Contains("imgur", DestinationCatalog.BuildPickerOrder(settings));

        settings.DisabledDestinationModules = ["office"];
        Assert.False(DestinationRegistry.IsModuleEnabled(settings, DestinationRegistry.Office));
        Assert.False(DestinationRegistry.IsDestinationEnabled(settings, "office_word"));
        Assert.DoesNotContain("office_word", DestinationCatalog.BuildPickerOrder(settings));

        settings.DisabledDestinationModules = [];
        settings.ExcludedDestinations = ["office_onenote"];
        Assert.True(DestinationRegistry.IsDestinationEnabled(settings, "office_outlook"));
        Assert.False(DestinationRegistry.IsDestinationEnabled(settings, "office_onenote"));

        Assert.Equal(["copy_image"], DestinationRegistry.FilterAvailableIds(settings, ["copy_image", "office_onenote"]));
    }

    [Fact]
    public async Task ImgurClient_UploadAnonymous_ParsesLinksAndDeleteHash()
    {
        var fake = new FakeHandler(_ => Json(HttpStatusCode.OK,
            """{"data":{"id":"abc123","link":"https://i.imgur.com/abc123.png","deletehash":"delhash42"},"success":true,"status":200}"""));
        var client = new ImgurClient(fake);
        var config = new ImgurConfig("MY-CLIENT-ID");
        ImgurUploadResult result = await client.UploadAsync(SampleRequest(), config, usePageLink: false, title: "T", name: "shot.png");

        Assert.Equal("https://i.imgur.com/abc123.png", result.Url);
        Assert.Equal("https://i.imgur.com/abc123.png", result.DirectUrl);
        Assert.Equal("abc123", result.Id);
        Assert.Equal("delhash42", result.DeleteHash);
        Assert.Equal("Client-ID MY-CLIENT-ID", fake.LastRequest!.Headers.GetValues("Authorization").Single());
        Assert.Contains("name=image", fake.LastBody);
        Assert.Contains("name=title", fake.LastBody);
        Assert.Contains("name=name", fake.LastBody);

        ImgurUploadResult page = await client.UploadAsync(SampleRequest(), config, usePageLink: true);
        Assert.Equal("https://imgur.com/abc123", page.Url);
        Assert.Equal("https://i.imgur.com/abc123.png", page.DirectUrl);
    }

    [Fact]
    public async Task ImgurClient_OAuthBearer_AndErrorMessage()
    {
        var fake = new FakeHandler(_ => Json(HttpStatusCode.Forbidden,
            """{"data":{"error":"Invalid client id"},"success":false,"status":403}"""));
        var client = new ImgurClient(fake);
        var config = new ImgurConfig("", "MY-TOKEN", AnonymousAccess: false);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.UploadAsync(SampleRequest(), config));
        Assert.Contains("Invalid client id", ex.Message);
        Assert.Equal("Bearer MY-TOKEN", fake.LastRequest!.Headers.GetValues("Authorization").Single());
        Assert.DoesNotContain("MY-TOKEN", ex.Message);
    }

    [Fact]
    public async Task ImgurClient_Delete_Accepts404()
    {
        var fake = new FakeHandler(_ => Json(HttpStatusCode.NotFound, """{"success":false,"status":404}"""));
        var client = new ImgurClient(fake);
        Assert.True(await client.DeleteAsync("del+hash", new ImgurConfig("CID")));
        Assert.Equal(HttpMethod.Delete, fake.LastRequest!.Method);
        Assert.EndsWith("/image/del%2Bhash", fake.LastRequest.RequestUri!.ToString());
    }

    [Fact]
    public void UploadHistory_TrimAndClear_IndependentOfCaptureRetention()
    {
        string dir = Path.Combine(Path.GetTempPath(), "psync-m16-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HistoryStore(10, dir);
            for (int i = 0; i < 5; i++)
                store.AddUpload(new UploadRecord { Provider = "Imgur", Url = $"https://i.imgur.com/{i}.png", DeleteToken = $"h{i}" });
            Assert.Equal(5, store.GetRecentUploads(20).Count);
            store.TrimUploads(2);
            Assert.Equal(2, store.GetRecentUploads(20).Count);
            long id = store.GetRecentUploads(20)[0].Id;
            store.DeleteUpload(id);
            Assert.Single(store.GetRecentUploads(20));
            store.ClearUploads();
            Assert.Empty(store.GetRecentUploads(20));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Office_PureHelpers_LayoutGeometryAndSlideConstants()
    {
        Assert.Equal(36, OfficeExportService.ResolveSlideLayout("ppLayoutPictureWithCaption"));
        Assert.Equal(12, OfficeExportService.ResolveSlideLayout("unknown-layout"));
        Assert.Equal(0, OfficeExportService.ChooseTargetIndex("active", 3));
        Assert.Equal(-1, OfficeExportService.ChooseTargetIndex("active", 0));
        Assert.Equal(-1, OfficeExportService.ChooseTargetIndex("new", 3));

        FitRect fit = OfficeExportService.ComputeFitRect(200, 100, 10, 20, 400, 400);
        Assert.Equal(10, fit.Left);
        Assert.Equal(120, fit.Top);
        Assert.Equal(400, fit.Width);
        Assert.Equal(200, fit.Height);
    }

    [Theory]
    [InlineData("http://schemas.microsoft.com/office/onenote/2013/onenote")]
    [InlineData("http://schemas.microsoft.com/office/onenote/2010/onenote")]
    public void OneNoteXml_DynamicNamespaceEscapingAndRecycleBin(string nsUri)
    {
        string xml = $"""
            <one:Notebooks xmlns:one="{nsUri}">
              <one:Notebook ID="nb1" name="Work">
                <one:Section ID="sec1" name="Notes">
                  <one:Page ID="p1" name="Good"/>
                  <one:Page ID="p2" name="Deleted" isInRecycleBin="true"/>
                </one:Section>
                <one:Section ID="sec2" name="Trash" isInRecycleBin="true"/>
              </one:Notebook>
              <one:Notebook ID="nb2" name="Recycle" isInRecycleBin="true"/>
            </one:Notebooks>
            """;
        OneNoteHierarchy h = OfficeExportService.ParseHierarchy(xml);
        Assert.Equal(nsUri, h.Namespace.NamespaceName);
        Assert.Single(h.Notebooks);
        Assert.Single(h.Notebooks[0].Children);
        Assert.Single(h.Notebooks[0].Children[0].Children);

        string pageXml = OfficeExportService.BuildNewPageWithImageXml(h.Namespace, "sec1", "Ação <script>&]]>", [1, 2, 3], 300, 150);
        XDocument parsed = XDocument.Parse(pageXml);
        Assert.All(parsed.Descendants(), e => Assert.Equal(nsUri, e.Name.NamespaceName));
        Assert.Equal("Ação <script>&]]>", parsed.Descendants(h.Namespace + "T").First().Value);
        Assert.Equal("AQID", parsed.Descendants(h.Namespace + "Data").Single().Value);
        Assert.Contains("isSetByUser=\"true\"", pageXml);
    }

    [Fact]
    public async Task StaRunner_RunsOnStaAndPropagatesExceptions()
    {
        ApartmentState state = await StaRunner.RunAsync(() => Thread.CurrentThread.GetApartmentState());
        Assert.Equal(ApartmentState.STA, state);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StaRunner.RunAsync(() => throw new InvalidOperationException("boom")));
        Assert.Equal(100, StaRunner.RetryDelayMs(1));
        Assert.Equal(-1, StaRunner.RetryDelayMs(50));
        Assert.False(ComAppFactory.IsProgIdAvailable("NoSuch.Office.App.ProgId"));
    }
}
