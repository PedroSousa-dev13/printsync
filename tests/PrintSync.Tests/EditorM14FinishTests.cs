using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using PrintSync.Services;
using PrintSync.Services.Editor;

namespace PrintSync.Tests;

public sealed class EditorM14FinishTests
{
    private static byte[] BlankPng()
    {
        using var bmp = new Bitmap(100, 80, PixelFormat.Format32bppArgb);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [Fact]
    public void UndoHistoryLabels_AndUndoStepsTrackActionsAndSurviveRedo()
    {
        using var doc = new EditorDocument(BlankPng());
        Assert.Empty(doc.GetUndoHistoryLabels());

        var rect = new Annotation { Kind = AnnotationKind.Rectangle, X = 10, Y = 10, Width = 20, Height = 20, Color = "#FFFF0000" };
        doc.AddAnnotation(rect);
        Assert.Equal(["AddAnnotation"], doc.GetUndoHistoryLabels());

        Assert.True(doc.MoveAnnotations([rect.Id], 5, 5));
        Assert.Equal(["MoveAnnotations", "AddAnnotation"], doc.GetUndoHistoryLabels());

        doc.AddAnnotation(new Annotation { Kind = AnnotationKind.Ellipse, X = 40, Y = 10, Width = 15, Height = 15, Color = "#FF00FF00" });
        Assert.Equal(3, doc.GetUndoHistoryLabels().Count);
        Assert.Equal("AddAnnotation", doc.GetUndoHistoryLabels()[0]);

        Assert.Equal(2, doc.UndoSteps(2));
        Assert.Single(doc.Annotations);
        Assert.Equal(20, doc.Annotations[0].Width);
        Assert.Equal(["AddAnnotation"], doc.GetUndoHistoryLabels());

        Assert.True(doc.Redo());
        Assert.Equal(["MoveAnnotations", "AddAnnotation"], doc.GetUndoHistoryLabels());
        Assert.Equal(15, doc.Annotations[0].X);
        Assert.True(doc.CanUndo);
    }

    [Fact]
    public void UndoSteps_TransactionAndBounds_AreHandled()
    {
        using var doc = new EditorDocument(BlankPng());
        Assert.Equal(0, doc.UndoSteps(0));
        Assert.Equal(0, doc.UndoSteps(-3));
        Assert.Equal(0, doc.UndoSteps(5));

        var a1 = new Annotation { Kind = AnnotationKind.Rectangle, X = 5, Y = 5, Width = 10, Height = 10 };
        var a2 = new Annotation { Kind = AnnotationKind.Rectangle, X = 25, Y = 5, Width = 10, Height = 10 };
        doc.BeginTransaction("Insert template");
        doc.AddAnnotation(a1);
        doc.AddAnnotation(a2);
        Assert.True(doc.InTransaction);

        // Dirty open transaction is reported as the next step that Undo will collapse.
        Assert.Equal("Insert template", doc.GetUndoHistoryLabels()[0]);
        Assert.Equal(1, doc.UndoSteps(1));
        Assert.Empty(doc.Annotations);
    }

    [Fact]
    public void EditorUiRules_StepStartRespectsExplicitChoiceAndClamps()
    {
        Assert.Equal(1, EditorUiRules.NormalizeStepStart(0));
        Assert.Equal(999, EditorUiRules.NormalizeStepStart(9999));
        Assert.Equal(5, EditorUiRules.NextStepNumberFor([], 5, true));
        Assert.Equal(5, EditorUiRules.NextStepNumberFor([10, 20], 5, true)); // explicit start overrides existing max
        Assert.Equal(21, EditorUiRules.NextStepNumberFor([10, 20], 5, false));
        Assert.Equal(5, EditorUiRules.NextStepNumberFor([], 5, false));

        Assert.Equal("add", EditorUiRules.UndoCategory("AddAnnotation"));
        Assert.Equal("delete", EditorUiRules.UndoCategory("DeleteAnnotations"));
        Assert.Equal("move", EditorUiRules.UndoCategory("MoveAnnotations"));
        Assert.Equal("rotate", EditorUiRules.UndoCategory("RotateAnnotations"));
        Assert.Equal("zorder", EditorUiRules.UndoCategory("ReorderSelected"));
        Assert.Equal("crop", EditorUiRules.UndoCategory("Crop"));
        Assert.Equal("base", EditorUiRules.UndoCategory("ResizeBase"));
        Assert.Equal("edit", EditorUiRules.UndoCategory("SomethingNew"));
    }

    [Fact]
    public void AppSettings_StepStartClampsAndHtmlDataUrlPersists()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ps-settings-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{\"EditorStepStart\":5000,\"ClipboardFormats\":[\"HTMLDATAURL\"]}");
            AppSettings s = AppSettings.Load(path);
            Assert.Equal(999, s.EditorStepStart);
            Assert.Equal(["HTMLDATAURL"], s.ClipboardFormats);

            Assert.Equal(["PNG", "HTMLDATAURL", "HTML"], AppSettings.NormalizeClipboardFormats(["PNG", "htmldataurl", "HTMLDATAURL", "HTML"]));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void BuildImageDataObject_WithHtmlDataUrlSetsCustomAndHtmlFormatsWithoutOsClipboard()
    {
        byte[] png = BlankPng();
        var created = ClipboardHelper.BuildImageDataObject(png, ["HTMLDATAURL"]);
        try
        {
            Assert.True(created.GetDataPresent("HTMLDATAURL"));
            Assert.True(created.GetDataPresent(DataFormats.Html));
            Assert.True(created.TryGetData<string>("HTMLDATAURL", out string? custom));
            Assert.NotNull(custom);
            Assert.Contains("data:image/png;base64,", custom);
            Assert.Contains(ClipboardHtmlBuilder.StartMarker, custom);
        }
        finally
        {
            ClipboardHelper.ReleasePayloadResources(created);
        }
    }
}
