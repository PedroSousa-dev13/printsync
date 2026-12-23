using System.Globalization;
using System.Text;

namespace PrintSync.Services;

/// <summary>
/// Builds CF_HTML clipboard payloads with byte-exact UTF-8 offsets (StartHTML, EndHTML,
/// StartFragment, EndFragment). Fixed-width D10 ASCII header fields guarantee offsets do not shift
/// when placeholder values are replaced.
/// </summary>
public static class ClipboardHtmlBuilder
{
    private const string HeaderTemplate =
        "Version:0.9\r\n" +
        "StartHTML:0000000000\r\n" +
        "EndHTML:0000000000\r\n" +
        "StartFragment:0000000000\r\n" +
        "EndFragment:0000000000\r\n";

    public const string StartMarker = "<!--StartFragment-->";
    public const string EndMarker = "<!--EndFragment-->";

    public static string BuildFragment(string htmlBody)
    {
        htmlBody ??= "";
        string body = StartMarker + htmlBody + EndMarker;

        int headerBytes = Encoding.UTF8.GetByteCount(HeaderTemplate);
        int bodyBytes = Encoding.UTF8.GetByteCount(body);
        int startHtml = headerBytes;
        int endHtml = headerBytes + bodyBytes;
        int startFragment = startHtml + Encoding.UTF8.GetByteCount(StartMarker);
        int endFragment = startFragment + Encoding.UTF8.GetByteCount(htmlBody);

        string header =
            "Version:0.9\r\n" +
            "StartHTML:" + startHtml.ToString("D10", CultureInfo.InvariantCulture) + "\r\n" +
            "EndHTML:" + endHtml.ToString("D10", CultureInfo.InvariantCulture) + "\r\n" +
            "StartFragment:" + startFragment.ToString("D10", CultureInfo.InvariantCulture) + "\r\n" +
            "EndFragment:" + endFragment.ToString("D10", CultureInfo.InvariantCulture) + "\r\n";

        return header + body;
    }

    public static byte[] BuildFragmentBytes(string htmlBody) =>
        Encoding.UTF8.GetBytes(BuildFragment(htmlBody));

    public static string BuildImageBody(byte[] pngBytes, string? altText = null)
    {
        string b64 = Convert.ToBase64String(pngBytes);
        string alt = string.IsNullOrWhiteSpace(altText)
            ? ""
            : $" alt=\"{System.Net.WebUtility.HtmlEncode(altText)}\"";
        return $"<html><body><img src=\"data:image/png;base64,{b64}\"{alt}/></body></html>";
    }

    public static string BuildImageFragment(byte[] pngBytes, string? altText = null) =>
        BuildFragment(BuildImageBody(pngBytes, altText));
}
