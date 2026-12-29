using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using PrintSync.Services;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Editor;

public sealed record AnnotationTemplateData(
    string Name,
    int ReferenceWidth,
    int ReferenceHeight,
    IReadOnlyList<Annotation> Annotations,
    IReadOnlyDictionary<string, byte[]> Images);

/// <summary>Stores reusable annotation selections in bounded, non-extracting ZIP files.</summary>
public static class AnnotationTemplateService
{
    public const string Extension = ".pstemplate";
    private const string ManifestName = "template.json";
    private const string FormatId = "printsync-annotation-template";
    private const int VectorVersion = 1;
    private const int ImageVersion = 2;
    private const int MaxFileBytes = 50 * 1024 * 1024;
    private const int MaxManifestBytes = 10 * 1024 * 1024;
    private const int MaxImageBytes = 25 * 1024 * 1024;
    private const int MaxImages = 100;
    private const long MaxExpandedBytes = 100L * 1024 * 1024;
    private const long MaxImagePixels = 40_000_000;
    private const long MaxTotalImagePixels = 100_000_000;
    private const int MaxAnnotations = 10_000;
    private const int MaxPoints = 100_000;
    private static readonly JsonSerializerOptions JsonOptions = new() { MaxDepth = 48, PropertyNameCaseInsensitive = true };

