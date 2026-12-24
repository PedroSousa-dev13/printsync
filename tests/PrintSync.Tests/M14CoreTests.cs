using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using PrintSync.Services.Editor;

namespace PrintSync.Tests;

public sealed class EditorEffectPreviewTests
{
    [Theory]
    [InlineData(ImageEffectKind.Border)]
    [InlineData(ImageEffectKind.DropShadow)]
    [InlineData(ImageEffectKind.TornEdges)]
    public void PreviewMatchesAppliedEffectAndDoesNotMutateOriginal(ImageEffectKind kind)
    {
        using var baseImage = new Bitmap(80, 60, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(baseImage)) graphics.Clear(Color.White);
        using var document = new EditorDocument(baseImage);
        document.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Rectangle, X = 8, Y = 8, Width = 20, Height = 14,
            Color = "#FFFF0000", FillColor = "#FF00AA00", StrokeWidth = 2
        });
        using var embedded = new Bitmap(5, 5);
        using (Graphics graphics = Graphics.FromImage(embedded)) graphics.Clear(Color.Blue);
        document.AddImageAnnotation(embedded, new Rectangle(35, 18, 12, 12));
        document.MarkClean();
        int originalUndoDepth = document.UndoDepth;

        var options = new ImageEffectOptions
        {
            Kind = kind,
            BorderWidth = 3,
            BorderColor = Color.FromArgb(180, 15, 25, 35),
            ShadowOffsetX = -4,
            ShadowOffsetY = 3,
            ShadowBlurRadius = 3,
            ShadowDarknessPercent = 65,
            TornEdges = new TornEdgeOptions { Seed = 123456, ToothHeight = 7, HorizontalToothRange = 12 }
        };

        EditorProjectData snapshot = document.ExportProjectData();
        byte[] previewPng = EditorImageEffectService.RenderPreview(snapshot, options);
        using var previewStream = new MemoryStream(previewPng, writable: false);
        using var preview = new Bitmap(previewStream);
        using EditorDocument appliedDocument = EditorDocument.FromProject(snapshot);
        Assert.True(EditorImageEffectService.Apply(appliedDocument, options));
        using Bitmap applied = appliedDocument.Render();

        Assert.Equal(applied.Size, preview.Size);
        for (int y = 0; y < applied.Height; y++)
            for (int x = 0; x < applied.Width; x++)
                Assert.Equal(applied.GetPixel(x, y).ToArgb(), preview.GetPixel(x, y).ToArgb());

        Assert.Equal(80, document.Width);
        Assert.Equal(60, document.Height);
        Assert.Equal(originalUndoDepth, document.UndoDepth);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void ShadowMovesAnnotationsByTheActualPaddingAndCanBeUndone()
    {
        using var source = new Bitmap(40, 30);
        using var document = new EditorDocument(source);
        document.AddAnnotation(new Annotation { Kind = AnnotationKind.Rectangle, X = 3, Y = 4, Width = 8, Height = 9 });
        var options = new ImageEffectOptions
        {
            Kind = ImageEffectKind.DropShadow,
            ShadowOffsetX = -5,
            ShadowOffsetY = 7,
            ShadowBlurRadius = 4
        };
        Assert.True(EditorImageEffectService.Apply(document, options));
        Assert.Equal(16, document.Annotations[0].X); // 3 + 2 * 4 + 5
        Assert.Equal(12, document.Annotations[0].Y); // 4 + 2 * 4
        Assert.True(document.Undo());
        Assert.Equal(3, document.Annotations[0].X);
        Assert.Equal(4, document.Annotations[0].Y);
        Assert.Equal(40, document.Width);
    }

    [Fact]
    public void PreviewSizeLimitAvoidsLargeTemporaryDocuments()
    {
        Assert.True(EditorImageEffectService.CanPreview(3840, 2160));
        Assert.False(EditorImageEffectService.CanPreview(5000, 3000));
        Assert.False(EditorImageEffectService.CanPreview(0, 1));
    }
}

