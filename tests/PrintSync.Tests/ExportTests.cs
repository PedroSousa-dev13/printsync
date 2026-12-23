using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using PrintSync.Services;
using PrintSync.Services.Export;
using SkiaSharp;

namespace PrintSync.Tests;

public class ImageEncoderTests
{
    private static byte[] MakePng(int w, int h)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Red, 0, 0, w / 2, h);
        }
        return ScreenCapture.ToPng(bmp);
    }

    [Fact]
    public void Png_PassesThroughUnchanged()
    {
        byte[] png = MakePng(24, 16);
        Assert.Same(png, ImageEncoder.Encode(png, ExportFormat.Png));
    }

    [Fact]
    public void Jpeg_EncodesDecodableImageAtCorrectSize()
    {
        byte[] jpeg = ImageEncoder.Encode(MakePng(64, 32), ExportFormat.Jpeg);

        Assert.True(jpeg.Length > 100);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);
        using var ms = new MemoryStream(jpeg);
        using var decoded = new Bitmap(ms);
        Assert.Equal(64, decoded.Width);
        Assert.Equal(32, decoded.Height);
    }

    [Fact]
    public void Webp_EncodesDecodableImageAtCorrectSize()
    {
        byte[] webp = ImageEncoder.Encode(MakePng(64, 32), ExportFormat.Webp);

        Assert.True(webp.Length > 20);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(webp, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(webp, 8, 4));
        using SKBitmap decoded = SKBitmap.Decode(webp);
        Assert.NotNull(decoded);
        Assert.Equal(64, decoded!.Width);
        Assert.Equal(32, decoded.Height);
    }

    [Theory]
    [InlineData("png", ExportFormat.Png, "png", "image/png")]
    [InlineData("jpg", ExportFormat.Jpeg, "jpg", "image/jpeg")]
    [InlineData("jpeg", ExportFormat.Jpeg, "jpg", "image/jpeg")]
    [InlineData("webp", ExportFormat.Webp, "webp", "image/webp")]
    [InlineData("bogus", ExportFormat.Png, "png", "image/png")]
    public void FormatHelpers_MapConsistently(string raw, ExportFormat expected, string ext, string mime)
    {
        ExportFormat parsed = ImageEncoder.Parse(raw);
        Assert.Equal(expected, parsed);
        Assert.Equal(ext, ImageEncoder.Extension(parsed));
        Assert.Equal(mime, ImageEncoder.MimeType(parsed));
    }
}

public class SecretProtectorTests
{
    [Fact]
    public void Protect_RoundTripsWithoutStoringPlaintext()
    {
        const string secret = "super-secret-token-123";
        string protectedValue = SecretProtector.Protect(secret);

        Assert.NotEmpty(protectedValue);
        Assert.DoesNotContain(secret, protectedValue);
        Assert.NotEqual(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), protectedValue);
        Assert.Equal(secret, SecretProtector.TryUnprotect(protectedValue));
    }

    [Fact]
    public void TryUnprotect_HandlesEmptyAndGarbageInput()
    {
        Assert.Equal("", SecretProtector.Protect(""));
        Assert.Equal("", SecretProtector.TryUnprotect(null));
        Assert.Equal("", SecretProtector.TryUnprotect(""));
        Assert.Equal("", SecretProtector.TryUnprotect("not-base64"));
        Assert.Equal("", SecretProtector.TryUnprotect(Convert.ToBase64String([1, 2, 3, 4])));
    }
}

