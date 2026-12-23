using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using PrintSync.Services;
using PrintSync.Services.Editor;
using Xunit;
using Color = System.Drawing.Color;
using PointF = System.Drawing.PointF;
using Rectangle = System.Drawing.Rectangle;

namespace PrintSync.Tests;

public sealed class M13ColorParserTests
{
    [Fact]
    public void Parses_RRGGBB_WithAlpha255()
    {
        Assert.True(ColorParser.TryParse("#E8D8A6", out Color c));
        Assert.Equal(255, c.A);
        Assert.Equal(0xE8, c.R);
        Assert.Equal(0xD8, c.G);
        Assert.Equal(0xA6, c.B);
    }

    [Theory]
    [InlineData("00FF8800", 0)]
    [InlineData("#80FF8800", 128)]
    [InlineData("FF112233", 255)]
    [InlineData("0x40AABBCC", 64)]
    [InlineData("aabbcc", 255)]
    public void Parses_EightOrSixDigits_AndPrefixes(string hex, int expectedAlpha)
    {
        Assert.True(ColorParser.TryParse(hex, out Color c));
        Assert.Equal(expectedAlpha, c.A);
    }

    [Fact]
    public void EightDigitFormat_TreatsFirstPairAsAlpha_NotRed()
    {
        Color c = ColorParser.Parse("#80FF0000");
        Assert.Equal(128, c.A);
        Assert.Equal(255, c.R);
        Assert.Equal(0, c.G);
        Assert.Equal(0, c.B);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#GGGGGG")]
    [InlineData("#123456789")]
    [InlineData("not-a-color-at-all-xyz")]
    public void InvalidInput_ReturnsFallbackWithoutThrowing(string? input)
    {
        Color fallback = Color.FromArgb(12, 34, 56);
        Assert.False(ColorParser.TryParse(input, out _));
        Assert.Equal(fallback, ColorParser.Parse(input, fallback));
        Assert.Equal(ColorParser.DefaultColor, ColorParser.Parse(input));
    }

    [Fact]
    public void ToHex_RoundTripsBothFormats()
    {
        Color c = Color.FromArgb(0x33, 0xAA, 0x55, 0xEE);
        Assert.Equal("#80AA55EE", ColorParser.ToHex(Color.FromArgb(128, 170, 85, 238), includeAlpha: true));
        Assert.Equal("#AA55EE", ColorParser.ToHex(c, includeAlpha: false));
        Assert.Equal(c, ColorParser.Parse(ColorParser.ToHex(c, includeAlpha: true)));
        Assert.Equal(Color.FromArgb(255, c), ColorParser.Parse(ColorParser.ToHexAuto(Color.FromArgb(255, c))));
        Assert.Equal(c, ColorParser.Parse(ColorParser.ToHexAuto(c)));
    }

    [Fact]
    public void NamedColorsAndWithAlphaAndContrast_Work()
    {
        Assert.True(ColorParser.TryParse("Red", out Color red));
        Assert.Equal(255, red.R);
        Assert.Equal(Color.FromArgb(0, red.R, red.G, red.B), ColorParser.WithAlpha(red, 0));
        Assert.Equal(255, ColorParser.WithAlpha(red, 999).A);
        Assert.True(ColorParser.Luminance(Color.White) > 250);
        Assert.True(ColorParser.Luminance(Color.Black) < 1);
        Assert.Equal(Color.White, ColorParser.ContrastTextColor(Color.Black));
        Assert.Equal(Color.Black, ColorParser.ContrastTextColor(Color.White));
        // Boundary around 140: L = 0.299R for pure red
        Assert.Equal(Color.White, ColorParser.ContrastTextColor(Color.FromArgb(200, 0, 0))); // L = 59.8
        Assert.Equal(Color.Black, ColorParser.ContrastTextColor(Color.FromArgb(200, 200, 200))); // L = 200
    }
}

public sealed class M13EditorDocumentTests
{
    private static EditorDocument NewDoc(int w = 200, int h = 160)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.White);
        return new EditorDocument(bmp);
    }

    private static void AssertWhite(Bitmap bmp, int x, int y)
    {
        Assert.Equal(Color.White.ToArgb(), bmp.GetPixel(x, y).ToArgb());
    }

    [Fact]
    public void Enum_OriginalNineKindsKeepTheirNumericValues()
    {
        Assert.Equal(0, (int)AnnotationKind.Rectangle);
        Assert.Equal(1, (int)AnnotationKind.Ellipse);
        Assert.Equal(2, (int)AnnotationKind.Line);
        Assert.Equal(3, (int)AnnotationKind.Arrow);
        Assert.Equal(4, (int)AnnotationKind.Text);
        Assert.Equal(5, (int)AnnotationKind.Highlight);
        Assert.Equal(6, (int)AnnotationKind.Blur);
        Assert.Equal(7, (int)AnnotationKind.Pixelate);
        Assert.Equal(8, (int)AnnotationKind.Blackout);
        Assert.True(Enum.IsDefined(AnnotationKind.Freehand));
        Assert.True(Enum.IsDefined(AnnotationKind.SpeechBubble));
        Assert.True(Enum.IsDefined(AnnotationKind.StepLabel));
        Assert.True(Enum.IsDefined(AnnotationKind.Image));
    }

    [Fact]
    public void AnnotationDefaults_MatchSpec()
    {
        var a = new Annotation { Kind = AnnotationKind.Rectangle };
        Assert.Equal("#E8D8A6", a.Color);
        Assert.Equal(4, a.StrokeWidth);
        Assert.Equal("", a.Text);
        Assert.Equal(28f, a.FontSize);
        Assert.False(a.ShowTextBackground);
        Assert.Equal("Auto", a.ArrowHeadStyle);
        Assert.NotEqual(Guid.Empty, a.Id);
    }

    [Fact]
    public void MoveAnnotations_ShiftsBoxesLinesPointsAndTail()
    {
        using var doc = NewDoc();
        var line = new Annotation { Kind = AnnotationKind.Line, X = 10, Y = 20, Width = -30, Height = 40 };
        var fh = new Annotation { Kind = AnnotationKind.Freehand, Points = [new PointFData(5, 6), new PointFData(15, 16)] };
        var bubble = new Annotation { Kind = AnnotationKind.SpeechBubble, X = 20, Y = 20, Width = 60, Height = 40, TailPoint = new PointFData(40, 80) };
        doc.AddAnnotation(line);
        doc.AddAnnotation(fh);
        doc.AddAnnotation(bubble);
        var ids = doc.Annotations.Select(a => a.Id).ToList();

        Assert.True(doc.MoveAnnotations(ids, 7, -3));
        var l = doc.Annotations[0];
        Assert.Equal(17, l.X);
        Assert.Equal(17, l.Y);
        Assert.Equal(-30, l.Width);
        Assert.Equal(40, l.Height);
        Assert.Equal(12, doc.Annotations[1].Points![0].X);
        Assert.Equal(47f, doc.Annotations[2].TailPoint.GetValueOrDefault().X);
        Assert.Equal(77f, doc.Annotations[2].TailPoint.GetValueOrDefault().Y);

        // Unknown-only id list is a no-op (no undo entry created).
        int depth = doc.UndoDepth;
        Assert.False(doc.MoveAnnotations([Guid.NewGuid()], 5, 5));
        Assert.Equal(depth, doc.UndoDepth);
    }

    [Fact]
    public void ResizeAnnotation_KeepAspectPreservesRatio_AndScalesPointsAndTail()
    {
        using var doc = NewDoc();
        var rect = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 100, Height = 50 };
        doc.AddAnnotation(rect);
        Assert.True(doc.ResizeAnnotation(rect.Id, new Rectangle(20, 30, 200, 999), keepAspect: true));
        var r = doc.Annotations[0];
        Assert.Equal(200, r.Width);
        Assert.Equal(100, r.Height);
        Assert.Equal(20, r.X);

        // Without keepAspect, requested height is used.
        Assert.True(doc.ResizeAnnotation(rect.Id, new Rectangle(20, 30, 200, 70), keepAspect: false));
        Assert.Equal(70, doc.Annotations[0].Height);

        // Line resize preserves negative endpoint direction.
        var line = new Annotation { Kind = AnnotationKind.Line, X = 50, Y = 50, Width = -20, Height = 30 };
        doc.AddAnnotation(line);
        doc.ResizeAnnotation(line.Id, new Rectangle(40, 60, 80, 90));
        var resizedLine = doc.Annotations.Last();
        Assert.Equal(-80, resizedLine.Width); // negative Width direction preserved
        Assert.Equal(90, resizedLine.Height); // positive Height direction preserved
        Assert.Equal(40, resizedLine.X);
    }

    [Fact]
    public void MoveLineEndpoint_KeepsOppositeEndpointFixed()
    {
        using var doc = NewDoc();
        var line = new Annotation { Kind = AnnotationKind.Arrow, X = 10, Y = 15, Width = 50, Height = 20 };
        doc.AddAnnotation(line);
        Assert.True(doc.MoveLineEndpoint(line.Id, moveStart: true, 40, 60));
        var a = doc.Annotations[0];
        Assert.Equal(40, a.X);
        Assert.Equal(60, a.Y);
        Assert.Equal(60, a.X + a.Width); // old end X = 10 + 50 = 60
        Assert.Equal(35, a.Y + a.Height); // old end Y = 15 + 20 = 35

        Assert.True(doc.MoveLineEndpoint(line.Id, moveStart: false, 120, 90));
        a = doc.Annotations[0];
        Assert.Equal(40, a.X);
        Assert.Equal(60, a.Y);
        Assert.Equal(120, a.X + a.Width);
        Assert.Equal(90, a.Y + a.Height);

        Assert.False(doc.MoveLineEndpoint(line.Id, moveStart: false, 120, 90));
        Assert.False(doc.MoveLineEndpoint(line.Id, moveStart: true, 40, 60));
    }

    [Fact]
    public void Rotate_LineRotatesEndpointsAroundMidpointPreservingLength()
    {
        using var doc = NewDoc();
        var line = new Annotation { Kind = AnnotationKind.Line, X = 20, Y = 50, Width = 80, Height = 0 };
        doc.AddAnnotation(line);
        Assert.True(doc.RotateAnnotations([line.Id], 90));
        var r = doc.Annotations[0];
        double midX = r.X + r.Width / 2.0, midY = r.Y + r.Height / 2.0;
        Assert.Equal(60.0, midX, 1.0);
        Assert.Equal(50.0, midY, 1.0);
        Assert.Equal(80.0, Math.Sqrt(r.Width * r.Width + r.Height * r.Height), 0.1);
        Assert.Equal(0.0, r.RotationAngle); // physically baked into endpoints
    }

    [Fact]
    public void Rotate_RectangleAccumulatesNormalizedAngleAndSetRotationNormalizes()
    {
        using var doc = NewDoc();
        var rect = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 40, Height = 30 };
        doc.AddAnnotation(rect);
        doc.RotateAnnotations([rect.Id], 350);
        Assert.Equal(350, doc.Annotations[0].RotationAngle, 3);
        doc.RotateAnnotations([rect.Id], 25);
        Assert.Equal(15, doc.Annotations[0].RotationAngle, 3);
        Assert.True(doc.SetRotation(rect.Id, 725));
        Assert.Equal(5, doc.Annotations[0].RotationAngle, 3);
        Assert.False(doc.SetRotation(rect.Id, 5));
    }

    [Fact]
    public void Delete_RemovesOnlyRequestedIds_AndUndoRestores()
    {
        using var doc = NewDoc();
        var a = new Annotation { Kind = AnnotationKind.Rectangle, Width = 10, Height = 10 };
        var b = new Annotation { Kind = AnnotationKind.Ellipse, Width = 10, Height = 10 };
        var c = new Annotation { Kind = AnnotationKind.Text, Text = "x" };
        doc.AddAnnotation(a); doc.AddAnnotation(b); doc.AddAnnotation(c);

        Assert.Equal(1, doc.DeleteAnnotations([b.Id]));
        Assert.Equal(2, doc.Annotations.Count);
        Assert.DoesNotContain(doc.Annotations, x => x.Id == b.Id);
        Assert.True(doc.Undo());
        Assert.Equal(3, doc.Annotations.Count);
        Assert.Equal(0, doc.DeleteAnnotations([Guid.NewGuid()]));
    }

    [Fact]
    public void Duplicate_CreatesNewIdsOffsetsAndAppendsOnTop()
    {
        using var doc = NewDoc();
        var a = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 40, Height = 30 };
        var b = new Annotation { Kind = AnnotationKind.Rectangle, X = 70, Y = 10, Width = 40, Height = 30 };
        doc.AddAnnotation(a); doc.AddAnnotation(b);

        var newIds = doc.DuplicateAnnotations([a.Id, b.Id], offset: 25);
        Assert.Equal(2, newIds.Count);
        Assert.Equal(4, doc.Annotations.Count);
        Assert.Equal(newIds[0], doc.Annotations[2].Id);
        Assert.Equal(newIds[1], doc.Annotations[3].Id);
        Assert.Equal(35, doc.Annotations[2].X);
        Assert.Equal(95, doc.Annotations[3].X);
        Assert.DoesNotContain(doc.Annotations, x => x.Id == a.Id && ReferenceEquals(x, doc.Annotations[2]));
        Assert.True(doc.Undo());
        Assert.Equal(2, doc.Annotations.Count);
    }

    [Fact]
    public void ZOrder_HomeEndPgUpPgDnOperationsAndRenderOrder()
    {
        using var doc = NewDoc(100, 100);
        // Three overlapping rectangles painted in list order: Red (bottom), Green, Blue (top).
        var r = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 60, Height = 60, Color = "#FFFF0000", StrokeWidth = 1, FillColor = "#FFFF0000" };
        var g = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 60, Height = 60, Color = "#FF00FF00", StrokeWidth = 1, FillColor = "#FF00FF00" };
        var b = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 60, Height = 60, Color = "#FF0000FF", StrokeWidth = 1, FillColor = "#FF0000FF" };
        doc.AddAnnotation(r); doc.AddAnnotation(g); doc.AddAnnotation(b);

        using (var rendered = doc.Render())
            Assert.True(rendered.GetPixel(40, 40).B > 200); // Blue on top

        Assert.True(doc.SendToBack([b.Id])); // Blue to bottom -> Green on top
        Assert.Equal(b.Id, doc.Annotations[0].Id);
        using (var rendered = doc.Render())
            Assert.True(rendered.GetPixel(40, 40).G > 150);

        Assert.True(doc.BringToFront([r.Id])); // Red to front
        Assert.Equal(r.Id, doc.Annotations.Last().Id);
        using (var rendered = doc.Render())
            Assert.True(rendered.GetPixel(40, 40).R > 200);

        Assert.False(doc.BringToFront([r.Id])); // already front -> no-op
    }

    [Fact]
    public void ZOrder_MultiSelectRelativeOrderPreservedOnForwardAndBackward()
    {
        using var doc = NewDoc();
        var ids = new Guid[5];
        for (int i = 0; i < 5; i++)
        {
            var a = new Annotation { Kind = AnnotationKind.Rectangle, X = i * 10, Width = 5, Height = 5 };
            doc.AddAnnotation(a);
            ids[i] = doc.Annotations[i].Id;
        }
        Assert.True(doc.BringForward([ids[1]]));
        Assert.Equal([ids[0], ids[2], ids[1], ids[3], ids[4]], doc.Annotations.Select(a => a.Id).ToArray());
        Assert.True(doc.SendBackward([ids[1]]));
        Assert.Equal([ids[0], ids[1], ids[2], ids[3], ids[4]], doc.Annotations.Select(a => a.Id).ToArray());

        // Multi-select BringForward preserves relative order of moved items.
        Assert.True(doc.BringForward([ids[0], ids[2]]));
        var order = doc.Annotations.Select(a => a.Id).ToArray();
        Assert.Equal(5, order.Length);
        Assert.True(Array.IndexOf(order, ids[0]) < Array.IndexOf(order, ids[2]));
    }

    [Fact]
    public void Transaction_DragWithManyMovesProducesSingleUndoStep_AndNetZeroAddsNone()
    {
        using var doc = NewDoc();
        var rect = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 40, Height = 30 };
        doc.AddAnnotation(rect);
        int baseDepth = doc.UndoDepth;

        doc.BeginTransaction();
        for (int i = 1; i <= 50; i++) doc.MoveAnnotations([rect.Id], 1, 2);
        Assert.True(doc.InTransaction);
        Assert.Equal(baseDepth, doc.UndoDepth); // nothing pushed until commit
        doc.CommitTransaction();
        Assert.Equal(baseDepth + 1, doc.UndoDepth);
        Assert.Equal(60, doc.Annotations[0].X);
        Assert.True(doc.Undo());
        Assert.Equal(10, doc.Annotations[0].X);

        // Net-zero transaction (move out and back) must not push undo nor clear redo.
        Assert.True(doc.Redo());
        Assert.True(doc.CanRedo || doc.CanUndo);
        int depthBefore = doc.UndoDepth;
        doc.BeginTransaction();
        doc.MoveAnnotations([rect.Id], 15, 0);
        doc.MoveAnnotations([rect.Id], -15, 0);
        doc.CommitTransaction();
        Assert.Equal(depthBefore, doc.UndoDepth);
    }

    [Fact]
    public void Transaction_CancelRevertsWithoutUndo_AndRedoSurvivesNoOpTransaction()
    {
        using var doc = NewDoc();
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Rectangle, Width = 20, Height = 20 });
        int depthBefore = doc.UndoDepth;
        doc.BeginTransaction();
        doc.MoveAnnotations([doc.Annotations[0].Id], 100, 100);
        Assert.Equal(100, doc.Annotations[0].X);
        doc.CancelTransaction();
        Assert.False(doc.InTransaction);
        Assert.Equal(0, doc.Annotations[0].X);
        Assert.Equal(depthBefore, doc.UndoDepth); // cancelled transaction added zero undo entries

        // Redo preserved across no-op transaction
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Ellipse, Width = 10, Height = 10 });
        Assert.True(doc.Undo());
        Assert.True(doc.CanRedo);
        doc.BeginTransaction();
        doc.CommitTransaction();
        Assert.True(doc.CanRedo);
        Assert.True(doc.Redo());
    }

    [Fact]
    public void UndoLimit_NeverExceeds50Snapshots()
    {
        using var doc = NewDoc();
        var r = new Annotation { Kind = AnnotationKind.Rectangle, Width = 20, Height = 20 };
        doc.AddAnnotation(r);
        for (int i = 0; i < 120; i++)
            doc.UpdateAnnotation(r.Id, a => a with { StrokeWidth = 1 + (i % 20) });
        Assert.Equal(EditorDocument.MaxUndoDepth, 50);
        Assert.True(doc.UndoDepth <= 50);
        int undos = 0;
        while (doc.Undo()) undos++;
        Assert.Equal(50, undos);
        Assert.True(doc.LiveOwnedBaseCount <= 2); // base bitmaps pruned alongside evicted snapshots
    }

    [Fact]
    public void Dirty_ComparedStructurallyAfterUndoAndTransaction()
    {
        using var doc = NewDoc();
        var fh = new Annotation
        {
            Kind = AnnotationKind.Freehand,
            Points = [new PointFData(10, 10), new PointFData(20, 20), new PointFData(30, 10)]
        };
        doc.AddAnnotation(fh);
        doc.MarkClean();
        Assert.False(doc.IsDirty);

        var pts = doc.Annotations[0].Points!;
        var reversed = pts.Reverse().ToArray();
        doc.UpdateAnnotation(fh.Id, a => a with { Points = reversed });
        Assert.True(doc.IsDirty); // Points sequence equality matters even with same set
        Assert.True(doc.Undo());
        Assert.False(doc.IsDirty);

        doc.BeginTransaction();
        doc.MoveAnnotations([fh.Id], 5, 5);
        Assert.True(doc.IsDirty);
        doc.CancelTransaction();
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void BaseOperations_PruningKeepsReferencedSnapshotsRenderable()
    {
        using var doc = NewDoc(64, 64);
        int cleanOwned = doc.LiveOwnedBaseCount;
        for (int i = 0; i < 70; i++)
            Assert.True(doc.RotateBase90(i % 2 == 0));
        // All 70 rotations are in undo history (last 50 kept) — referenced bases must NOT be disposed.
        Assert.True(doc.LiveOwnedBaseCount >= 1);
        for (int i = 0; i < 60; i++)
        {
            if (!doc.Undo()) break;
            using var bmp = doc.Render(); // must not throw ObjectDisposedException
            Assert.Equal(64, bmp.Width);
        }
        // Redo stack legitimately holds up to 50 distinct base snapshots; all unreferenced ones were pruned.
        Assert.True(doc.LiveOwnedBaseCount <= EditorDocument.MaxUndoDepth + 2);
        // A single new mutation clears Redo and releases all redo-only base bitmaps.
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Rectangle, Width = 5, Height = 5 });
        Assert.True(doc.LiveOwnedBaseCount <= 5);
    }

    [Fact]
    public void UpdateAnnotation_EqualValueProducesNoUndoOrDirty()
    {
        using var doc = NewDoc();
        var r = new Annotation { Kind = AnnotationKind.Rectangle, Width = 20, Height = 20, StrokeWidth = 4 };
        doc.AddAnnotation(r);
        doc.MarkClean();
        int depth = doc.UndoDepth;
        Assert.False(doc.UpdateAnnotation(r.Id, a => a with { StrokeWidth = a.StrokeWidth }));
        Assert.Equal(depth, doc.UndoDepth);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void FreehandAndLineCropClampsPointsAndKeepsGeometry()
    {
        using var doc = NewDoc(200, 200);
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Freehand, Points = [new PointFData(10, 30), new PointFData(50, 50), new PointFData(90, 80), new PointFData(190, 190)] });
        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Freehand, Points = [new PointFData(190, 190), new PointFData(195, 195)] }); // entirely outside crop
        Assert.True(doc.Crop(20, 20, 100, 100));
        Assert.Single(doc.Annotations);
        Assert.Equal(2, doc.Annotations[0].Points!.Count);
        Assert.Equal(30, doc.Annotations[0].Points![0].X);
        Assert.Equal(30, doc.Annotations[0].Points![0].Y);
        Assert.Equal(70, doc.Annotations[0].Points![1].X);
        Assert.Equal(60, doc.Annotations[0].Points![1].Y);
        Assert.Equal(30, doc.Annotations[0].X);
        Assert.Equal(30, doc.Annotations[0].Y);
    }

    // ----- Rendering pixel tests -----

    [Fact]
    public void TextBackground_OffByDefaultLeavesPaddingPixelUntouched_OnWhenEnabled()
    {
        using var doc = NewDoc(300, 200);
        var t = new Annotation
        {
            Kind = AnnotationKind.Text, X = 40, Y = 40, Text = "Hello M13", FontSize = 28,
            Color = "#FFFFFFFF", ShowTextBackground = false, TextBackgroundColor = "#FF112233"
        };
        doc.AddAnnotation(t);
        using (var bmp = doc.Render())
        {
            AssertWhite(bmp, 38, 42); // base stays white
        }
        doc.UpdateAnnotation(t.Id, a => a with { ShowTextBackground = true });
        using (var bmp = doc.Render())
        {
            Color bg = bmp.GetPixel(38, 42);
            Assert.Equal(17, bg.R);
            Assert.Equal(34, bg.G);
            Assert.Equal(51, bg.B);
        }
    }

    [Fact]
    public void ArrowHeads_LineAutoHasNoHead_BothDrawsBothHeads()
    {
        // Horizontal line from (50,100) to (200,100), length 150, headLen = max(stroke*4.5,14)
        using var doc = NewDoc(260, 200);
        var line = new Annotation { Kind = AnnotationKind.Line, X = 50, Y = 100, Width = 150, Height = 0, StrokeWidth = 4, Color = "#FF000000", ArrowHeadStyle = "Auto" };
        doc.AddAnnotation(line);
        // A wing point above the start endpoint (~10px along shaft, 4px perpendicular) is only
        // painted when the Start head exists; it is clear of the 4px-wide shaft (y in [98..102]).
        int wingX = 60, wingY = 96;

        using (var noHead = doc.Render())
            AssertWhite(noHead, wingX, wingY);

        doc.UpdateAnnotation(line.Id, a => a with { ArrowHeadStyle = "Both" });
        using (var both = doc.Render())
        {
            Assert.Equal(0, both.GetPixel(wingX, wingY).R); // start head wing painted black
            Assert.Equal(0, both.GetPixel(190, wingY).R); // end head wing painted black too
            Assert.Equal(0, both.GetPixel(125, 100).R); // shaft
        }

        // Line with None has neither head.
        doc.UpdateAnnotation(line.Id, a => a with { ArrowHeadStyle = "None" });
        Assert.Equal("None", EditorDocument.ResolveArrowHeadStyle(doc.Annotations[0]));
        Assert.Equal("End", EditorDocument.ResolveArrowHeadStyle(doc.Annotations[0] with { Kind = AnnotationKind.Arrow, ArrowHeadStyle = "Auto" }));
    }

    [Fact]
    public void FillColorWithAlphaAndRotation_RenderAroundCenter()
    {
        using var doc = NewDoc(200, 200);
        var rect = new Annotation
        {
            Kind = AnnotationKind.Rectangle, X = 50, Y = 50, Width = 100, Height = 40,
            Color = "#FF000000", FillColor = "#8000FF00", StrokeWidth = 2, RotationAngle = 90
        };
        doc.AddAnnotation(rect);
        using var bmp = doc.Render();
        // Rotated 90° around center (100,70): spans X in [80..120], Y in [20..120].
        // Center (100,70) is solid interior of the green-tinted fill; (55,30) is outside.
        Color inside = bmp.GetPixel(100, 70);
        Assert.True(inside.G > 200 && inside.R < 200 && inside.R == inside.B, $"Expected green-tinted interior, got {inside}");
        AssertWhite(bmp, 55, 30);
    }

    [Fact]
    public void StepLabel_DrawsFillColorCircleAndContrastNumber()
    {
        using var doc = NewDoc(200, 200);
        var step = new Annotation
        {
            Kind = AnnotationKind.StepLabel, X = 40, Y = 40, Width = 40, Height = 40,
            FontSize = 20, StepNumber = 3, FillColor = "#FF1E90FF", Color = "#FFFFFFFF", StrokeWidth = 1
        };
        doc.AddAnnotation(step);
        using var bmp = doc.Render();
        Color edgeInside = bmp.GetPixel(48, 48); // inside circle, away from center digit strokes
        Assert.True(edgeInside.B > 200 && edgeInside.R < 80, $"Expected blue badge fill, got {edgeInside}");
        // Contrast brush for bright blue (L ~ 120 < 140) -> white; scan center strip for at least one bright white glyph pixel.
        bool foundGlyph = false;
        for (int y = 50; y <= 70 && !foundGlyph; y++)
            for (int x = 50; x <= 70; x++)
                if (bmp.GetPixel(x, y).R > 240 && bmp.GetPixel(x, y).G > 240 && bmp.GetPixel(x, y).B > 240) { foundGlyph = true; break; }
        Assert.True(foundGlyph, "Expected contrast number glyph pixels inside step badge");
    }

    [Fact]
    public void SpeechBubblePath_ContainsTailTriangleWithoutInteriorSeam()
    {
        PointF tip = new(100, 200);
        using GraphicsPath path = EditorDocument.BuildSpeechBubblePath(20, 20, 160, 100, 12, tip);
        // Point halfway between bottom base and tip must be inside the outer path (tail interior).
        Assert.True(path.IsVisible(new PointF(90, 150)), "Expected midpoint toward tail tip to be inside path");
        Assert.True(path.IsVisible(new PointF(80, 70)), "Expected bubble body interior");
        Assert.False(path.IsVisible(new PointF(150, 180)), "Expected far right-below point outside tail");

        using var doc = NewDoc(300, 300);
        var bubble = new Annotation
        {
            Kind = AnnotationKind.SpeechBubble, X = 20, Y = 20, Width = 160, Height = 100,
            TailPoint = new PointFData(100, 200), FillColor = "#FFFFFF00", Color = "#FF000000", Text = ""
        };
        doc.AddAnnotation(bubble);
        using var bmp = doc.Render();
        Assert.True(bmp.GetPixel(93, 145).R > 230 && bmp.GetPixel(93, 145).G > 230); // yellow fill reaches tail interior
    }

    [Fact]
    public void UpdateTailPoint_MovesOnlySpeechBubbleTail()
    {
        using var doc = NewDoc();
        var bubble = new Annotation { Kind = AnnotationKind.SpeechBubble, Width = 60, Height = 40 };
        var rect = new Annotation { Kind = AnnotationKind.Rectangle, Width = 20, Height = 20 };
        doc.AddAnnotation(bubble); doc.AddAnnotation(rect);
        Assert.True(doc.UpdateTailPoint(bubble.Id, new PointF(123, 156)));
        Assert.Equal(123f, doc.Annotations[0].TailPoint.GetValueOrDefault().X);
        Assert.False(doc.UpdateTailPoint(rect.Id, new PointF(1, 2)));
    }

    [Fact]
    public void Shadow_DarkensOffsetRegionComparedToNoShadow()
    {
        using var doc = NewDoc(200, 200);
        var rect = new Annotation
        {
            Kind = AnnotationKind.Rectangle, X = 30, Y = 30, Width = 100, Height = 100,
            FillColor = "#FFFFFFFF", Color = "#FFFF0000", StrokeWidth = 12, Shadow = false
        };
        doc.AddAnnotation(rect);
        // Shadow offset = max(2, stroke) = 12 px: right-hand shadow strip is x in [130..142],
        // while the 12px border only reaches x = 130 + 6 = 136 -> sample x in [137..141].
        int avgNoShadow = RegionBrightness(doc.Render(), 138, 60, 4, 4);

        doc.UpdateAnnotation(rect.Id, a => a with { Shadow = true });
        int avgShadow = RegionBrightness(doc.Render(), 138, 60, 4, 4);
        Assert.True(avgShadow < avgNoShadow - 30, $"Expected darker shadow pixels: noShadow={avgNoShadow}, shadow={avgShadow}");
    }

    private static int RegionBrightness(Bitmap bmp, int x0, int y0, int w, int h)
    {
        int sum = 0, count = 0;
        for (int y = y0; y < y0 + h; y++)
            for (int x = x0; x < x0 + w; x++)
            {
                Color c = bmp.GetPixel(x, y);
                sum += (c.R + c.G + c.B) / 3;
                count++;
            }
        return sum / count;
    }

    [Fact]
    public void Freehand_RendersAlongPoints()
    {
        using var doc = NewDoc(150, 150);
        doc.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Freehand,
            Points = [new PointFData(20, 100), new PointFData(80, 100), new PointFData(120, 100)],
            Color = "#FFFF0000", StrokeWidth = 6
        });
        using var bmp = doc.Render();
        Assert.True(bmp.GetPixel(75, 100).R > 200 && bmp.GetPixel(75, 100).G < 80);
        AssertWhite(bmp, 75, 30);
    }

    [Fact]
    public void GetBounds_TextReturnsPositiveMeasuredSize_AndRespectsWrapWidth()
    {
        var t = new Annotation { Kind = AnnotationKind.Text, Text = "Hello World wrapping test", FontSize = 24, X = 10, Y = 10 };
        RectangleF unwrapped = EditorDocument.GetBounds(t);
        Assert.True(unwrapped.Width > 50 && unwrapped.Height > 10);

        var wrappedAnn = t with { WrapWidth = 80 };
        RectangleF wrapped = EditorDocument.GetBounds(wrappedAnn);
        Assert.Equal(80, wrapped.Width, 1);
        Assert.True(wrapped.Height >= unwrapped.Height * 1.5);
    }

    [Fact]
    public void BlurRadiusOverride_SmallerRadiusKeepsHigherVarianceThanLargeRadius()
    {
        using var noiseBase = new Bitmap(160, 160, PixelFormat.Format32bppArgb);
        var rng = new Random(1234);
        for (int y = 0; y < 160; y++)
            for (int x = 0; x < 160; x++)
            {
                int v = rng.Next(2) * 255;
                noiseBase.SetPixel(x, y, Color.FromArgb(v, v, v));
            }

        using var dSmall = new EditorDocument(noiseBase, ownBaseBitmap: false);
        dSmall.AddAnnotation(new Annotation { Kind = AnnotationKind.Blur, X = 10, Y = 10, Width = 140, Height = 140, BlurRadius = 2 });
        using var smallBmp = dSmall.Render();

        using var dLarge = new EditorDocument(noiseBase, ownBaseBitmap: false);
        dLarge.AddAnnotation(new Annotation { Kind = AnnotationKind.Blur, X = 10, Y = 10, Width = 140, Height = 140, BlurRadius = 40 });
        using var largeBmp = dLarge.Render();

        double vSmall = Variance(smallBmp, 40, 40, 80, 80);
        double vLarge = Variance(largeBmp, 40, 40, 80, 80);
        Assert.True(vSmall > vLarge * 2.0, $"Expected radius=2 variance ({vSmall}) >> radius=40 variance ({vLarge})");
    }

    [Fact]
    public void PixelSizeOverride_ControlsBlockUniformity()
    {
        using var noiseBase = new Bitmap(160, 160, PixelFormat.Format32bppArgb);
        var rng = new Random(99);
        for (int y = 0; y < 160; y++)
            for (int x = 0; x < 160; x++)
            {
                int v = rng.Next(2) * 255;
                noiseBase.SetPixel(x, y, Color.FromArgb(v, v, v));
            }

        using var dBig = new EditorDocument(noiseBase, ownBaseBitmap: false);
        dBig.AddAnnotation(new Annotation { Kind = AnnotationKind.Pixelate, X = 0, Y = 0, Width = 160, Height = 160, PixelSize = 24 });
        using var bigBmp = dBig.Render();
        int sameBig = 0, totalBig = 0;
        for (int by = 24; by <= 96; by += 24)
            for (int bx = 24; bx <= 96; bx += 24)
            {
                totalBig++;
                if (bigBmp.GetPixel(bx + 3, by + 3) == bigBmp.GetPixel(bx + 14, by + 15)) sameBig++;
            }
        Assert.Equal(totalBig, sameBig); // all sampled pairs inside 24x24 blocks identical

        using var dSmall = new EditorDocument(noiseBase, ownBaseBitmap: false);
        dSmall.AddAnnotation(new Annotation { Kind = AnnotationKind.Pixelate, X = 0, Y = 0, Width = 160, Height = 160, PixelSize = 2 });
        using var smallBmp = dSmall.Render();
        int diffSmall = 0, totalSmall = 0;
        for (int y = 2; y < 150; y += 4)
            for (int x = 2; x < 150; x += 4)
            {
                totalSmall++;
                if (smallBmp.GetPixel(x, y) != smallBmp.GetPixel(x + 2, y)) diffSmall++;
            }
        Assert.True(diffSmall > totalSmall / 3, $"Expected small PixelSize=2 blocks to differ more often ({diffSmall}/{totalSmall})");
    }

    private static double Variance(Bitmap bmp, int x0, int y0, int w, int h)
    {
        double sum = 0, sumSq = 0;
        int n = 0;
        for (int y = y0; y < y0 + h; y++)
            for (int x = x0; x < x0 + w; x++)
            {
                double g = bmp.GetPixel(x, y).G;
                sum += g;
                sumSq += g * g;
                n++;
            }
        double mean = sum / n;
        return sumSq / n - mean * mean;
    }

    [Fact]
    public void AddImageAnnotation_AndGetImageBitmap_WorkAndRender()
    {
        using var doc = NewDoc(120, 120);
        using var icon = new Bitmap(16, 16, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(icon)) g.Clear(Color.Magenta);
        Guid id = doc.AddImageAnnotation(icon, new Rectangle(10, 10, 64, 64));
        Assert.NotNull(doc.GetImageBitmap(doc.Annotations[0].ImageKey));
        using var rendered = doc.Render();
        Assert.True(rendered.GetPixel(40, 40).R > 200 && rendered.GetPixel(40, 40).B > 200);
        Assert.True(doc.DeleteAnnotations([id]) == 1);
    }
}

