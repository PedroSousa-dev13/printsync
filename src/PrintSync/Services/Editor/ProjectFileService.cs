using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Editor;

/// <summary>In-memory data for one editable PrintSync project.</summary>
public sealed record EditorProjectData(
    byte[] BasePng,
    IReadOnlyList<Annotation> Annotations,
    IReadOnlyDictionary<string, byte[]> Images,
    string? RenderedPngHash = null);

/// <summary>Reads and writes the versioned, non-extracting .psync ZIP format.</summary>
public static class ProjectFileService
{
    public const string FormatId = "printsync-project";
    public const int CurrentVersion = 1;
    public const long MaxArchiveBytes = 150L * 1024 * 1024;
    public const long MaxEntryBytes = 50L * 1024 * 1024;
    public const long MaxExpandedBytes = 200L * 1024 * 1024;
    public const int MaxDimension = 20_000;
    public const int MaxAnnotations = 20_000;
    public const int MaxPoints = 200_000;
    private const long MaxPixels = 100_000_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 64
    };

    private sealed class ProjectManifest
    {
        public string Format { get; set; } = FormatId;
        public int Version { get; set; } = CurrentVersion;
        public int Width { get; set; }
        public int Height { get; set; }
        public List<Annotation> Annotations { get; set; } = [];
        public string? RenderedPngHash { get; set; }
    }

    public static string GetSidecarPath(string recordFilePath) => Path.ChangeExtension(recordFilePath, ".psync");

    public static void Save(string path, EditorDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Save(path, document.ExportProjectData(), document.Width, document.Height);
    }

    /// <summary>Saves atomically so a failed write cannot replace a working project.</summary>
    public static void Save(string path, EditorProjectData data, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ValidateData(data, width, height);

        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidDataException(Localizer.Instance.Get("Project_Error_NoParentDirectory"));
        Directory.CreateDirectory(directory);
        string tempPath = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false))
            {
                var imageKeyMap = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string key in data.Images.Keys)
                {
                    if (!Guid.TryParse(key, out Guid imageId))
                        throw new InvalidDataException(Localizer.Instance.Get("Project_Error_InvalidImageKey"));
                    string imageFileKey = imageId.ToString("D");
                    if (imageKeyMap.Values.Contains(imageFileKey, StringComparer.Ordinal))
                        throw new InvalidDataException(Localizer.Instance.Get("Project_Error_DuplicateImageId"));
                    imageKeyMap.Add(key, imageFileKey);
                }

                var manifest = new ProjectManifest
                {
                    Width = width,
                    Height = height,
                    RenderedPngHash = data.RenderedPngHash,
                    Annotations = data.Annotations.Select(annotation =>
                    {
                        if (annotation.Kind != AnnotationKind.Image) return annotation with { ImageKey = null };
                        if (annotation.ImageKey is null || !imageKeyMap.TryGetValue(annotation.ImageKey, out string? mappedKey))
                            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_MissingAnnotationImage"));
                        return annotation with { ImageKey = mappedKey };
                    }).ToList()
                };
                var usedImageFileKeys = manifest.Annotations
                    .Where(annotation => annotation.Kind == AnnotationKind.Image && annotation.ImageKey is not null)
                    .Select(annotation => annotation.ImageKey!)
                    .ToHashSet(StringComparer.Ordinal);
                if (imageKeyMap.Values.Any(key => !usedImageFileKeys.Contains(key)))
                    throw new InvalidDataException(Localizer.Instance.Get("Project_Error_UnusedImage"));

                WriteEntry(archive, "project.json", JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions));
                WriteEntry(archive, "base.png", data.BasePng);
                foreach ((string key, byte[] png) in data.Images)
                    WriteEntry(archive, $"images/{imageKeyMap[key]}.png", png);
            }

            var fileInfo = new FileInfo(tempPath);
            if (fileInfo.Length > MaxArchiveBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_ArchiveTooLarge"));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    public static EditorProjectData Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var archiveInfo = new FileInfo(path);
        if (!archiveInfo.Exists) throw new FileNotFoundException(Localizer.Instance.Get("Project_Error_NotFound"), path);
        if (archiveInfo.Length > MaxArchiveBytes)
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_FileTooLarge"));

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: false);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        long expandedSize = 0;
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string name = entry.FullName;
            if (name != "project.json" && name != "base.png" && !IsImageEntryName(name))
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_UnsupportedEntry"));
            if (!entries.TryAdd(name, entry))
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_DuplicateEntry"));
            if (entry.Length < 0 || entry.Length > MaxEntryBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_EntryTooLarge"));
            expandedSize = checked(expandedSize + entry.Length);
            if (expandedSize > MaxExpandedBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_ExpandedTooLarge"));
        }

        if (!entries.TryGetValue("project.json", out ZipArchiveEntry? manifestEntry)
            || !entries.TryGetValue("base.png", out ZipArchiveEntry? baseEntry))
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_MissingManifestOrBase"));

        byte[] manifestBytes = ReadEntry(manifestEntry);
        ProjectManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ProjectManifest>(manifestBytes, JsonOptions)
                ?? throw new InvalidDataException(Localizer.Instance.Get("Project_Error_ManifestEmpty"));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_ManifestInvalid"), ex);
        }

        if (!string.Equals(manifest.Format, FormatId, StringComparison.Ordinal) || manifest.Version != CurrentVersion)
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_UnsupportedVersion"));

        byte[] basePng = ReadEntry(baseEntry);
        ValidateDimensions(manifest.Width, manifest.Height);
        using (var stream = new MemoryStream(basePng, writable: false))
        using (var bitmap = new Bitmap(stream))
        {
            if (bitmap.Width != manifest.Width || bitmap.Height != manifest.Height)
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_BaseDimensionsMismatch"));
        }

        List<Annotation> annotations = manifest.Annotations ?? [];
        if (annotations.Count > MaxAnnotations)
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_TooManyAnnotations"));
        int pointCount = 0;
        foreach (Annotation annotation in annotations)
        {
            if (annotation is null) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_EmptyAnnotation"));
            if (!Enum.IsDefined(annotation.Kind))
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_UnsupportedAnnotation"));
            pointCount = checked(pointCount + (annotation.Points?.Count ?? 0));
            if (pointCount > MaxPoints)
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_TooManyPoints"));
        }

        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach ((string name, ZipArchiveEntry entry) in entries)
        {
            if (!name.StartsWith("images/", StringComparison.Ordinal)) continue;
            string imageKey = Path.GetFileNameWithoutExtension(name[("images/".Length)..]);
            if (!Guid.TryParseExact(imageKey, "D", out Guid imageId))
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_InvalidImageName"));
            byte[] imagePng = ReadEntry(entry);
            ValidatePngDimensions(imagePng);
            if (!images.TryAdd(imageId.ToString("D"), imagePng))
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_DuplicateImageId"));
        }

        annotations = annotations.Select(annotation =>
        {
            if (annotation.Kind != AnnotationKind.Image || annotation.ImageKey is null) return annotation;
            return Guid.TryParse(annotation.ImageKey, out Guid imageId)
                ? annotation with { ImageKey = imageId.ToString("D") }
                : annotation;
        }).ToList();

        var referencedImageKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Annotation annotation in annotations.Where(a => a.Kind == AnnotationKind.Image))
        {
            if (annotation.ImageKey is null || !Guid.TryParse(annotation.ImageKey, out Guid imageId)
                || !images.ContainsKey(imageId.ToString("D")))
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_MissingAnnotationImage"));
            referencedImageKeys.Add(imageId.ToString("D"));
        }
        if (images.Keys.Any(key => !referencedImageKeys.Contains(key)))
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_UnusedImage"));

        var data = new EditorProjectData(basePng, annotations, images, manifest.RenderedPngHash);
        ValidateData(data, manifest.Width, manifest.Height);
        return data;
    }

    public static EditorDocument LoadDocument(string path) => EditorDocument.FromProject(Load(path));

    /// <summary>Returns null when an editable sidecar does not describe the current Library image.</summary>
    public static EditorDocument? LoadMatchingSidecar(string path, byte[] currentPng, int projectState = -1)
    {
        ArgumentNullException.ThrowIfNull(currentPng);
        if (projectState is not (-1 or 1)) return null;
        EditorProjectData data = Load(path);
        if (data.RenderedPngHash is not null
            && !string.Equals(data.RenderedPngHash, ComputePngHash(currentPng), StringComparison.OrdinalIgnoreCase))
            return null;

        EditorDocument document = EditorDocument.FromProject(data);
        try
        {
            // Older sidecars have no fingerprint. Compare their rendered pixels to keep compatible
            // projects editable without ever preferring a visibly stale project over the PNG.
            if (data.RenderedPngHash is null && !RenderedPixelsMatch(document, currentPng))
            {
                document.Dispose();
                return null;
            }
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>Moves an unusable or stale sidecar into a recovery folder without overwriting it.</summary>
    public static string PreserveUnmatchedSidecar(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(fullPath) ?? throw new InvalidDataException(Localizer.Instance.Get("Project_Error_NoParentDirectory"));
        string recoveryDirectory = Path.Combine(directory, "Recovered");
        Directory.CreateDirectory(recoveryDirectory);
        string stem = Path.GetFileNameWithoutExtension(fullPath);
        string recoveryPath = Path.Combine(recoveryDirectory, $"{stem}-{Guid.NewGuid():N}.psync");
        File.Move(fullPath, recoveryPath, overwrite: false);
        return recoveryPath;
    }

    internal static string ComputePngHash(byte[] png) => Convert.ToHexString(SHA256.HashData(png));

    private static bool RenderedPixelsMatch(EditorDocument document, byte[] png)
    {
        using var stream = new MemoryStream(png, writable: false);
        using var expected = new Bitmap(stream);
        using Bitmap actual = document.Render();
        if (expected.Width != actual.Width || expected.Height != actual.Height) return false;

        var area = new Rectangle(0, 0, actual.Width, actual.Height);
        BitmapData? expectedData = null;
        BitmapData? actualData = null;
        try
        {
            expectedData = expected.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            actualData = actual.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int rowLength = checked(actual.Width * 4);
            byte[] expectedRow = new byte[rowLength];
            byte[] actualRow = new byte[rowLength];
            for (int y = 0; y < actual.Height; y++)
            {
                Marshal.Copy(IntPtr.Add(expectedData.Scan0, checked(y * expectedData.Stride)), expectedRow, 0, rowLength);
                Marshal.Copy(IntPtr.Add(actualData.Scan0, checked(y * actualData.Stride)), actualRow, 0, rowLength);
                if (!expectedRow.AsSpan().SequenceEqual(actualRow)) return false;
            }
            return true;
        }
        finally
        {
            if (expectedData is not null) expected.UnlockBits(expectedData);
            if (actualData is not null) actual.UnlockBits(actualData);
        }
    }

    private static void ValidateData(EditorProjectData data, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.BasePng is null || data.BasePng.Length == 0) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_BaseImageEmpty"));
        if (data.BasePng.LongLength > MaxEntryBytes) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_BaseImageTooLarge"));
        ValidateDimensions(width, height);
        ValidatePngDimensions(data.BasePng, width, height);
        if (data.Annotations is null || data.Annotations.Count > MaxAnnotations)
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_TooManyAnnotations"));
        if (data.Images is null || data.Images.Count > MaxAnnotations)
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_TooManyImages"));
        if (data.RenderedPngHash is not null && (data.RenderedPngHash.Length != 64 || !data.RenderedPngHash.All(Uri.IsHexDigit)))
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_InvalidFingerprint"));

        int points = 0;
        foreach (Annotation annotation in data.Annotations)
        {
            if (!Enum.IsDefined(annotation.Kind)) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_UnsupportedAnnotation"));
            points = checked(points + (annotation.Points?.Count ?? 0));
            if (points > MaxPoints) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_TooManyPoints"));
        }
        long total = data.BasePng.LongLength;
        foreach ((string key, byte[] png) in data.Images)
        {
            if (!Guid.TryParse(key, out _)) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_InvalidImageKey"));
            if (png is null || png.Length == 0 || png.LongLength > MaxEntryBytes)
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_EmbeddedImageSize"));
            ValidatePngDimensions(png);
            total = checked(total + png.LongLength);
        }
        if (total > MaxExpandedBytes) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_ExpandedTooLarge"));
    }

    private static void ValidateDimensions(int width, int height)
    {
        if (width is < 1 or > MaxDimension || height is < 1 or > MaxDimension || (long)width * height > MaxPixels)
            throw new InvalidDataException(Localizer.Instance.Get("Project_Error_DimensionsOutOfRange"));
    }

    private static void ValidatePngDimensions(byte[] png, int? expectedWidth = null, int? expectedHeight = null)
    {
        try
        {
            using var stream = new MemoryStream(png, writable: false);
            using var bitmap = new Bitmap(stream);
            ValidateDimensions(bitmap.Width, bitmap.Height);
            if ((expectedWidth is not null && bitmap.Width != expectedWidth)
                || (expectedHeight is not null && bitmap.Height != expectedHeight))
                throw new InvalidDataException(Localizer.Instance.Get("Project_Error_PngDimensionsMismatch"));
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex) { throw new InvalidDataException(Localizer.Instance.Get("Project_Error_InvalidPng"), ex); }
    }

    private static bool IsImageEntryName(string name)
    {
        if (!name.StartsWith("images/", StringComparison.Ordinal) || !name.EndsWith(".png", StringComparison.Ordinal)) return false;
        string key = name["images/".Length..^".png".Length];
        return Guid.TryParseExact(key, "D", out _);
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] bytes)
    {
        if (bytes.LongLength > MaxEntryBytes) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_EntryTooLarge"));
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using Stream output = entry.Open();
        output.Write(bytes, 0, bytes.Length);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        if (entry.Length < 0 || entry.Length > MaxEntryBytes) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_EntryTooLarge"));
        using Stream input = entry.Open();
        using var output = new MemoryStream((int)Math.Min(entry.Length, int.MaxValue));
        byte[] buffer = new byte[81920];
        long total = 0;
        while (true)
        {
            int read = input.Read(buffer, 0, buffer.Length);
            if (read == 0) break;
            total = checked(total + read);
            if (total > MaxEntryBytes) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_EntryTooLarge"));
            output.Write(buffer, 0, read);
        }
        if (total != entry.Length) throw new InvalidDataException(Localizer.Instance.Get("Project_Error_EntrySizeMismatch"));
        return output.ToArray();
    }
}

