using System.Drawing;
using System.IO;
using PrintSync.Services;

namespace PrintSync.Services.Ocr;

/// <summary>Pure geometry/cropping helpers for region-based OCR text copy.</summary>
public static class TextAreaSelection
{
    public const int MinSelectionPixels = 3;

    /// <summary>
    /// Maps a drag rectangle in display (DIP) coordinates to a clamped image-pixel rectangle.
    /// Returns null when the selection is empty or smaller than <see cref="MinSelectionPixels"/>.
    /// </summary>
    public static Rectangle? FromDisplayRect(
        double x1, double y1, double x2, double y2,
        double displayWidth, double displayHeight,
        int imageWidth, int imageHeight)
    {
        if (displayWidth <= 0 || displayHeight <= 0 || imageWidth <= 0 || imageHeight <= 0) return null;

        double left = Math.Min(x1, x2) * imageWidth / displayWidth;
        double right = Math.Max(x1, x2) * imageWidth / displayWidth;
        double top = Math.Min(y1, y2) * imageHeight / displayHeight;
        double bottom = Math.Max(y1, y2) * imageHeight / displayHeight;

        int x = (int)Math.Floor(Math.Clamp(left, 0, imageWidth));
        int y = (int)Math.Floor(Math.Clamp(top, 0, imageHeight));
        int r = (int)Math.Ceiling(Math.Clamp(right, 0, imageWidth));
        int b = (int)Math.Ceiling(Math.Clamp(bottom, 0, imageHeight));
        int w = r - x;
        int h = b - y;
        if (w < MinSelectionPixels || h < MinSelectionPixels) return null;
        return new Rectangle(x, y, w, h);
    }

    /// <summary>Crops a pixel rectangle from PNG bytes and re-encodes it as a sanitized PNG.</summary>
    public static byte[] CropPng(byte[] png, Rectangle rect)
    {
        ArgumentNullException.ThrowIfNull(png);
        using var ms = new MemoryStream(png, writable: false);
        using var source = new Bitmap(ms);
        int x = Math.Clamp(rect.X, 0, Math.Max(0, source.Width - 1));
        int y = Math.Clamp(rect.Y, 0, Math.Max(0, source.Height - 1));
        int w = Math.Clamp(rect.Width, 1, source.Width - x);
        int h = Math.Clamp(rect.Height, 1, source.Height - y);
        using Bitmap crop = source.Clone(new Rectangle(x, y, w, h), source.PixelFormat);
        return ScreenCapture.ToPng(crop);
    }

    /// <summary>Crops the selected area and runs OCR on it, returning both the crop and the OCR result.</summary>
    public static async Task<(byte[] CroppedPng, OcrResult Result)> CropAndRecognizeAreaAsync(
        OcrService ocr, byte[] png, Rectangle rect, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ocr);
        byte[] cropped = CropPng(png, rect);
        OcrResult result = await ocr.RecognizeAsync(cropped, cancellationToken).ConfigureAwait(false);
        return (cropped, result);
    }

    /// <summary>Crops the selected area and runs OCR on it.</summary>
    public static async Task<OcrResult> RecognizeAreaAsync(
        OcrService ocr, byte[] png, Rectangle rect, CancellationToken cancellationToken = default) =>
        (await CropAndRecognizeAreaAsync(ocr, png, rect, cancellationToken).ConfigureAwait(false)).Result;

    /// <summary>OCR blocks that can be highlighted and picked interactively (valid text and bounds).</summary>
    public static List<OcrBlock> SelectableBlocks(OcrResult? result) =>
        result?.Blocks?
            .Where(b => b is not null && !string.IsNullOrWhiteSpace(b.Text) && b.Width > 0 && b.Height > 0)
            .ToList() ?? [];

    /// <summary>
    /// Full recognised text for the selected area, rebuilt from blocks so word-level OCR fragments
    /// are joined into visual lines; falls back to the provider text when there are no blocks.
    /// </summary>
    public static string ResolveAreaText(OcrResult? result)
    {
        if (result is null) return "";
        List<OcrBlock> withBounds = SelectableBlocks(result);
        if (withBounds.Count > 0)
        {
            string fromBlocks = TextModeSelector.BuildText(withBounds).Trim();
            if (fromBlocks.Length > 0) return fromBlocks;
        }
        return result.Text?.Trim() ?? "";
    }

    /// <summary>
    /// Default flow keeps the chosen area visible with selectable OCR lines; auto-copy (or an OCR result
    /// without selectable blocks) copies the whole recognised text immediately.
    /// </summary>
    public static bool ShouldShowRegionPicker(bool autoCopy, OcrResult? result) =>
        !autoCopy && SelectableBlocks(result).Count > 0;
}