public sealed class M13HitTesterTests
{
    private static RectangleF Bounds(Guid id) => _bounds[id];
    private static readonly Dictionary<Guid, RectangleF> _bounds = new();

    [Fact]
    public void HitTest_TopmostOverlappingObjectWins_AndToleranceRespected()
    {
        var a = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 50, Height = 50 };
        var b = new Annotation { Kind = AnnotationKind.Rectangle, X = 20, Y = 20, Width = 50, Height = 50 };
        _bounds[a.Id] = new RectangleF(10, 10, 50, 50);
        _bounds[b.Id] = new RectangleF(20, 20, 50, 50);
        var list = new List<Annotation> { a, b };

        Assert.Equal(b.Id, EditorHitTester.HitTest(list, new PointF(30, 30), 2, Bounds));
        Assert.Equal(a.Id, EditorHitTester.HitTest(list, new PointF(12, 12), 2, Bounds));
        Assert.Null(EditorHitTester.HitTest(list, new PointF(200, 200), 2, Bounds));
        // Tolerance expands rect: point just outside a but within tol
        Assert.Equal(a.Id, EditorHitTester.HitTest([a], new PointF(7, 35), 4, Bounds));
    }

    [Fact]
    public void LineHitTest_UsesSegmentDistanceNotBoundingBoxCorner()
    {
        var line = new Annotation { Kind = AnnotationKind.Line, X = 10, Y = 10, Width = 100, Height = 100, StrokeWidth = 4 };
        Func<Guid, RectangleF> bounds = _ => new RectangleF(10, 10, 100, 100);
        Assert.Equal(line.Id, EditorHitTester.HitTest([line], new PointF(50, 50), 3, bounds));
        // Bounding box corner far from diagonal segment
        Assert.Null(EditorHitTester.HitTest([line], new PointF(100, 15), 3, bounds));
        // Line handles: Start, End and Rotate only (no 8 resize boxes)
        var handles = EditorHitTester.GetHandles(line, new RectangleF(10, 10, 100, 100), 20);
        Assert.Contains(handles, h => h.Handle == Handle.Start && h.Position.X == 10 && h.Position.Y == 10);
        Assert.Contains(handles, h => h.Handle == Handle.End && h.Position.X == 110 && h.Position.Y == 110);
        Assert.DoesNotContain(handles, h => h.Handle == Handle.TopRight);
        Assert.Contains(handles, h => h.Handle == Handle.Rotate);
    }

    [Fact]
    public void HandlesOfSelectedObjects_TakePriorityOverBody()
    {
        var rect = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 100, Height = 100 };
        Func<Guid, RectangleF> bounds = _ => new RectangleF(10, 10, 100, 100);
        var hit = EditorHitTester.HitTestHandlesOrBody([rect], new PointF(110, 10), 2, bounds, [rect.Id], handleRadiusImagePx: 5, rotateOffsetImagePx: 20);
        Assert.Equal(rect.Id, hit.AnnotationId);
        Assert.Equal(Handle.TopRight, hit.Handle);

        // Rotate handle sits above top-center by rotateOffset.
        var handles = EditorHitTester.GetHandles(rect, new RectangleF(10, 10, 100, 100), 22);
        var rot = handles.Single(h => h.Handle == Handle.Rotate);
        Assert.Equal(60, rot.Position.X);
        Assert.Equal(10 - 22, rot.Position.Y);

        // SpeechBubble exposes Tail handle at TailPoint.
        var bubble = new Annotation { Kind = AnnotationKind.SpeechBubble, X = 0, Y = 0, Width = 100, Height = 50, TailPoint = new PointFData(70, 90) };
        Assert.Contains(EditorHitTester.GetHandles(bubble, new RectangleF(0, 0, 100, 50), 20), h => h.Handle == Handle.Tail && h.Position.X == 70 && h.Position.Y == 90);
    }

    [Fact]
    public void MarqueeSelect_IntersectionRuleAndInvertedDragRect()
    {
        var a = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 30, Height = 30 };
        var b = new Annotation { Kind = AnnotationKind.Rectangle, X = 80, Y = 80, Width = 20, Height = 20 };
        var c = new Annotation { Kind = AnnotationKind.Rectangle, X = 200, Y = 200, Width = 20, Height = 20 };
        Func<Guid, RectangleF> bounds = id => id == a.Id ? new RectangleF(10, 10, 30, 30) : id == b.Id ? new RectangleF(80, 80, 20, 20) : new RectangleF(200, 200, 20, 20);
        var list = new List<Annotation> { a, b, c };

        Assert.Equal([a.Id, b.Id], EditorHitTester.MarqueeSelect(list, new RectangleF(120, 100, -100, -80), bounds)); // dragged up-left
        Assert.Equal([c.Id], EditorHitTester.MarqueeSelect(list, new RectangleF(190, 190, 50, 50), bounds));
    }

    [Fact]
    public void ClickAndMarqueeSelectionModifiers_ShiftToggleAndUnion()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
        Assert.Equal([a], EditorHitTester.ApplyClickSelection([b], a, shiftPressed: false));
        Assert.Equal([b, a], EditorHitTester.ApplyClickSelection([b], a, shiftPressed: true));
        Assert.Equal([], EditorHitTester.ApplyClickSelection([b], b, shiftPressed: true)); // toggle off

        Assert.Equal([c], EditorHitTester.ApplyMarqueeSelection([a, b], [c], shiftPressed: false));
        Assert.Equal([a, b, c], EditorHitTester.ApplyMarqueeSelection([a, b], [b, c], shiftPressed: true)); // no duplicates
    }
}

