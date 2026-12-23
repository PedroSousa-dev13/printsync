using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using PrintSync.Services;
using PrintSync.Services.Editor;

namespace PrintSync.Tests;

public class PngSanitizerTests
{
    [Fact]
    public void Strip_RemovesAncillaryTextChunkAndKeepsImageReadable()
    {
        byte[] png = MakePng(12, 8);
        byte[] withText = InjectChunk(png, "tEXt", Encoding.ASCII.GetBytes("Comment\0secret"));
        byte[] withTime = InjectChunk(withText, "tIME", new byte[] { 0x07, 0xEA, 12, 23, 1, 2, 3 });

        byte[] stripped = PngSanitizer.Strip(withTime);

        string ascii = Encoding.ASCII.GetString(stripped);
        Assert.DoesNotContain("tEXt", ascii);
        Assert.DoesNotContain("tIME", ascii);
        Assert.Contains("IHDR", ascii);
        Assert.Contains("IDAT", ascii);
        Assert.Contains("IEND", ascii);

        using var ms = new MemoryStream(stripped);
        using var decoded = new Bitmap(ms);
        Assert.Equal(12, decoded.Width);
        Assert.Equal(8, decoded.Height);
    }

    [Fact]
    public void Strip_IgnoresNonPngInput()
    {
        byte[] garbage = [1, 2, 3, 4, 5];
        Assert.Same(garbage, PngSanitizer.Strip(garbage));
    }

    [Fact]
    public void ScreenCaptureToPng_ProducesOnlyCriticalChunks()
    {
        using var bmp = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        byte[] png = ScreenCapture.ToPng(bmp);
        var chunks = ReadChunkTypes(png);
        Assert.All(chunks, type => Assert.True((type[0] & 0x20) == 0 || type == "tRNS", $"Unexpected ancillary chunk {type}"));
    }

    private static byte[] MakePng(int w, int h)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.White);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private static byte[] InjectChunk(byte[] png, string type, byte[] data)
    {
        int iend = png.Length - 12;
        using var ms = new MemoryStream();
        ms.Write(png, 0, iend);
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        ms.Write(len);
        ms.Write(Encoding.ASCII.GetBytes(type));
        ms.Write(data);
        ms.Write(new byte[4]); // CRC placeholder; the sanitizer drops this chunk anyway
        ms.Write(png, iend, 12);
        return ms.ToArray();
    }

    private static List<string> ReadChunkTypes(byte[] png)
    {
        var list = new List<string>();
        int pos = 8;
        while (pos + 12 <= png.Length)
        {
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(pos, 4));
            string type = Encoding.ASCII.GetString(png, pos + 4, 4);
            list.Add(type);
            pos += 12 + len;
        }
        return list;
    }
}

