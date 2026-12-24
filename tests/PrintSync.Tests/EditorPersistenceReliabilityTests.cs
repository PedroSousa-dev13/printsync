using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Microsoft.Data.Sqlite;
using PrintSync.Services;
using PrintSync.Services.Editor;

namespace PrintSync.Tests;

public sealed class EditorPersistenceReliabilityTests
{
    [Fact]
    public void SidecarMatchesItsLibraryImageAndStaleProjectCanBeRecovered()
    {
        using var folder = new TemporaryFolder();
        var history = new HistoryStore(10, folder.Path);
        byte[] original = MakePng(40, 30, Color.White);
        CaptureRecord record = history.Add(original, 40, 30, "region", "capture");
        using var document = new EditorDocument(original);
        document.AddAnnotation(new Annotation
        {
            Kind = AnnotationKind.Rectangle, X = 5, Y = 4, Width = 12, Height = 10,
            Color = "#FFFF0000", StrokeWidth = 2
        });
        byte[] edited = RenderPng(document);
        var session = new EditorSessionController(new HistoryEditorCaptureStore(history), record,
            sidecarStore: new EditorProjectSidecarStore());

        EditorSaveResult saved = session.Save(edited, 40, 30, document.Annotations, document);
        Assert.Null(saved.SidecarError);
        Assert.Equal(1, saved.Record.EditableProjectState);
        Assert.True(saved.Record.ImageRevision >= 2);
        string sidecar = ProjectFileService.GetSidecarPath(record.FilePath);
        Assert.NotNull(ProjectFileService.Load(sidecar).RenderedPngHash);
        using (EditorDocument? reopened = ProjectFileService.LoadMatchingSidecar(sidecar, File.ReadAllBytes(record.FilePath)))
        {
            Assert.NotNull(reopened);
            Assert.Single(reopened.Annotations);
            Assert.Equal(AnnotationKind.Rectangle, reopened.Annotations[0].Kind);
        }

        byte[] newerImage = MakePng(40, 30, Color.Blue);
        Assert.True(history.UpdatePng(record.Id, newerImage, 40, 30));
        Assert.Null(ProjectFileService.LoadMatchingSidecar(sidecar, newerImage));
        Assert.True(File.Exists(sidecar));
        string recovery = ProjectFileService.PreserveUnmatchedSidecar(sidecar);
        Assert.False(File.Exists(sidecar));
        Assert.True(File.Exists(recovery));
        using (EditorDocument previous = ProjectFileService.LoadDocument(recovery))
            Assert.Single(previous.Annotations);

        using var nextDocument = new EditorDocument(newerImage);
        nextDocument.AddAnnotation(new Annotation { Kind = AnnotationKind.Ellipse, X = 2, Y = 2, Width = 8, Height = 8 });
        byte[] nextPng = RenderPng(nextDocument);
        EditorSaveResult next = session.Save(nextPng, 40, 30, nextDocument.Annotations, nextDocument);
        Assert.Null(next.SidecarError);
        Assert.True(File.Exists(recovery));
        using EditorDocument? current = ProjectFileService.LoadMatchingSidecar(sidecar, nextPng);
        Assert.NotNull(current);
        Assert.Equal(AnnotationKind.Ellipse, current.Annotations.Single().Kind);
    }

    [Fact]
    public void FailedSidecarSaveIsNotReopenedEvenWhenRenderedPixelsDidNotChange()
    {
        using var folder = new TemporaryFolder();
        var history = new HistoryStore(10, folder.Path);
        byte[] original = MakePng(20, 20, Color.White);
        CaptureRecord record = history.Add(original, 20, 20, "region", "capture");
        using var document = new EditorDocument(original);
        document.AddAnnotation(new Annotation { Kind = AnnotationKind.Rectangle, X = 2, Y = 2, Width = 8, Height = 8 });
        byte[] png = RenderPng(document);
        var store = new HistoryEditorCaptureStore(history);
        var success = new EditorSessionController(store, record, sidecarStore: new EditorProjectSidecarStore());
        EditorSaveResult first = success.Save(png, 20, 20, document.Annotations, document);
        Assert.Equal(1, first.Record.EditableProjectState);

        var failed = new EditorSessionController(store, first.Record, sidecarStore: new ThrowingSidecar());
        EditorSaveResult second = failed.Save(png, 20, 20, document.Annotations, document);
        Assert.NotNull(second.SidecarError);
        Assert.Equal(0, second.Record.EditableProjectState);
        Assert.Equal(png, File.ReadAllBytes(record.FilePath));
        string sidecar = ProjectFileService.GetSidecarPath(record.FilePath);
        Assert.Null(ProjectFileService.LoadMatchingSidecar(sidecar, png, second.Record.EditableProjectState));
        Assert.False(history.MarkEditableProjectSaved(record.Id, first.Record.ImageRevision));
        Assert.Equal(0, history.GetById(record.Id)!.EditableProjectState);
    }

