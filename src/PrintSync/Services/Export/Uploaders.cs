using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Export;

public sealed record UploadRequest(
    byte[] Data,
    string FileName,
    string MimeType,
    string Format,
    int Width,
    int Height);

public sealed record UploadResult(string Url, string ProviderName, int StatusCode);

public sealed class HttpUploadConfig
{
    public string Url { get; init; } = "";
    public string FieldName { get; init; } = "file";
    public string BearerToken { get; init; } = "";
}

public sealed class WebhookUploadConfig
{
    public string Url { get; init; } = "";
    public string BearerToken { get; init; } = "";
}

public sealed class S3UploadConfig
{
    public string Endpoint { get; init; } = "https://s3.amazonaws.com";
    public string Region { get; init; } = "us-east-1";
    public string Bucket { get; init; } = "";
    public string AccessKey { get; init; } = "";
    public string SecretKey { get; init; } = "";
    public string KeyPrefix { get; init; } = "";
    public string PublicBaseUrl { get; init; } = "";
}

/// <summary>
/// Uploads captures to a generic multipart HTTP endpoint, a JSON webhook, or an S3-compatible
/// bucket (AWS Signature Version 4). Uses a single reusable <see cref="HttpClient"/>.
/// </summary>
public sealed class UploadService : IDisposable
{
    private readonly HttpClient _http;

    public UploadService(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(2);
    }

    public async Task<UploadResult> UploadAsync(AppSettings settings, UploadRequest request, CancellationToken cancellationToken = default)
    {
        return AppSettings.NormalizeUploadType(settings.UploadType) switch
        {
            AppSettings.UploadWebhook => await UploadWebhookAsync(new WebhookUploadConfig
            {
                Url = settings.WebhookUrl,
                BearerToken = SecretProtector.TryUnprotect(settings.WebhookTokenProtected)
            }, request, cancellationToken),
            AppSettings.UploadS3 => await UploadS3Async(new S3UploadConfig
            {
                Endpoint = settings.S3Endpoint,
                Region = settings.S3Region,
                Bucket = settings.S3Bucket,
                AccessKey = settings.S3AccessKey,
                SecretKey = SecretProtector.TryUnprotect(settings.S3SecretKeyProtected),
                KeyPrefix = settings.S3KeyPrefix,
                PublicBaseUrl = settings.S3PublicBaseUrl
            }, request, cancellationToken),
            _ => await UploadHttpAsync(new HttpUploadConfig
            {
                Url = settings.HttpUploadUrl,
                FieldName = string.IsNullOrWhiteSpace(settings.HttpFieldName) ? "file" : settings.HttpFieldName,
                BearerToken = SecretProtector.TryUnprotect(settings.HttpTokenProtected)
            }, request, cancellationToken)
        };
    }

    public static bool IsConfigured(AppSettings settings)
    {
        return AppSettings.NormalizeUploadType(settings.UploadType) switch
        {
            AppSettings.UploadWebhook => !string.IsNullOrWhiteSpace(settings.WebhookUrl),
            AppSettings.UploadS3 => !string.IsNullOrWhiteSpace(settings.S3Endpoint)
                && !string.IsNullOrWhiteSpace(settings.S3Bucket)
                && !string.IsNullOrWhiteSpace(settings.S3AccessKey)
                && !string.IsNullOrWhiteSpace(SecretProtector.TryUnprotect(settings.S3SecretKeyProtected)),
            _ => !string.IsNullOrWhiteSpace(settings.HttpUploadUrl)
        };
    }

    public async Task<UploadResult> UploadHttpAsync(HttpUploadConfig config, UploadRequest request, CancellationToken cancellationToken = default)
    {
        Uri uri = RequireUri(config.Url,
            Localizer.Instance.Get("Upload_LabelHttp"),
            Localizer.Instance.Get("Upload_Error_HttpUrlMissing"));
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(request.Data);
        file.Headers.ContentType = new MediaTypeHeaderValue(request.MimeType);
        form.Add(file, string.IsNullOrWhiteSpace(config.FieldName) ? "file" : config.FieldName, request.FileName);

        using var message = new HttpRequestMessage(HttpMethod.Post, uri) { Content = form };
        if (!string.IsNullOrEmpty(config.BearerToken))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.BearerToken);