/// <summary>Writes editable project sidecars alongside PNGs stored in the Library.</summary>
public sealed class EditorProjectSidecarStore : IEditorProjectSidecarStore
{
    public void SaveSidecar(string recordFilePath, byte[] png, IReadOnlyList<Annotation> annotations)
    {
        (int width, int height) = GetDimensions(png);
        // This legacy overload only has the rendered PNG. Saving its annotations over that already
        // rendered image would draw them twice, so preserve the flattened result as a valid project.
        ProjectFileService.Save(ProjectFileService.GetSidecarPath(recordFilePath),
            new EditorProjectData(png, Array.Empty<Annotation>(), new Dictionary<string, byte[]>(), ProjectFileService.ComputePngHash(png)), width, height);
    }

    public void SaveSidecar(string recordFilePath, EditorDocument document)
    {
        using Bitmap rendered = document.Render();
        SaveSidecar(recordFilePath, ScreenCapture.ToPng(rendered), document);
    }

    public void SaveSidecar(string recordFilePath, byte[] png, EditorDocument document)
    {
        EditorProjectData project = document.ExportProjectData() with { RenderedPngHash = ProjectFileService.ComputePngHash(png) };
        ProjectFileService.Save(ProjectFileService.GetSidecarPath(recordFilePath), project, document.Width, document.Height);
    }

    private static (int Width, int Height) GetDimensions(byte[] png)
    {
        using var stream = new MemoryStream(png, writable: false);
        using var bitmap = new Bitmap(stream);
        return (bitmap.Width, bitmap.Height);
    }

}