public sealed class M13ViewportTests
{
    [Fact]
    public void BestFit_ComputesExpectedScaleAndCentering()
    {
        var vp = new EditorViewport(1000, 800, 2000, 800);
        Assert.Equal(0.5, vp.Scale, 6);
        Assert.Equal(0, vp.OffsetX, 6);
        Assert.Equal(200, vp.OffsetY, 6); // (800 - 800*0.5)/2
        var screenCenter = vp.ImageToScreen(new PointF(1000, 400));
        Assert.Equal(500, screenCenter.X, 4);
        Assert.Equal(400, screenCenter.Y, 4);
    }

    [Fact]
    public void ZoomAt_PreservesImagePointUnderCursorAnchor_AndClampsRange()
    {
        var vp = new EditorViewport(1000, 800, 4000, 3000);
        var anchor = new PointF(321, 234);
        PointF before = vp.ScreenToImage(anchor);

        vp.ZoomAt(anchor, 4.0);
        Assert.Equal(4.0, vp.Scale, 6);
        PointF after = vp.ScreenToImage(anchor);
        Assert.Equal(before.X, after.X, 4);
        Assert.Equal(before.Y, after.Y, 4);
        PointF screenOfOriginal = vp.ImageToScreen(before);
        Assert.Equal(anchor.X, screenOfOriginal.X, 3);
        Assert.Equal(anchor.Y, screenOfOriginal.Y, 3);

        vp.ZoomAt(anchor, 1000.0);
        Assert.Equal(EditorViewport.MaxScale, vp.Scale);
        Assert.Equal(16.0, EditorViewport.MaxScale);
        vp.ZoomAt(anchor, 0.001);
        Assert.Equal(EditorViewport.MinScale, vp.Scale);
        Assert.Equal(0.05, EditorViewport.MinScale);
    }