        using HttpResponseMessage response = await _http.SendAsync(message, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response, body, Localizer.Instance.Get("Upload_LabelHttp"));
        string url = TryParseUrl(body) ?? response.Headers.Location?.ToString() ?? "";
        return new UploadResult(url, "HTTP", (int)response.StatusCode);
    }

    public async Task<UploadResult> UploadWebhookAsync(WebhookUploadConfig config, UploadRequest request, CancellationToken cancellationToken = default)
    {
        Uri uri = RequireUri(config.Url,
            Localizer.Instance.Get("Upload_LabelWebhook"),
            Localizer.Instance.Get("Upload_Error_WebhookUrlMissing"));
        string dataUri = $"data:{request.MimeType};base64,{Convert.ToBase64String(request.Data)}";
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            filename = request.FileName,
            format = request.Format,
            width = request.Width,
            height = request.Height,
            image = dataUri
        });
        using var message = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(json)
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        if (!string.IsNullOrEmpty(config.BearerToken))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.BearerToken);

        using HttpResponseMessage response = await _http.SendAsync(message, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response, body, Localizer.Instance.Get("Upload_LabelWebhook"));
        string url = TryParseUrl(body) ?? response.Headers.Location?.ToString() ?? "";
        return new UploadResult(url, "Webhook", (int)response.StatusCode);
    }

    public async Task<UploadResult> UploadS3Async(S3UploadConfig config, UploadRequest request, CancellationToken cancellationToken = default)
    {
        Uri endpoint = RequireUri(config.Endpoint,
            Localizer.Instance.Get("Upload_LabelS3"),
            Localizer.Instance.Get("Upload_Error_S3EndpointMissing"));
        string region = string.IsNullOrWhiteSpace(config.Region) ? "us-east-1" : config.Region.Trim();
        string bucket = config.Bucket.Trim().Trim('/');
        if (bucket.Length == 0) throw new InvalidOperationException(Localizer.Instance.Get("Upload_Error_S3BucketMissing"));
        if (string.IsNullOrWhiteSpace(config.AccessKey) || string.IsNullOrWhiteSpace(config.SecretKey))
            throw new InvalidOperationException(Localizer.Instance.Get("Upload_Error_S3CredentialsMissing"));

        string key = CombineKey(config.KeyPrefix, request.FileName);
        string encodedKey = string.Join("/", key.Split('/').Select(Uri.EscapeDataString));
        string encodedBucket = Uri.EscapeDataString(bucket);

        // Path-style URL works with AWS S3 and S3-compatible services (MinIO, R2, Wasabi, ...).
        string endpointBase = endpoint.ToString().TrimEnd('/');
        var uri = new Uri($"{endpointBase}/{encodedBucket}/{encodedKey}");

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        string dateStamp = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string payloadHash = Hex(SHA256.HashData(request.Data));
        string canonicalUri = uri.AbsolutePath;

        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = uri.Authority,
            ["x-amz-content-sha256"] = payloadHash,
            ["x-amz-date"] = amzDate
        };
        string signedHeaders = string.Join(";", headers.Keys);
        var canonicalHeaders = new StringBuilder();
        foreach (var pair in headers) canonicalHeaders.Append(pair.Key).Append(':').Append(pair.Value).Append('\n');

        string canonicalRequest =
            "PUT\n" + canonicalUri + "\n\n" + canonicalHeaders + signedHeaders + "\n" + payloadHash;
        string scope = $"{dateStamp}/{region}/s3/aws4_request";
        string stringToSign =
            "AWS4-HMAC-SHA256\n" + amzDate + "\n" + scope + "\n" + Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest)));

        byte[] signingKey = GetSignatureKey(config.SecretKey, dateStamp, region, "s3");
        string signature = Hex(HmacSha256(signingKey, stringToSign));
        string authorization =
            $"AWS4-HMAC-SHA256 Credential={config.AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}";

        using var message = new HttpRequestMessage(HttpMethod.Put, uri)
        {
            Content = new ByteArrayContent(request.Data)
        };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue(request.MimeType);
        message.Headers.TryAddWithoutValidation("Authorization", authorization);
        message.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        message.Headers.TryAddWithoutValidation("x-amz-date", amzDate);

        using HttpResponseMessage response = await _http.SendAsync(message, cancellationToken);
        string body = await response.Content.ReadAsStringAsync(cancellationToken);
        EnsureSuccess(response, body, Localizer.Instance.Get("Upload_LabelS3"));

        string publicBase = config.PublicBaseUrl.Trim().TrimEnd('/');
        string url = publicBase.Length > 0
            ? $"{publicBase}/{encodedKey}"
            : $"{endpointBase}/{encodedBucket}/{encodedKey}";
        return new UploadResult(url, "S3", (int)response.StatusCode);
    }

    public void Dispose() => _http.Dispose();

    private static Uri RequireUri(string? raw, string label, string missingMessage)
    {
        if (string.IsNullOrWhiteSpace(raw)) throw new InvalidOperationException(missingMessage);
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException(Localizer.Instance.Format("Error_UrlMustBeHttp", label));
        return uri;
    }

    private static string CombineKey(string? prefix, string fileName)
    {
        string cleanName = fileName.Trim().TrimStart('/');
        string cleanPrefix = (prefix ?? "").Trim().Trim('/');
        string key = cleanPrefix.Length == 0 ? cleanName : $"{cleanPrefix}/{cleanName}";
        if (key.Length == 0) throw new InvalidOperationException(Localizer.Instance.Get("Upload_Error_FileNameEmpty"));
        return key;
    }

    private static void EnsureSuccess(HttpResponseMessage response, string body, string label)
    {
        if (response.IsSuccessStatusCode) return;
        string snippet = body.Length > 300 ? body[..300] + "…" : body;
        string suffix = string.IsNullOrWhiteSpace(snippet) ? "" : $" · {snippet}";
        throw new InvalidOperationException(Localizer.Instance.Format(
            "Upload_Error_Failed", label, (int)response.StatusCode, response.ReasonPhrase ?? "", suffix));
    }

    private static string? TryParseUrl(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (string name in new[] { "url", "location", "link", "href" })
            {
                if (doc.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String)
                {
                    string? text = value.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
        }
        catch (JsonException)
        {
            // Some endpoints return plain text (for example the URL itself).
            string trimmed = body.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                return trimmed;
        }
        return null;
    }

    private static byte[] GetSignatureKey(string secret, string dateStamp, string region, string service)
    {
        byte[] kDate = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secret), dateStamp);
        byte[] kRegion = HmacSha256(kDate, region);
        byte[] kService = HmacSha256(kRegion, service);
        return HmacSha256(kService, "aws4_request");
    }

    private static byte[] HmacSha256(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}
