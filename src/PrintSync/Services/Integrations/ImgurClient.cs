using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using PrintSync.Services.Export;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Integrations;

public sealed record ImgurConfig(
    string ClientId,
    string AccessToken = "",
    bool AnonymousAccess = true,
    string ApiBaseUrl = "https://api.imgur.com/3");

public sealed record ImgurUploadResult(
    string Url,
    string DirectUrl,
    string Id,
    string DeleteHash);

/// <summary>
/// Imgur API v3 upload/delete using the user's own Client-ID or OAuth token (never Greenshot's).
/// Uses multipart/form-data for the image (no 33% base64 expansion).
/// </summary>
public sealed class ImgurClient
{
    private readonly HttpClient _http;

    public ImgurClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromMinutes(2);
    }

    public static bool IsConfigured(AppSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.ImgurClientId)
        || !string.IsNullOrWhiteSpace(SecretProtector.TryUnprotect(settings.ImgurAccessTokenProtected));

    public static ImgurConfig ConfigFrom(AppSettings settings) => new(
        settings.ImgurClientId.Trim(),
        SecretProtector.TryUnprotect(settings.ImgurAccessTokenProtected),
        settings.ImgurAnonymousAccess,
        string.IsNullOrWhiteSpace(settings.ImgurApiBaseUrl) ? "https://api.imgur.com/3" : settings.ImgurApiBaseUrl.Trim().TrimEnd('/'));

    public async Task<ImgurUploadResult> UploadAsync(UploadRequest request, ImgurConfig config,
        bool usePageLink = false, string? title = null, string? name = null, CancellationToken ct = default)
    {
        Uri uri = RequireUri(config.ApiBaseUrl + "/image", Localizer.Instance.Get("Imgur_LabelApiUrl"));
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(request.Data);
        file.Headers.ContentType = new MediaTypeHeaderValue(request.MimeType);
        form.Add(file, "image", request.FileName);
        if (!string.IsNullOrWhiteSpace(title)) form.Add(new StringContent(title), "title");
        if (!string.IsNullOrWhiteSpace(name)) form.Add(new StringContent(name), "name");

        using var message = new HttpRequestMessage(HttpMethod.Post, uri) { Content = form };
        AddAuthorization(message, config);

        using HttpResponseMessage response = await _http.SendAsync(message, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        using JsonDocument doc = ParseJson(body);
        JsonElement root = doc.RootElement;
        if (!response.IsSuccessStatusCode || !GetBool(root, "success"))
            throw new InvalidOperationException(Localizer.Instance.Format(
                "Imgur_Error_UploadFailed", (int)response.StatusCode, ExtractError(root, body)));

        JsonElement data = GetObject(root, "data");
        string direct = GetString(data, "link") ?? "";
        string id = GetString(data, "id") ?? "";
        string deleteHash = GetString(data, "deletehash") ?? "";
        if (string.IsNullOrWhiteSpace(direct)) throw new InvalidOperationException(Localizer.Instance.Get("Imgur_Error_NoLink"));
        string page = !string.IsNullOrWhiteSpace(id) ? $"https://imgur.com/{Uri.EscapeDataString(id)}" : direct;
        return new ImgurUploadResult(usePageLink ? page : direct, direct, id, deleteHash);
    }

    /// <summary>Deletes an image by deletehash; HTTP 404 is treated as already deleted.</summary>
    public async Task<bool> DeleteAsync(string deleteHashOrId, ImgurConfig config, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(deleteHashOrId)) return true;
        Uri uri = RequireUri(config.ApiBaseUrl + "/image/" + Uri.EscapeDataString(deleteHashOrId.Trim()),
            Localizer.Instance.Get("Imgur_LabelApiUrl"));
        using var message = new HttpRequestMessage(HttpMethod.Delete, uri);
        AddAuthorization(message, config);
        using HttpResponseMessage response = await _http.SendAsync(message, ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return true;
        if (!response.IsSuccessStatusCode)
        {
            string error = "";
            try { using JsonDocument d = ParseJson(body); error = ExtractError(d.RootElement, body); }
            catch { error = body.Length > 200 ? body[..200] : body; }
            throw new InvalidOperationException(Localizer.Instance.Format(
                "Imgur_Error_DeleteFailed", (int)response.StatusCode, error));
        }
        return true;
    }

    private static void AddAuthorization(HttpRequestMessage message, ImgurConfig config)
    {
        if (!config.AnonymousAccess && !string.IsNullOrWhiteSpace(config.AccessToken))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.AccessToken.Trim());
        else if (!string.IsNullOrWhiteSpace(config.ClientId))
            message.Headers.TryAddWithoutValidation("Authorization", "Client-ID " + config.ClientId.Trim());
        else
            throw new InvalidOperationException(Localizer.Instance.Get("Imgur_Error_NotConfigured"));
    }

    private static JsonDocument ParseJson(string body)
    {
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException(Localizer.Instance.Get("Imgur_Error_InvalidResponse")); }
    }

    private static JsonElement GetObject(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
            ? value : default;

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool GetBool(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.True;

    private static string ExtractError(JsonElement doc, string fallback)
    {
        JsonElement data = GetObject(doc, "data");
        string? message = GetString(data, "error");
        if (!string.IsNullOrWhiteSpace(message)) return message;
        return fallback.Length > 200 ? fallback[..200] : fallback;
    }

    private static Uri RequireUri(string raw, string label)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException(Localizer.Instance.Format("Error_UrlMustBeHttp", label));
        return uri;
    }
}