public sealed class AnnotationTemplateImageTests
{
    [Fact]
    public void ImageTemplateRoundTripsAndInsertUndoRedoKeepImagesEditable()
    {
        using var folder = new TemporaryFolder();
        using var sourceBase = new Bitmap(50, 50);
        using var sourceDocument = new EditorDocument(sourceBase);
        using var redImage = new Bitmap(8, 8);
        using (Graphics graphics = Graphics.FromImage(redImage)) graphics.Clear(Color.Red);
        sourceDocument.AddImageAnnotation(redImage, new Rectangle(4, 6, 16, 16));
        string? imageKey = sourceDocument.Annotations[0].ImageKey;
        sourceDocument.AddAnnotation(new Annotation { Kind = AnnotationKind.Image, ImageKey = imageKey, X = 30, Y = 6, Width = 16, Height = 16 });
        sourceDocument.AddAnnotation(new Annotation { Kind = AnnotationKind.Rectangle, X = 3, Y = 3, Width = 10, Height = 10 });
        using var unselectedImage = new Bitmap(2, 2);
        sourceDocument.AddImageAnnotation(unselectedImage, new Rectangle(0, 0, 2, 2));
        Annotation[] selection = sourceDocument.Annotations.Take(3).ToArray();
        string path = AnnotationTemplateService.SaveToDirectory(folder.Path, "Mixed", sourceDocument, selection);
        AnnotationTemplateData loaded = AnnotationTemplateService.Load(path);

        Assert.Equal(3, loaded.Annotations.Count);
        Assert.Single(loaded.Images);
        Assert.Equal(loaded.Annotations[0].ImageKey, loaded.Annotations[1].ImageKey);

        using var baseImage = new Bitmap(100, 100, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(baseImage)) graphics.Clear(Color.White);
        using var target = new EditorDocument(baseImage);
        List<Annotation> scaled = loaded.Annotations
            .Select(annotation => AnnotationTemplateService.ScaleAndOffset(annotation, 2, 2, 0, 0)).ToList();
        List<Guid> ids = target.AddAnnotationsWithImages(scaled, loaded.Images);

        Assert.Equal(3, ids.Count);
        Assert.Equal(1, target.UndoDepth);
        string? insertedKey = target.Annotations[0].ImageKey;
        Assert.NotEqual(loaded.Annotations[0].ImageKey, insertedKey);
        Assert.Equal(insertedKey, target.Annotations[1].ImageKey);
        Assert.NotNull(target.GetImageBitmap(insertedKey));
        using (Bitmap rendered = target.Render())
            Assert.Equal(Color.Red.ToArgb(), rendered.GetPixel(35, 35).ToArgb());

        Assert.True(target.Undo());
        Assert.Empty(target.Annotations);
        Assert.True(target.Redo());
        Assert.Equal(3, target.Annotations.Count);
        using (Bitmap rendered = target.Render())
            Assert.Equal(Color.Red.ToArgb(), rendered.GetPixel(35, 35).ToArgb());

        string projectPath = System.IO.Path.Combine(folder.Path, "reopened.psync");
        ProjectFileService.Save(projectPath, target);
        using EditorDocument reopened = ProjectFileService.LoadDocument(projectPath);
        using Bitmap reopenedImage = reopened.Render();
        Assert.Equal(Color.Red.ToArgb(), reopenedImage.GetPixel(35, 35).ToArgb());
    }