    [Fact]
    public void LegacySidecarIsOpenedOnlyWhenItsPixelsMatch()
    {
        using var folder = new TemporaryFolder();
        string sidecar = Path.Combine(folder.Path, "legacy.psync");
        using var image = new Bitmap(24, 18, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.Transparent);
            using var brush = new SolidBrush(Color.FromArgb(120, 20, 140, 230));
            graphics.FillRectangle(brush, 3, 3, 12, 8);
        }
        using var document = new EditorDocument(image);
        document.AddAnnotation(new Annotation { Kind = AnnotationKind.Line, X = 2, Y = 3, Width = 17, Height = 9, Color = "#FFFD0000" });
        ProjectFileService.Save(sidecar, document);
        Assert.Null(ProjectFileService.Load(sidecar).RenderedPngHash);
        byte[] png = RenderPng(document);

        using (EditorDocument? reopened = ProjectFileService.LoadMatchingSidecar(sidecar, png))
        {
            Assert.NotNull(reopened);
            Assert.Single(reopened.Annotations);
        }
        Assert.Null(ProjectFileService.LoadMatchingSidecar(sidecar, MakePng(24, 18, Color.Green)));
        Assert.True(File.Exists(sidecar));
    }

    [Fact]
    public void RecoveryFailureLeavesTheOriginalSidecarUntouched()
    {
        using var folder = new TemporaryFolder();
        string sidecar = Path.Combine(folder.Path, "capture.psync");
        byte[] bytes = [1, 2, 3, 4];
        File.WriteAllBytes(sidecar, bytes);
        File.WriteAllText(Path.Combine(folder.Path, "Recovered"), "not a directory");

        Assert.ThrowsAny<IOException>(() => ProjectFileService.PreserveUnmatchedSidecar(sidecar));
        Assert.Equal(bytes, File.ReadAllBytes(sidecar));
    }

    [Fact]
    public void DatabaseUpdateFailureKeepsThePreviousPngAndMetadata()
    {
        using var folder = new TemporaryFolder();
        var history = new HistoryStore(10, folder.Path);
        byte[] original = MakePng(15, 11, Color.Red);
        CaptureRecord record = history.Add(original, 15, 11, "region", "capture");
        history.SetOcrText(record.Id, "previous text");
        using (var connection = OpenDatabase(folder.Path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER reject_update BEFORE UPDATE ON captures BEGIN SELECT RAISE(FAIL, 'simulated failure'); END;";
            command.ExecuteNonQuery();
        }

        Assert.Throws<SqliteException>(() => history.UpdatePng(record.Id, MakePng(20, 14, Color.Blue), 20, 14, clearOcrText: true));

        Assert.Equal(original, File.ReadAllBytes(record.FilePath));
        CaptureRecord after = history.GetById(record.Id)!;
        Assert.Equal(15, after.Width);
        Assert.Equal(11, after.Height);
        Assert.Equal("previous text", after.OcrText);
        Assert.Equal(record.ImageRevision, after.ImageRevision);
        Assert.Equal(record.EditableProjectState, after.EditableProjectState);
        Assert.Empty(Directory.GetFiles(history.LibraryDirectory, "*.tmp"));
        Assert.Empty(Directory.GetFiles(history.LibraryDirectory, "*.bak"));
    }

    [Fact]
    public void CommitFailureAfterFileReplacementRestoresThePreviousPng()
    {
        using var folder = new TemporaryFolder();
        var history = new HistoryStore(10, folder.Path);
        byte[] original = MakePng(15, 11, Color.Red);
        CaptureRecord record = history.Add(original, 15, 11, "region", "capture");
        history.SetOcrText(record.Id, "previous text");

        Assert.Throws<IOException>(() => history.UpdatePngCore(record.Id, MakePng(20, 14, Color.Blue), 20, 14,
            clearOcrText: true, _ => throw new IOException("simulated commit failure")));

        Assert.Equal(original, File.ReadAllBytes(record.FilePath));
        CaptureRecord after = history.GetById(record.Id)!;
        Assert.Equal(15, after.Width);
        Assert.Equal(11, after.Height);
        Assert.Equal("previous text", after.OcrText);
        Assert.Equal(record.ImageRevision, after.ImageRevision);
        Assert.Equal(record.EditableProjectState, after.EditableProjectState);
        Assert.Empty(Directory.GetFiles(history.LibraryDirectory, "*.tmp"));
        Assert.Empty(Directory.GetFiles(history.LibraryDirectory, "*.bak"));
    }

    [Fact]
    public void LegacyDatabaseIsMigratedWithoutChangingExistingRows()
    {
        using var folder = new TemporaryFolder();
        using (var connection = OpenDatabase(folder.Path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE captures (id INTEGER PRIMARY KEY AUTOINCREMENT, timestamp TEXT NOT NULL,
                    file_path TEXT NOT NULL, width INTEGER NOT NULL, height INTEGER NOT NULL,
                    mode TEXT NOT NULL, title TEXT NOT NULL, ocr_text TEXT NOT NULL DEFAULT '');
                INSERT INTO captures (timestamp, file_path, width, height, mode, title, ocr_text)
                VALUES ('2026-01-01T00:00:00+00:00', 'old.png', 20, 10, 'region', 'old', 'old text');
                """;
            command.ExecuteNonQuery();
        }

        var history = new HistoryStore(10, folder.Path);
        CaptureRecord migrated = Assert.Single(history.GetRecent());
        Assert.Equal("old.png", migrated.FilePath);
        Assert.Equal("old text", migrated.OcrText);
        Assert.Equal(0, migrated.ImageRevision);
        Assert.Equal(-1, migrated.EditableProjectState);
        var reopened = new HistoryStore(10, folder.Path);
        Assert.Equal(-1, Assert.Single(reopened.GetRecent()).EditableProjectState);
    }

    [Fact]
    public void FileReplacementFailureRollsBackMetadataAndLeavesOriginalImage()
    {
        using var folder = new TemporaryFolder();
        var history = new HistoryStore(10, folder.Path);
        byte[] original = MakePng(15, 11, Color.Red);
        CaptureRecord record = history.Add(original, 15, 11, "region", "capture");
        history.SetOcrText(record.Id, "previous text");

        using (var locked = new FileStream(record.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsAny<IOException>(() => history.UpdatePng(record.Id, MakePng(20, 14, Color.Blue), 20, 14, clearOcrText: true));
        }

        Assert.Equal(original, File.ReadAllBytes(record.FilePath));
        CaptureRecord after = history.GetById(record.Id)!;
        Assert.Equal(15, after.Width);
        Assert.Equal(11, after.Height);
        Assert.Equal("previous text", after.OcrText);
        Assert.Empty(Directory.GetFiles(history.LibraryDirectory, "*.tmp"));
        Assert.Empty(Directory.GetFiles(history.LibraryDirectory, "*.bak"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SessionHandlesFailedUpdateWithoutReportingFalseSuccess(bool recordDisappears)
    {
        var store = new UpdateFailingStore(recordDisappears);
        CaptureRecord existing = store.Add([1], 10, 10, "region", "capture");
        var session = new EditorSessionController(store, existing);
        byte[] edited = MakePng(20, 15, Color.Blue);

        if (recordDisappears)
        {
            EditorSaveResult result = session.Save(edited, 20, 15);
            Assert.True(result.CreatedNew);
            Assert.NotEqual(existing.Id, result.Record.Id);
            Assert.Equal(result.Record.Id, session.CurrentRecord!.Id);
            Assert.Equal(2, store.AddCalls);
        }
        else
        {
            Assert.Throws<IOException>(() => session.Save(edited, 20, 15));
            Assert.Equal(existing.Id, session.CurrentRecord!.Id);
            Assert.Equal(1, store.AddCalls);
        }
    }

    private static byte[] RenderPng(EditorDocument document)
    {
        using Bitmap bitmap = document.Render();
        return ScreenCapture.ToPng(bitmap);
    }

    private static byte[] MakePng(int width, int height, Color color)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (Graphics graphics = Graphics.FromImage(bitmap)) graphics.Clear(color);
        return ScreenCapture.ToPng(bitmap);
    }

    private static SqliteConnection OpenDatabase(string directory)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "history.db"), Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    private sealed class UpdateFailingStore(bool removeRecord) : IEditorCaptureStore
    {
        private CaptureRecord? _record;
        private long _nextId = 1;
        public int AddCalls { get; private set; }

        public CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title)
        {
            AddCalls++;
            _record = new CaptureRecord { Id = _nextId++, Width = width, Height = height, Mode = mode, Title = title };
            return _record;
        }

        public bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false)
        {
            if (removeRecord) _record = null;
            return false;
        }

        public CaptureRecord? GetById(long id) => _record?.Id == id ? _record : null;
    }

    private sealed class ThrowingSidecar : IEditorProjectSidecarStore
    {
        public void SaveSidecar(string recordFilePath, byte[] png, IReadOnlyList<Annotation> annotations) =>
            throw new IOException("simulated sidecar failure");
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PrintSync-EditorSave-" + Guid.NewGuid().ToString("N"));
        public TemporaryFolder() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
