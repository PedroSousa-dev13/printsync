using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Editor;

public enum ImageEffectKind
{
    Border,
    DropShadow,
    TornEdges
}

/// <summary>Values shared by the preview and the final undoable effect.</summary>
public sealed record ImageEffectOptions
{
    public ImageEffectKind Kind { get; init; }
    public int BorderWidth { get; init; } = 12;
    public Color BorderColor { get; init; } = Color.White;
    public int ShadowOffsetX { get; init; } = 6;
    public int ShadowOffsetY { get; init; } = 6;
    public int ShadowBlurRadius { get; init; } = 12;
    public int ShadowDarknessPercent { get; init; } = 50;
    public TornEdgeOptions TornEdges { get; init; } = new();
}

public static class EditorImageEffectService
{
    // Full-resolution effects can require several copies. Limit previews so the dialog
    // remains usable on large images; applying the effect still uses the normal limits.
    public const long MaxPreviewPixels = 12_000_000;
    private const int MaxPreviewDimension = 640;

    public static bool CanPreview(int width, int height) =>
        width > 0 && height > 0 && (long)width * height <= MaxPreviewPixels;

    public static bool CanPreview(EditorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!CanPreview(document.Width, document.Height)) return false;
        long pixels = (long)document.Width * document.Height;
        foreach (string key in document.Annotations
                     .Where(annotation => annotation.Kind == AnnotationKind.Image && annotation.ImageKey is not null)
                     .Select(annotation => annotation.ImageKey!)
                     .Distinct(StringComparer.Ordinal))
        {
            Bitmap? image = document.GetImageBitmap(key);
            if (image is null) continue;
            pixels += (long)image.Width * image.Height;
            if (pixels > MaxPreviewPixels) return false;
        }
        return true;
    }

    public static bool Apply(EditorDocument document, ImageEffectOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);

        switch (options.Kind)
        {
            case ImageEffectKind.Border:
                int borderWidth = Math.Clamp(options.BorderWidth, 1, 40);
                return document.TransformBase(
                    source => EditorImageTransforms.AddBorder(source, borderWidth, options.BorderColor),
                    borderWidth, borderWidth);

            case ImageEffectKind.DropShadow:
                int offsetX = Math.Clamp(options.ShadowOffsetX, -30, 30);
                int offsetY = Math.Clamp(options.ShadowOffsetY, -30, 30);
                int radius = Math.Clamp(options.ShadowBlurRadius, 2, 50);
                float darkness = Math.Clamp(options.ShadowDarknessPercent, 0, 100) / 100f;
                int padding = radius * 2;
                return document.TransformBase(
                    source => EditorImageTransforms.AddDropShadow(source, offsetX, offsetY, radius, darkness),
                    padding + Math.Max(0, -offsetX), padding + Math.Max(0, -offsetY));

            case ImageEffectKind.TornEdges:
                return document.TransformBase(source => EditorImageTransforms.ApplyTornEdges(source, options.TornEdges));

            default:
                throw new ArgumentOutOfRangeException(nameof(options), Localizer.Instance.Get("Editor_Error_UnknownImageEffect"));
        }
    }

    /// <summary>Renders an isolated snapshot using the same operation as Apply.</summary>
    public static byte[] RenderPreview(EditorProjectData snapshot, ImageEffectOptions options)
    {
        using EditorDocument document = EditorDocument.FromProject(snapshot);
        if (!CanPreview(document))
            throw new InvalidOperationException(Localizer.Instance.Get("Editor_Error_EffectPreviewTooLarge"));

        Apply(document, options);
        using Bitmap result = document.Render();
        double scale = Math.Min(1d, MaxPreviewDimension / (double)Math.Max(result.Width, result.Height));
        using var output = new MemoryStream();
        if (scale >= 1d)
        {
            result.Save(output, ImageFormat.Png);
            return output.ToArray();
        }

        using var thumbnail = new Bitmap(
            Math.Max(1, (int)Math.Round(result.Width * scale)),
            Math.Max(1, (int)Math.Round(result.Height * scale)),
            PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(thumbnail))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(result, new Rectangle(0, 0, thumbnail.Width, thumbnail.Height),
                new Rectangle(0, 0, result.Width, result.Height), GraphicsUnit.Pixel);
        }

        thumbnail.Save(output, ImageFormat.Png);
        return output.ToArray();
    }
}