    private sealed class TemplateManifest
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public string Name { get; set; } = "";
        public int ReferenceWidth { get; set; }
        public int ReferenceHeight { get; set; }
        public List<Annotation> Annotations { get; set; } = [];
    }

    public static string TemplateDirectory => Path.Combine(AppSettings.DataDirectory, "Templates");

    private sealed record ThumbnailCacheEntry(long LastWriteTicks, long FileLength, byte[]? Png);
    private static readonly ConcurrentDictionary<string, ThumbnailCacheEntry> ThumbnailCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns cached PNG bytes for a small preview of the template, or null if the file cannot be read.</summary>
    public static byte[]? GetThumbnailPng(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxFileBytes) return null;
            long ticks = info.LastWriteTimeUtc.Ticks;
            long length = info.Length;
            if (ThumbnailCache.TryGetValue(path, out ThumbnailCacheEntry? cached)
                && cached.LastWriteTicks == ticks && cached.FileLength == length)
                return cached.Png;

            byte[]? png;
            try
            {
                AnnotationTemplateData data = Load(path);
                png = RenderPreviewPng(data, 320, 200);
            }
            catch
            {
                png = null;
            }

            if (ThumbnailCache.Count > 128) ThumbnailCache.Clear();
            ThumbnailCache[path] = new ThumbnailCacheEntry(ticks, length, png);
            return png;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Renders the template annotations centred on a neutral dark card, scaled to fit the requested box.</summary>
    public static byte[] RenderPreviewPng(AnnotationTemplateData template, int maxWidth = 320, int maxHeight = 200)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (maxWidth < 32 || maxHeight < 32) throw new ArgumentOutOfRangeException(nameof(maxWidth));

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        using (var probe = new Bitmap(1, 1))
        using (Graphics measure = Graphics.FromImage(probe))
        {
            foreach (Annotation annotation in template.Annotations)
            {
                RectangleF bounds = EditorDocument.GetBounds(annotation, measure);
                minX = Math.Min(minX, bounds.Left);
                minY = Math.Min(minY, bounds.Top);
                maxX = Math.Max(maxX, bounds.Right);
                maxY = Math.Max(maxY, bounds.Bottom);
            }
        }

        if (minX > maxX || minY > maxY) { minX = 0; minY = 0; maxX = 100; maxY = 60; }
        float contentW = Math.Max(1f, maxX - minX);
        float contentH = Math.Max(1f, maxY - minY);
        const int outerPad = 12;
        const int innerPad = 6;
        float availW = maxWidth - outerPad * 2 - innerPad * 2;
        float availH = maxHeight - outerPad * 2 - innerPad * 2;
        float scale = Math.Clamp(Math.Min(availW / contentW, availH / contentH), 0.01f, 20f);

        int cardW = Math.Clamp((int)Math.Ceiling(contentW * scale) + innerPad * 2, 32, maxWidth - outerPad * 2);
        int cardH = Math.Clamp((int)Math.Ceiling(contentH * scale) + innerPad * 2, 32, maxHeight - outerPad * 2);
        int offsetX = (int)Math.Round(maxWidth / 2.0 - (minX + maxX) / 2.0 * scale);
        int offsetY = (int)Math.Round(maxHeight / 2.0 - (minY + maxY) / 2.0 * scale);

        var scaled = template.Annotations
            .Select(a => ScaleAndOffset(a, scale, scale, offsetX, offsetY))
            .ToList();

        using var canvas = new Bitmap(maxWidth, maxHeight, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(canvas))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.FromArgb(0x16, 0x19, 0x22));
            var cardRect = new Rectangle((maxWidth - cardW) / 2, (maxHeight - cardH) / 2, cardW, cardH);
            using (var cardBrush = new SolidBrush(Color.FromArgb(0x24, 0x29, 0x34)))
            using (var borderPen = new Pen(Color.FromArgb(0x3A, 0x42, 0x52)))
            {
                g.FillRectangle(cardBrush, cardRect);
                g.DrawRectangle(borderPen, cardRect);
                g.DrawRectangle(borderPen, 1, 1, maxWidth - 3, maxHeight - 3);
            }
        }

        Bitmap baseCopy = (Bitmap)canvas.Clone();
        using (var document = new EditorDocument(baseCopy, ownBaseBitmap: true))
        {
            document.AddAnnotationsWithImages(scaled, template.Images);
            using Bitmap rendered = document.Render();
            using var output = new MemoryStream();
            rendered.Save(output, ImageFormat.Png);
            return output.ToArray();
        }
    }

    public static IReadOnlyList<string> ListFiles()
    {
        if (!Directory.Exists(TemplateDirectory)) return Array.Empty<string>();
        return Directory.GetFiles(TemplateDirectory, "*" + Extension, SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileNameWithoutExtension, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static string Save(string name, int referenceWidth, int referenceHeight, IReadOnlyList<Annotation> annotations)
        => SaveToDirectory(TemplateDirectory, name, referenceWidth, referenceHeight, annotations, new Dictionary<string, byte[]>());

    public static string Save(string name, EditorDocument document, IReadOnlyList<Annotation> annotations)
        => SaveToDirectory(TemplateDirectory, name, document, annotations);

    internal static string SaveToDirectory(string directory, string name, EditorDocument document, IReadOnlyList<Annotation> annotations)
    {
        ArgumentNullException.ThrowIfNull(document);
        ValidateAnnotations(annotations);
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long totalPixels = 0;
        foreach (string key in annotations.Where(a => a.Kind == AnnotationKind.Image)
                     .Select(a => a.ImageKey ?? throw new InvalidDataException(Localizer.Instance.Get("Template_Error_AnnotationMissingImage")))
                     .Distinct(StringComparer.Ordinal))
        {
            if (images.Count >= MaxImages) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_TooManyImages"));
            Bitmap bitmap = document.GetImageBitmap(key)
                ?? throw new InvalidDataException(Localizer.Instance.Get("Template_Error_AnnotationImageMissing"));
            totalPixels = checked(totalPixels + ValidateImageDimensions(bitmap.Width, bitmap.Height));
            if (totalPixels > MaxTotalImagePixels) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImagesTooLarge"));
            using var imageStream = new MemoryStream();
            bitmap.Save(imageStream, ImageFormat.Png);
            if (imageStream.Length > MaxImageBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImageTooLarge"));
            images.Add(key, imageStream.ToArray());
        }
        return SaveToDirectory(directory, name, document.Width, document.Height, annotations, images);
    }

    internal static string SaveToDirectory(string directory, string name, int referenceWidth, int referenceHeight,
        IReadOnlyList<Annotation> annotations, IReadOnlyDictionary<string, byte[]> images)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(images);
        string safeName = SanitizeName(name);
        if (safeName.Length == 0) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_NameRequired"));
        if (referenceWidth is < 1 or > 20_000 || referenceHeight is < 1 or > 20_000)
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ReferenceSizeOutOfRange"));
        ValidateAnnotations(annotations);
        if (images.Count > MaxImages) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_TooManyImages"));

        var mappedImages = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var imageKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        long imagePixels = 0;
        long expandedSize = 0;
        foreach ((string key, byte[] png) in images)
        {
            if (!Guid.TryParse(key, out Guid imageId))
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_InvalidImageKey"));
            string canonicalKey = imageId.ToString("D");
            if (!mappedImages.TryAdd(canonicalKey, png))
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_DuplicateImageId"));
            imageKeys.Add(key, canonicalKey);
            imagePixels = checked(imagePixels + ValidatePngImage(png));
            expandedSize = checked(expandedSize + png.LongLength);
        }
        if (imagePixels > MaxTotalImagePixels || expandedSize > MaxExpandedBytes)
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImagesTooLarge"));

        List<Annotation> storedAnnotations = annotations.Select(annotation =>
        {
            if (annotation.Kind != AnnotationKind.Image)
                return annotation with { Id = Guid.NewGuid(), ImageKey = null };
            if (annotation.ImageKey is null || !imageKeys.TryGetValue(annotation.ImageKey, out string? key))
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_AnnotationImageMissing"));
            return annotation with { Id = Guid.NewGuid(), ImageKey = key };
        }).ToList();
        var usedKeys = storedAnnotations.Where(a => a.Kind == AnnotationKind.Image)
            .Select(a => a.ImageKey!).ToHashSet(StringComparer.Ordinal);
        if (mappedImages.Keys.Any(key => !usedKeys.Contains(key)))
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_UnusedImage"));

        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, safeName + Extension);
        string tempPath = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var manifest = new TemplateManifest
            {
                Format = FormatId,
                Name = safeName,
                Version = mappedImages.Count > 0 ? ImageVersion : VectorVersion,
                ReferenceWidth = referenceWidth,
                ReferenceHeight = referenceHeight,
                Annotations = storedAnnotations
            };
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
            if (json.Length > MaxManifestBytes || expandedSize + json.LongLength > MaxExpandedBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ContentsTooLarge"));
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                WriteEntry(archive, ManifestName, json);
                foreach ((string key, byte[] png) in mappedImages)
                    WriteEntry(archive, $"images/{key}.png", png);
            }
            if (new FileInfo(tempPath).Length > MaxFileBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_FileTooLarge"));
            File.Move(tempPath, path, overwrite: true);
            return path;
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    public static AnnotationTemplateData Load(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException(Localizer.Instance.Get("Template_Error_NotFound"), path);
        if (info.Length > MaxFileBytes) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_FileTooLarge"));

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        if (archive.Entries.Count is < 1 or > MaxImages + 1)
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_TooManyEntries"));

        ZipArchiveEntry? manifestEntry = null;
        var imageEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long expandedSize = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            int limit;
            if (entry.FullName == ManifestName)
            {
                if (manifestEntry is not null) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_DuplicateManifest"));
                manifestEntry = entry;
                limit = MaxManifestBytes;
            }
            else if (TryGetImageKey(entry.FullName, out string? key))
            {
                if (!imageEntries.TryAdd(key!, entry))
                    throw new InvalidDataException(Localizer.Instance.Get("Template_Error_DuplicateImageId"));
                limit = MaxImageBytes;
            }
            else throw new InvalidDataException(Localizer.Instance.Get("Template_Error_UnsupportedEntry"));

            if (entry.Length < 0 || entry.Length > limit)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_EntryTooLarge"));
            expandedSize = checked(expandedSize + entry.Length);
            if (expandedSize > MaxExpandedBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ExpandedTooLarge"));
        }
        if (manifestEntry is null) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ManifestMissing"));

        TemplateManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<TemplateManifest>(ReadEntry(manifestEntry, MaxManifestBytes), JsonOptions)
                ?? throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ManifestEmpty"));
        }
        catch (JsonException ex) { throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ManifestInvalid"), ex); }
        if (manifest.Format != FormatId || manifest.Version is not (VectorVersion or ImageVersion))
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_UnsupportedVersion"));
        if (manifest.ReferenceWidth is < 1 or > 20_000 || manifest.ReferenceHeight is < 1 or > 20_000)
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ReferenceSizeInvalid"));
        string safeName = SanitizeName(manifest.Name);
        if (safeName.Length == 0) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_NameInvalid"));
        ValidateAnnotations(manifest.Annotations);

        if (manifest.Version == VectorVersion && (imageEntries.Count > 0 || manifest.Annotations.Any(a => a.Kind == AnnotationKind.Image)))
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_VectorHasImage"));

        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long totalPixels = 0;
        foreach ((string key, ZipArchiveEntry entry) in imageEntries)
        {
            byte[] png = ReadEntry(entry, MaxImageBytes);
            totalPixels = checked(totalPixels + ValidatePngImage(png));
            if (totalPixels > MaxTotalImagePixels)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImagesTooLarge"));
            images.Add(key, png);
        }

        var referencedKeys = new HashSet<string>(StringComparer.Ordinal);
        List<Annotation> annotations = manifest.Annotations.Select(annotation =>
        {
            if (annotation.Kind != AnnotationKind.Image) return annotation with { ImageKey = null };
            if (!Guid.TryParse(annotation.ImageKey, out Guid id) || !images.ContainsKey(id.ToString("D")))
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_AnnotationImageMissing"));
            string key = id.ToString("D");
            referencedKeys.Add(key);
            return annotation with { ImageKey = key };
        }).ToList();
        if (images.Keys.Any(key => !referencedKeys.Contains(key)))
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_UnusedImage"));
        return new AnnotationTemplateData(safeName, manifest.ReferenceWidth, manifest.ReferenceHeight, annotations, images);
    }

    private static bool TryGetImageKey(string name, out string? key)
    {
        key = null;
        if (!name.StartsWith("images/", StringComparison.Ordinal) || !name.EndsWith(".png", StringComparison.Ordinal))
            return false;
        string value = name["images/".Length..^".png".Length];
        if (!Guid.TryParseExact(value, "D", out Guid id)) return false;
        key = id.ToString("D");
        return true;
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] bytes)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using Stream output = entry.Open();
        output.Write(bytes, 0, bytes.Length);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int limit)
    {
        using Stream input = entry.Open();
        using var output = new MemoryStream((int)Math.Min(entry.Length, limit));
        byte[] buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_EntryTooLarge"));
            output.Write(buffer, 0, read);
        }
        if (output.Length != entry.Length) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_EntrySizeMismatch"));
        return output.ToArray();
    }

    internal static long ValidatePngImage(byte[]? png)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (png is null || png.Length < 33 || png.Length > MaxImageBytes
            || !png.AsSpan(0, 8).SequenceEqual(signature)
            || BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)) != 13
            || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImageInvalidOrLarge"));

        uint width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (width > int.MaxValue || height > int.MaxValue)
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImageDimensions"));
        long pixels = ValidateImageDimensions((int)width, (int)height);
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            using var bitmap = new Bitmap(stream);
            if (bitmap.RawFormat.Guid != ImageFormat.Png.Guid || bitmap.Width != width || bitmap.Height != height)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImageInvalidPng"));
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) { throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImageInvalidPng"), ex); }
        return pixels;
    }

    private static long ValidateImageDimensions(int width, int height)
    {
        long pixels = (long)width * height;
        if (width is < 1 or > 20_000 || height is < 1 or > 20_000 || pixels > MaxImagePixels)
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_ImageDimensions"));
        return pixels;
    }

    public static Annotation ScaleAndOffset(Annotation annotation, double scaleX, double scaleY, int offsetX, int offsetY)
    {
        scaleX = double.IsFinite(scaleX) ? Math.Clamp(scaleX, 0.01, 100) : 1;
        scaleY = double.IsFinite(scaleY) ? Math.Clamp(scaleY, 0.01, 100) : 1;
        float averageScale = (float)((scaleX + scaleY) / 2);
        return EditorDocument.Sanitize(annotation with
        {
            Id = Guid.NewGuid(),
            X = (int)Math.Round(annotation.X * scaleX) + offsetX,
            Y = (int)Math.Round(annotation.Y * scaleY) + offsetY,
            Width = (int)Math.Round(annotation.Width * scaleX),
            Height = (int)Math.Round(annotation.Height * scaleY),
            StrokeWidth = Math.Clamp((int)Math.Round(annotation.StrokeWidth * averageScale), 1, 200),
            FontSize = annotation.FontSize * averageScale,
            WrapWidth = annotation.WrapWidth > 0 ? annotation.WrapWidth * (float)scaleX : 0,
            Points = annotation.Points?.Select(point => new PointFData((float)(point.X * scaleX + offsetX), (float)(point.Y * scaleY + offsetY))).ToArray(),
            TailPoint = annotation.TailPoint is { } tail
                ? new PointFData((float)(tail.X * scaleX + offsetX), (float)(tail.Y * scaleY + offsetY))
                : null
        });
    }

    public static string SanitizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        string value = string.Concat(name.Trim().Select(character =>
            char.IsLetterOrDigit(character) || character is ' ' or '-' or '_' ? character : '_'));
        value = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        value = value.Trim(' ', '.').TrimEnd('.');
        if (value.Length > 64) value = value[..64].TrimEnd(' ', '.');
        string upper = value.ToUpperInvariant();
        if (upper is "CON" or "PRN" or "AUX" or "NUL"
            || (upper.Length == 4 && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
                && upper[3] is >= '1' and <= '9'))
            value = "_" + value;
        return value;
    }

    private static void ValidateAnnotations(IReadOnlyList<Annotation>? annotations)
    {
        if (annotations is null || annotations.Count is < 1 or > MaxAnnotations)
            throw new InvalidDataException(Localizer.Instance.Get("Template_Error_AnnotationCount"));
        int pointCount = 0;
        foreach (Annotation annotation in annotations)
        {
            if (annotation is null) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_EmptyAnnotation"));
            if (!Enum.IsDefined(annotation.Kind)) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_UnsupportedAnnotation"));
            const int coordinateLimit = 1_000_000;
            if (Math.Abs((long)annotation.X) > coordinateLimit || Math.Abs((long)annotation.Y) > coordinateLimit
                || Math.Abs((long)annotation.Width) > coordinateLimit || Math.Abs((long)annotation.Height) > coordinateLimit)
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_InvalidCoordinates"));
            if (annotation.Points is not null && annotation.Points.Any(point => !IsValidPoint(point)))
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_InvalidPoints"));
            if (annotation.TailPoint is { } tail && !IsValidPoint(tail))
                throw new InvalidDataException(Localizer.Instance.Get("Template_Error_InvalidCalloutPoint"));
            pointCount = checked(pointCount + (annotation.Points?.Count ?? 0));
            if (pointCount > MaxPoints) throw new InvalidDataException(Localizer.Instance.Get("Template_Error_TooManyPoints"));
        }
    }

    private static bool IsValidPoint(PointFData point) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y)
        && Math.Abs((double)point.X) <= 1_000_000 && Math.Abs((double)point.Y) <= 1_000_000;
}