public class EditorDocumentTests
{
    private static byte[] MakePng(int w, int h, Color fill)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(fill);
        return ScreenCapture.ToPng(bmp);
    }

    private static bool IsRed(Color c) => c.R > 180 && c.G < 100 && c.B < 100;
    private static bool IsWhite(Color c) => c.R > 230 && c.G > 230 && c.B > 230;

    [Fact]
    public void Render_WithoutAnnotations_KeepsImageUntouched()
    {
        using var doc = new EditorDocument(MakePng(30, 20, Color.White));

        using var rendered = doc.Render();

        Assert.Equal(30, rendered.Width);
        Assert.Equal(20, rendered.Height);
        Assert.True(IsWhite(rendered.GetPixel(15, 10)));
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void Rectangle_DrawsOutline_AndUndoRestores()
    {
        using var doc = new EditorDocument(MakePng(100, 80, Color.White));
        doc.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 50, Height = 40, Color = "#FF5C5C", StrokeWidth = 3
        });

        using (var rendered = doc.Render())
        {
            Assert.True(IsRed(rendered.GetPixel(10, 25)));
            Assert.True(IsWhite(rendered.GetPixel(30, 25)));
        }

        Assert.True(doc.CanUndo);
        Assert.True(doc.Undo());
        Assert.False(doc.CanUndo);
        using var undone = doc.Render();
        Assert.True(IsWhite(undone.GetPixel(10, 25)));
    }

    [Fact]
    public void Blackout_FillsRegionWithSolidBlack()
    {
        using var doc = new EditorDocument(MakePng(60, 60, Color.White));
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Blackout, X = 15, Y = 15, Width = 20, Height = 20 });

        using var rendered = doc.Render();

        Assert.Equal(Color.Black.ToArgb(), rendered.GetPixel(25, 25).ToArgb());
        Assert.True(IsWhite(rendered.GetPixel(5, 5)));
    }

    [Fact]
    public void Pixelate_AveragesBlocksInsideRegion_AndLeavesOutsideUntouched()
    {
        using var baseBmp = new Bitmap(100, 100, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(baseBmp))
        {
            g.Clear(Color.Blue);
            g.FillRectangle(Brushes.Red, 0, 0, 50, 100);
        }
        byte[] png = ScreenCapture.ToPng(baseBmp);
        using var doc = new EditorDocument(png);
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Pixelate, X = 0, Y = 0, Width = 60, Height = 60 });

        using var rendered = doc.Render();

        // 48..55 is one 8px block straddling the red/blue boundary at x=50.
        Color a = rendered.GetPixel(48, 10);
        Color b = rendered.GetPixel(55, 10);
        Assert.Equal(a.ToArgb(), b.ToArgb()); // same block -> identical blended colour
        Assert.False(IsRed(a));
        Assert.True(a.B > 100 && a.R > 50);
        Assert.Equal(Color.Blue.ToArgb(), rendered.GetPixel(85, 85).ToArgb()); // outside region
    }

    [Fact]
    public void Blur_SoftensEdgesInsideRegion_AndLeavesOutsideUntouched()
    {
        using var baseBmp = new Bitmap(80, 80, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(baseBmp))
        {
            g.Clear(Color.Black);
            g.FillRectangle(Brushes.White, 40, 0, 40, 80);
        }
        byte[] png = ScreenCapture.ToPng(baseBmp);
        using var doc = new EditorDocument(png);
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Blur, X = 10, Y = 10, Width = 60, Height = 60 });

        using var rendered = doc.Render();

        Color boundary = rendered.GetPixel(40, 40);
        Assert.InRange(boundary.R, 30, 225); // blended across the black/white edge
        Assert.Equal(Color.Black.ToArgb(), rendered.GetPixel(2, 2).ToArgb());   // outside region
        Assert.Equal(Color.White.ToArgb(), rendered.GetPixel(78, 78).ToArgb()); // outside region
    }

    [Fact]
    public void Crop_ResizesImageAndShiftsAnnotations_AndUndoRestores()
    {
        using var doc = new EditorDocument(MakePng(100, 80, Color.White));
        doc.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Rectangle, X = 20, Y = 20, Width = 30, Height = 20, Color = "#FF5C5C", StrokeWidth = 3
        });

        Assert.True(doc.Crop(10, 10, 60, 50));

        Assert.Equal(60, doc.Width);
        Assert.Equal(50, doc.Height);
        Annotation shifted = Assert.Single(doc.Annotations);
        Assert.Equal(10, shifted.X);
        Assert.Equal(10, shifted.Y);
        using (var cropped = doc.Render())
            Assert.True(IsRed(cropped.GetPixel(10, 20)));

        Assert.True(doc.Undo());
        Assert.Equal(100, doc.Width);
        Assert.Equal(80, doc.Height);
        Assert.Equal(20, Assert.Single(doc.Annotations).X);
    }

    [Fact]
    public void Crop_ToWholeImageIsNoOp()
    {
        using var doc = new EditorDocument(MakePng(40, 40, Color.White));

        Assert.False(doc.Crop(0, 0, 40, 40));
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void Text_RendersColouredPixels()
    {
        using var doc = new EditorDocument(MakePng(160, 60, Color.White));
        doc.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Text, X = 10, Y = 10, Text = "PrintSync", Color = "#FF5C5C", FontSize = 24
        });

        using var rendered = doc.Render();

        bool foundRed = false;
        for (int y = 0; y < 50 && !foundRed; y++)
        for (int x = 0; x < 150 && !foundRed; x++)
            if (IsRed(rendered.GetPixel(x, y))) foundRed = true;
        Assert.True(foundRed);
    }

    [Fact]
    public void Arrow_DrawsShaftAndHead()
    {
        using var doc = new EditorDocument(MakePng(120, 60, Color.White));
        doc.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Arrow, X = 10, Y = 30, Width = 90, Height = 0, Color = "#FF5C5C", StrokeWidth = 4
        });

        using var rendered = doc.Render();

        Assert.True(IsRed(rendered.GetPixel(50, 30)));
        Assert.True(IsRed(rendered.GetPixel(88, 30)));
        Assert.True(IsWhite(rendered.GetPixel(50, 55)));
    }

    [Fact]
    public void Undo_MultipleSteps_RevertsInOrder()
    {
        using var doc = new EditorDocument(MakePng(60, 60, Color.White));
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Blackout, X = 0, Y = 0, Width = 20, Height = 20 });
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Blackout, X = 30, Y = 30, Width = 20, Height = 20 });

        Assert.True(doc.Undo());
        using (var afterOne = doc.Render())
        {
            Assert.Equal(Color.Black.ToArgb(), afterOne.GetPixel(10, 10).ToArgb());
            Assert.True(IsWhite(afterOne.GetPixel(40, 40)));
        }
        Assert.True(doc.Undo());
        Assert.False(doc.Undo());
        using var empty = doc.Render();
        Assert.True(IsWhite(empty.GetPixel(10, 10)));
    }

    [Fact]
    public void Redo_RestoresUndoneEdit_AndIsClearedByNewEdit()
    {
        using var doc = new EditorDocument(MakePng(60, 60, Color.White));
        Assert.False(doc.CanRedo);
        Assert.False(doc.Redo());

        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Blackout, X = 0, Y = 0, Width = 20, Height = 20 });
        Assert.True(doc.Undo());
        Assert.True(doc.CanRedo);
        Assert.True(doc.Redo());
        Assert.False(doc.CanRedo);
        using (var redone = doc.Render())
            Assert.Equal(Color.Black.ToArgb(), redone.GetPixel(10, 10).ToArgb());

        Assert.True(doc.Undo());
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Blackout, X = 30, Y = 30, Width = 20, Height = 20 });
        Assert.False(doc.CanRedo);
        Assert.False(doc.Redo());
    }

    [Fact]
    public void Highlight_TintsRegionWithoutHidingBackground()
    {
        using var doc = new EditorDocument(MakePng(60, 60, Color.White));
        doc.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Highlight, X = 10, Y = 10, Width = 30, Height = 30, Color = "#FFFF00"
        });

        using var rendered = doc.Render();
        Color inside = rendered.GetPixel(25, 25);
        Assert.True(inside.R > 230 && inside.G > 230 && inside.B < 230 && inside.B > 80,
            $"Expected translucent yellow tint, got {inside}");
        Assert.True(IsWhite(rendered.GetPixel(5, 5)));
        Assert.True(new Annotation { Kind = AnnotationKind.Highlight }.IsRegionLike);
    }
}