    [Fact]
    public void ExistingVersionOneVectorTemplatesRemainReadable()
    {
        using var folder = new TemporaryFolder();
        string path = System.IO.Path.Combine(folder.Path, "legacy.pstemplate");
        using (var stream = File.Create(path))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "template.json", JsonSerializer.SerializeToUtf8Bytes(new
            {
                Format = "printsync-annotation-template", Version = 1, Name = "legacy",
                ReferenceWidth = 100, ReferenceHeight = 80,
                Annotations = new[] { new Annotation { Kind = AnnotationKind.Arrow, X = 2, Y = 3, Width = 40, Height = 20 } }
            }));
        }

        AnnotationTemplateData result = AnnotationTemplateService.Load(path);
        Assert.Single(result.Annotations);
        Assert.Empty(result.Images);
        Assert.Equal(AnnotationKind.Arrow, result.Annotations[0].Kind);
    }

    [Theory]
    [InlineData("unexpected-entry")]
    [InlineData("missing-image")]
    [InlineData("bad-png")]
    [InlineData("oversized-dimensions")]
    [InlineData("duplicate-image")]
    [InlineData("oversized-entry")]
    public void RejectsMalformedOrUnsafeImageTemplates(string corruption)
    {
        using var folder = new TemporaryFolder();
        string path = System.IO.Path.Combine(folder.Path, "invalid.pstemplate");
        Guid imageId = Guid.Parse("aabbccdd-eeff-1234-5678-90abcdefabcd");
        byte[] png = MakePng(Color.Red);
        if (corruption == "bad-png") png[0] = 0;
        if (corruption == "oversized-dimensions")
            BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16, 4), 50000);

        using (var stream = File.Create(path))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            WriteEntry(zip, "template.json", JsonSerializer.SerializeToUtf8Bytes(new
            {
                Format = "printsync-annotation-template", Version = 2, Name = "invalid",
                ReferenceWidth = 100, ReferenceHeight = 100,
                Annotations = new[] { new Annotation { Kind = AnnotationKind.Image, ImageKey = imageId.ToString("D"), Width = 10, Height = 10 } }
            }));
            if (corruption == "unexpected-entry") WriteEntry(zip, "../outside.png", png);
            else if (corruption == "duplicate-image")
            {
                WriteEntry(zip, $"images/{imageId:D}.png", png);
                WriteEntry(zip, $"images/{imageId.ToString("D").ToUpperInvariant()}.png", png);
            }
            else if (corruption == "oversized-entry")
            {
                using Stream output = zip.CreateEntry($"images/{imageId:D}.png", CompressionLevel.Fastest).Open();
                byte[] chunk = new byte[1024 * 1024];
                for (int i = 0; i < 26; i++) output.Write(chunk);
            }
            else if (corruption != "missing-image") WriteEntry(zip, $"images/{imageId:D}.png", png);
        }

        Assert.Throws<InvalidDataException>(() => AnnotationTemplateService.Load(path));
    }

    [Fact]
    public void FailedSaveDoesNotReplaceAnExistingTemplate()
    {
        using var folder = new TemporaryFolder();
        var original = new[] { new Annotation { Kind = AnnotationKind.Rectangle, Width = 10, Height = 10 } };
        string path = AnnotationTemplateService.SaveToDirectory(folder.Path, "Existing", 30, 30, original, new Dictionary<string, byte[]>());
        byte[] before = File.ReadAllBytes(path);
        string key = Guid.NewGuid().ToString("N");
        var image = new[] { new Annotation { Kind = AnnotationKind.Image, ImageKey = key, Width = 10, Height = 10 } };

        Assert.Throws<InvalidDataException>(() => AnnotationTemplateService.SaveToDirectory(
            folder.Path, "Existing", 30, 30, image, new Dictionary<string, byte[]> { [key] = [0, 1, 2] }));

        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(AnnotationKind.Rectangle, AnnotationTemplateService.Load(path).Annotations[0].Kind);
    }

    [Fact]
    public void MissingImageDuringInsertionLeavesDocumentUnchanged()
    {
        using var source = new Bitmap(30, 30);
        using var document = new EditorDocument(source);
        var annotation = new Annotation { Kind = AnnotationKind.Image, ImageKey = Guid.NewGuid().ToString("D"), Width = 10, Height = 10 };
        Assert.Throws<InvalidDataException>(() => document.AddAnnotationsWithImages([annotation], new Dictionary<string, byte[]>()));
        Assert.Empty(document.Annotations);
        Assert.False(document.CanUndo);
    }

    private static byte[] MakePng(Color color)
    {
        using var image = new Bitmap(8, 8, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(image)) graphics.Clear(color);
        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] bytes)
    {
        using Stream output = zip.CreateEntry(name).Open();
        output.Write(bytes, 0, bytes.Length);
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PrintSync-M14-" + Guid.NewGuid().ToString("N"));

        public TemporaryFolder() => Directory.CreateDirectory(Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