    [Fact]
    public void ScreenToImageAndImageToScreen_AreInversesAcrossPanAndZoom()
    {
        var vp = new EditorViewport(900, 600, 1200, 900);
        vp.PanBy(137, -62);
        vp.ZoomAtFactor(new PointF(450, 300), 1.25);
        var p = new PointF(333.25f, 411.5f);
        PointF rt = vp.ScreenToImage(vp.ImageToScreen(p));
        Assert.Equal(p.X, rt.X, 3);
        Assert.Equal(p.Y, rt.Y, 3);

        float ox = (float)vp.OffsetX, oy = (float)vp.OffsetY;
        vp.PanBy(50, 25);
        Assert.Equal(ox + 50, (float)vp.OffsetX, 3);
        Assert.Equal(oy + 25, (float)vp.OffsetY, 3);
    }

    [Fact]
    public void ZoomPresets_MatchGreenshotExactLevels_AndZoomToFourHundredPercent()
    {
        Assert.Equal([0.25, 0.50, 0.66, 0.75, 1.00, 2.00, 3.00, 4.00, 6.00], EditorViewport.ZoomPresets);
        var vp = new EditorViewport(800, 600, 1000, 800);
        vp.ZoomTo(4.0);
        Assert.Equal(4.0, vp.Scale, 6);
        // Canvas center stays over the same image point after ZoomTo
        PointF centerImg = vp.ScreenToImage(new PointF(400, 300));
        Assert.Equal(500, centerImg.X, 1);
        Assert.Equal(400, centerImg.Y, 1);
    }
}

