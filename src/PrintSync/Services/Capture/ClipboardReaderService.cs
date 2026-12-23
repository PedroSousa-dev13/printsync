using System.IO;
using System.Runtime.InteropServices;

namespace PrintSync.Services.Capture;

/// <summary>
/// Thread-safe-usage clipboard image reader (call on an STA thread). Prefers native "PNG" stream format
/// (preserves exact alpha and original pixels) and falls back to standard image format. Retries on clipboard lock.
/// </summary>
public static class ClipboardReaderService
{
    public static async Task<byte[]?> TryReadImagePngAsync(int maxAttempts = 6, int retryDelayMs = 40)
    {
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                // 1) Native PNG format first: exact lossless bytes with alpha channel.
                if (System.Windows.Clipboard.ContainsData("PNG") &&
                    System.Windows.Clipboard.GetData("PNG") is Stream stream)
                {
                    using var ms = new MemoryStream();
                    await stream.CopyToAsync(ms).ConfigureAwait(false);
                    byte[] bytes = ms.ToArray();
                    if (bytes.Length > 0) return bytes;
                }

                // 2) Bitmap/DIB fallback via WPF (converts to clean PNG without metadata).
                if (System.Windows.Clipboard.ContainsImage())
                {
                    System.Windows.Media.Imaging.BitmapSource? source = System.Windows.Clipboard.GetImage();
                    if (source is not null) return ScreenCapture.ToPng(source);
                }

                return null;
            }
            catch (Exception ex) when (ex is ExternalException or IOException)
            {
                if (attempt < maxAttempts - 1)
                    await Task.Delay(retryDelayMs).ConfigureAwait(false);
            }
        }
        return null;
    }
}