public class UploadServiceTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, byte[]?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public byte[]? LastBody { get; private set; }
        public string? LastContentType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastContentType = request.Content?.Headers.ContentType?.ToString();
            LastBody = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            return respond(request, LastBody);
        }
    }

    private static UploadRequest SampleRequest(string format = "png", string mime = "image/png") =>
        new([1, 2, 3, 4, 5], "PrintSync_test.png", mime, format, 64, 32);

    [Fact]
    public async Task HttpUpload_SendsMultipartWithAuthAndReadsReturnedUrl()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("{\"url\":\"https://cdn.example.com/a.png\"}", Encoding.UTF8, "application/json")
        });
        using var service = new UploadService(handler);

        UploadResult result = await service.UploadHttpAsync(new HttpUploadConfig
        {
            Url = "https://upload.example.com/api",
            FieldName = "image",
            BearerToken = "tok-123"
        }, SampleRequest());

        Assert.Equal("https://cdn.example.com/a.png", result.Url);
        Assert.Equal("HTTP", result.ProviderName);
        Assert.Equal(201, result.StatusCode);
        Assert.Equal(HttpMethod.Post, handler.LastRequest!.Method);
        Assert.Equal("Bearer", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.Equal("tok-123", handler.LastRequest.Headers.Authorization.Parameter);
        Assert.StartsWith("multipart/form-data", handler.LastContentType);
        string body = Encoding.Latin1.GetString(handler.LastBody!);
        Assert.Contains("name=image", body);
        Assert.Contains("filename=PrintSync_test.png", body);
        Assert.Contains("Content-Type: image/png", body);
    }

    [Fact]
    public async Task WebhookUpload_SendsJsonDataUriAndReadsLocationHeader()
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.Location = new Uri("https://hooks.example.com/result/42");
            return response;
        });
        using var service = new UploadService(handler);

        UploadResult result = await service.UploadWebhookAsync(new WebhookUploadConfig
        {
            Url = "https://hooks.example.com/capture",
            BearerToken = "hook-token"
        }, SampleRequest("webp", "image/webp"));

        Assert.Equal("https://hooks.example.com/result/42", result.Url);
        Assert.Equal("Webhook", result.ProviderName);
        Assert.Equal("application/json", handler.LastRequest!.Content!.Headers.ContentType!.MediaType);
        Assert.Equal("hook-token", handler.LastRequest.Headers.Authorization!.Parameter);
        using JsonDocument doc = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("PrintSync_test.png", doc.RootElement.GetProperty("filename").GetString());
        Assert.Equal("webp", doc.RootElement.GetProperty("format").GetString());
        Assert.Equal(64, doc.RootElement.GetProperty("width").GetInt32());
        Assert.Equal("data:image/webp;base64," + Convert.ToBase64String([1, 2, 3, 4, 5]),
            doc.RootElement.GetProperty("image").GetString());
    }

    [Fact]
    public async Task S3Upload_SignsPutRequestAndBuildsPublicUrl()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK));
        using var service = new UploadService(handler);

        UploadResult result = await service.UploadS3Async(new S3UploadConfig
        {
            Endpoint = "https://s3.example.com/",
            Region = "eu-west-1",
            Bucket = "mybucket",
            AccessKey = "AKIDEXAMPLE",
            SecretKey = "secret-key",
            KeyPrefix = "captures/2026",
            PublicBaseUrl = "https://cdn.example.com"
        }, SampleRequest());

        Assert.Equal("S3", result.ProviderName);
        Assert.Equal("https://cdn.example.com/captures/2026/PrintSync_test.png", result.Url);
        Assert.Equal(HttpMethod.Put, handler.LastRequest!.Method);
        Assert.Equal("https://s3.example.com/mybucket/captures/2026/PrintSync_test.png", handler.LastRequest.RequestUri!.ToString());
        Assert.Equal([1, 2, 3, 4, 5], handler.LastBody);
        Assert.Equal("image/png", handler.LastContentType);

        string auth = handler.LastRequest.Headers.GetValues("Authorization").Single();
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/", auth);
        Assert.Contains("/eu-west-1/s3/aws4_request", auth);
        Assert.Contains("SignedHeaders=host;x-amz-content-sha256;x-amz-date", auth);
        Assert.Contains("Signature=", auth);
        Assert.True(handler.LastRequest.Headers.Contains("x-amz-date"));
        Assert.True(handler.LastRequest.Headers.Contains("x-amz-content-sha256"));
    }

    [Fact]
    public async Task Upload_FailureIncludesStatusAndBodySnippet()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("invalid token")
        });
        using var service = new UploadService(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UploadHttpAsync(new HttpUploadConfig { Url = "https://upload.example.com/api" }, SampleRequest()));

        Assert.Contains("401", ex.Message);
        Assert.Contains("invalid token", ex.Message);
    }

    [Fact]
    public async Task Upload_RequiresHttpUrl()
    {
        using var service = new UploadService(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UploadHttpAsync(new HttpUploadConfig { Url = "ftp://bad" }, SampleRequest()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UploadHttpAsync(new HttpUploadConfig(), SampleRequest()));
    }

    [Fact]
    public async Task UploadAsync_SelectsConfiguredProviderAndUsesProtectedToken()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"url\":\"https://cdn.example.com/x.png\"}")
        });
        using var service = new UploadService(handler);
        var settings = new AppSettings
        {
            UploadType = AppSettings.UploadHttp,
            HttpUploadUrl = "https://upload.example.com/api",
            HttpTokenProtected = SecretProtector.Protect("my-token")
        };

        Assert.True(UploadService.IsConfigured(settings));
        UploadResult result = await service.UploadAsync(settings, SampleRequest());

        Assert.Equal("https://cdn.example.com/x.png", result.Url);
        Assert.Equal("my-token", handler.LastRequest!.Headers.Authorization!.Parameter);
    }

    [Fact]
    public void IsConfigured_ReflectsActiveProvider()
    {
        Assert.False(UploadService.IsConfigured(new AppSettings()));
        Assert.True(UploadService.IsConfigured(new AppSettings { UploadType = AppSettings.UploadHttp, HttpUploadUrl = "https://x" }));
        Assert.False(UploadService.IsConfigured(new AppSettings { UploadType = AppSettings.UploadWebhook, HttpUploadUrl = "https://x" }));
        Assert.True(UploadService.IsConfigured(new AppSettings { UploadType = AppSettings.UploadWebhook, WebhookUrl = "https://h" }));
        Assert.False(UploadService.IsConfigured(new AppSettings { UploadType = AppSettings.UploadS3, S3Bucket = "b", S3AccessKey = "a" }));
        Assert.True(UploadService.IsConfigured(new AppSettings
        {
            UploadType = AppSettings.UploadS3,
            S3Endpoint = "https://s3.example.com",
            S3Bucket = "b",
            S3AccessKey = "a",
            S3SecretKeyProtected = SecretProtector.Protect("s")
        }));
    }
}