public sealed class M13SessionAndStoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "PrintSyncM13Tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static byte[] MakePng(int w, int h, Color c)
    {
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(c);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    private sealed class FakeStore : IEditorCaptureStore
    {
        public readonly List<CaptureRecord> Rows = [];
        public int AddCalls, UpdateCalls;
        public long NextId = 1;
        private readonly Dictionary<long, string> _files = new();

        public CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title)
        {
            AddCalls++;
            long id = NextId++;
            var rec = new CaptureRecord { Id = id, Width = width, Height = height, Mode = mode, Title = title, FilePath = $"fake_{id}.png", Timestamp = DateTimeOffset.UtcNow };
            Rows.Add(rec);
            _files[id] = pngBytes.Length.ToString();
            return rec;
        }

        public bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false)
        {
            UpdateCalls++;
            int idx = Rows.FindIndex(r => r.Id == id);
            if (idx < 0) return false;
            var rec = Rows[idx];
            Rows[idx] = new CaptureRecord
            {
                Id = rec.Id, Timestamp = rec.Timestamp, FilePath = rec.FilePath, Mode = rec.Mode,
                Title = rec.Title, Width = width, Height = height, OcrText = clearOcrText ? "" : rec.OcrText
            };
            _files[id] = png.Length.ToString();
            return true;
        }

        private static string pngBytesLen(byte[] b) => b.Length.ToString();

        public CaptureRecord? GetById(long id) => Rows.FirstOrDefault(r => r.Id == id);
    }

    private sealed class ThrowingSidecar : IEditorProjectSidecarStore
    {
        public void SaveSidecar(string recordFilePath, byte[] png, IReadOnlyList<Annotation> annotations) => throw new IOException("disk full");
    }

    [Fact]
    public void Session_FirstSaveCreatesOnce_SubsequentSavesUpdateSameRow()
    {
        var store = new FakeStore();
        var session = new EditorSessionController(store, mode: "Edited", title: "T");
        byte[] png = MakePng(20, 10, Color.Red);

        var s1 = session.Save(png, 20, 10);
        Assert.True(s1.CreatedNew && !s1.UpdatedExisting);
        Assert.Single(store.Rows);
        Assert.Equal(1, store.AddCalls);
        Assert.Equal(0, store.UpdateCalls);

        var s2 = session.Save(png, 20, 10);
        var s3 = session.Save(png, 20, 10);
        Assert.True(s2.UpdatedExisting && s3.UpdatedExisting);
        Assert.Single(store.Rows); // never duplicated
        Assert.Equal(1, store.AddCalls);
        Assert.Equal(2, store.UpdateCalls);
        Assert.Equal(s1.Record.Id, session.CurrentRecord!.Id);
    }

    [Fact]
    public void Session_OpenExistingRecord_UpdatesWithoutAdding_AndDeletedExternallyRecreates()
    {
        var store = new FakeStore();
        CaptureRecord existing = store.Add(MakePng(10, 10, Color.Blue), 10, 10, "Region", "orig");
        int initialAdds = store.AddCalls;

        var session = new EditorSessionController(store, existing);
        session.Save(MakePng(30, 20, Color.Green), 30, 20);
        Assert.Equal(initialAdds, store.AddCalls);
        Assert.Equal(30, store.Rows.Single().Width);

        // Simulate external deletion from Library
        store.Rows.RemoveAt(0);
        var recreated = session.Save(MakePng(40, 40, Color.Yellow), 40, 40);
        Assert.True(recreated.CreatedNew);
        Assert.Equal(2, store.Rows.Count == 1 ? 2 : 0); // Rows has only the recreated one (deleted removed)
        Assert.Single(store.Rows);
    }

    [Fact]
    public void Session_SaveAsNew_AlwaysAddsAndBecomesTarget_AndCloseChoiceMapping()
    {
        var store = new FakeStore();
        CaptureRecord rec = store.Add(MakePng(10, 10, Color.Blue), 10, 10, "Region", "orig");
        var session = new EditorSessionController(store, rec);
        byte[] png = MakePng(12, 12, Color.Black);

        var asNew = session.SaveAsNew(png, 12, 12);
        Assert.True(asNew.CreatedNew);
        Assert.Equal(2, store.Rows.Count);
        session.Save(png, 12, 12);
        Assert.Equal(2, store.Rows.Count); // updates the new record, does not add a 3rd

        Assert.Equal(EditorCloseAction.SaveAndClose, EditorSessionController.ResolveCloseChoice(EditorCloseChoice.Save));
        Assert.Equal(EditorCloseAction.DiscardAndClose, EditorSessionController.ResolveCloseChoice(EditorCloseChoice.Discard));
        Assert.Equal(EditorCloseAction.StayOpen, EditorSessionController.ResolveCloseChoice(EditorCloseChoice.ContinueEditing));
    }

    [Fact]
    public void Session_SidecarFailure_DoesNotLosePngSave()
    {
        var store = new FakeStore();
        var session = new EditorSessionController(store, sidecarStore: new ThrowingSidecar());
        var result = session.Save(MakePng(15, 15, Color.Red), 15, 15, [new Annotation { Kind = AnnotationKind.Rectangle }]);
        Assert.NotNull(result.SidecarError);
        Assert.NotNull(store.GetById(result.Record.Id));
        Assert.Single(store.Rows);
    }

    [Fact]
    public void HistoryStore_UpdatePng_ReplacesFileInPlace_UpdatesDims_PreservesOcrByDefault()
    {
        string dir = Path.Combine(_tempDir, "hist1");
        var store = new HistoryStore(10, dataDirectory: dir);
        byte[] png1 = MakePng(40, 30, Color.Red);
        CaptureRecord rec = store.Add(png1, 40, 30, "Region", "shot");
        store.SetOcrText(rec.Id, "important OCR text");
        string originalPath = rec.FilePath;

        byte[] png2 = MakePng(90, 70, Color.Blue);
        Assert.True(store.UpdatePng(rec.Id, png2, 90, 70));
        CaptureRecord? after = store.GetById(rec.Id);
        Assert.NotNull(after);
        Assert.Equal(originalPath, after!.FilePath);
        Assert.Equal(90, after.Width);
        Assert.Equal(70, after.Height);
        Assert.Equal("important OCR text", after.OcrText);
        Assert.Single(store.GetRecent(10));
        Assert.Equal(png2, File.ReadAllBytes(originalPath));

        // clearOcrText = true clears it when explicitly requested
        Assert.True(store.UpdatePng(rec.Id, png2, 90, 70, clearOcrText: true));
        Assert.Equal("", store.GetById(rec.Id)!.OcrText);
        Assert.False(store.UpdatePng(999999, png2, 10, 10));
    }

    [Fact]
    public void HistoryStore_DeleteAndTrim_RemovePsyncSidecarFiles()
    {
        string dir = Path.Combine(_tempDir, "hist2");
        var store = new HistoryStore(2, dataDirectory: dir);
        CaptureRecord r1 = store.Add(MakePng(20, 20, Color.Red), 20, 20, "A", "");
        string sc1 = Path.ChangeExtension(r1.FilePath, ".psync");
        File.WriteAllBytes(sc1, [1, 2, 3]);
        store.Delete(r1.Id);
        Assert.False(File.Exists(r1.FilePath));
        Assert.False(File.Exists(sc1));

        Thread.Sleep(30);
        CaptureRecord r2 = store.Add(MakePng(20, 20, Color.Green), 20, 20, "B", "");
        Thread.Sleep(30);
        CaptureRecord r3 = store.Add(MakePng(20, 20, Color.Blue), 20, 20, "C", "");
        Assert.NotEqual(r2.FilePath, r3.FilePath);
        string sc2 = Path.ChangeExtension(r2.FilePath, ".psync");
        File.WriteAllBytes(sc2, [4, 5]);

        var trimStore = new HistoryStore(1, dataDirectory: dir);
        trimStore.Trim();
        Assert.True(File.Exists(r3.FilePath)); // newest kept
        Assert.False(File.Exists(r2.FilePath)); // older trimmed
        Assert.False(File.Exists(sc2)); // sidecar of trimmed record deleted too
    }

    [Fact]
    public void EditorStyleStore_RecentColorsDedupedCappedAndNormalized()
    {
        var s = new AppSettings();
        Assert.Null(EditorStyleStore.AddRecentColor(s, "not-hex"));
        EditorStyleStore.AddRecentColor(s, "#ff0000");
        EditorStyleStore.AddRecentColor(s, "#00ff00");
        string? canonical = EditorStyleStore.AddRecentColor(s, "#FF0000"); // case-insensitive dedupe -> moved to front
        Assert.NotNull(canonical);
        Assert.Equal(2, s.RecentColors.Count);
        Assert.Equal("#FF0000", s.RecentColors[0]);

        for (int i = 0; i < 25; i++)
            EditorStyleStore.AddRecentColor(s, $"#{i:X6}");
        Assert.Equal(EditorStyleStore.MaxRecentColors, s.RecentColors.Count);
        Assert.Equal(16, s.RecentColors.Count);
        Assert.DoesNotContain(s.RecentColors, h => string.IsNullOrWhiteSpace(h));

        // JSON roundtrip with nulls / absurd values normalizes on Load
        string path = Path.Combine(_tempDir, "settings.json");
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(path, "{\"RecentColors\":null,\"EditorStyles\":{\"Rectangle\":{\"StrokeWidth\":9999,\"FontSize\":-4,\"Color\":\"bad\"}}}");
        AppSettings loaded = AppSettings.Load(path);
        Assert.NotNull(loaded.RecentColors);
        Assert.NotNull(loaded.EditorStyles);
        Assert.Equal(200, loaded.EditorStyles["Rectangle"].StrokeWidth); // clamped to model maximum
        Assert.True(loaded.EditorStyles["Rectangle"].FontSize >= 6);

        // Untouched valid roundtrip through Save(path)
        loaded.EditorStyles["Rectangle"].StrokeWidth = 9;
        loaded.Save(path);
        Assert.Equal(9, AppSettings.Load(path).EditorStyles["Rectangle"].StrokeWidth);
    }

    [Fact]
    public void EditorToolStyle_DefaultsFromAnnotationAndApplyToRoundTrip()
    {
        var bubbleStyle = EditorToolStyle.DefaultForKind(AnnotationKind.SpeechBubble, 4, 24);
        Assert.Equal("#FFFFFFFF", bubbleStyle.FillColor);

        var ann = new Annotation
        {
            Kind = AnnotationKind.Arrow, Color = "#FF112233", StrokeWidth = 7, ArrowHeadStyle = "Both",
            Shadow = true, FontFamily = "Consolas", FontSize = 22f, FontBold = false, FontItalic = true
        };
        var style = EditorToolStyle.FromAnnotation(ann);
        var applied = style.ApplyTo(ann with { StrokeWidth = 2, Color = "#FFFFFFFF" });
        Assert.Equal(7, applied.StrokeWidth);
        Assert.Equal("#FF112233", applied.Color);
        Assert.Equal("Both", applied.ArrowHeadStyle);
        Assert.True(applied.Shadow);
        Assert.False(applied.FontBold);
        Assert.True(applied.FontItalic);

        var settings = new AppSettings();
        EditorStyleStore.SetStyle(settings, AnnotationKind.Arrow, style);
        Assert.Equal(7, EditorStyleStore.GetStyle(settings, AnnotationKind.Arrow, 3, 20).StrokeWidth);
    }
}
