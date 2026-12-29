using System.Drawing;
using System.IO;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Editor;

/// <summary>Minimal storage surface used by the editor session so it can be unit-tested with fakes.</summary>
public interface IEditorCaptureStore
{
    CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title);
    bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false);
    CaptureRecord? GetById(long id);
    bool MarkEditableProjectSaved(long id, long imageRevision) => true;
    void InvalidateEditableProject(long id) { }
}

/// <summary>Adapts the real SQLite <see cref="HistoryStore"/> to <see cref="IEditorCaptureStore"/>.</summary>
public sealed class HistoryEditorCaptureStore(HistoryStore store) : IEditorCaptureStore
{
    public CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title) =>
        store.Add(pngBytes, width, height, mode, title);

    public bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false) =>
        store.UpdatePng(id, png, width, height, clearOcrText);

    public CaptureRecord? GetById(long id) => store.GetById(id);

    public bool MarkEditableProjectSaved(long id, long imageRevision) => store.MarkEditableProjectSaved(id, imageRevision);

    public void InvalidateEditableProject(long id) => store.InvalidateEditableProject(id);
}

/// <summary>Optional hook for saving editable sidecar files (M14 .psync projects).</summary>
public interface IEditorProjectSidecarStore
{
    void SaveSidecar(string recordFilePath, byte[] png, IReadOnlyList<Annotation> annotations);

    /// <summary>Persists the complete editable document when the implementation supports project files.</summary>
    void SaveSidecar(string recordFilePath, EditorDocument document)
    {
        using Bitmap rendered = document.Render();
        using var stream = new MemoryStream();
        rendered.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        SaveSidecar(recordFilePath, stream.ToArray(), document.Annotations);
    }

    /// <summary>Persists an editable document and associates it with the rendered Library PNG.</summary>
    void SaveSidecar(string recordFilePath, byte[] png, EditorDocument document) =>
        SaveSidecar(recordFilePath, document);
}

public enum EditorCloseChoice { Save, Discard, ContinueEditing }

public enum EditorCloseAction { SaveAndClose, DiscardAndClose, StayOpen }

public sealed record EditorSaveResult(CaptureRecord Record, bool CreatedNew, bool UpdatedExisting, string? SidecarError = null);

/// <summary>
/// Coordinates persistence of an editor session so repeated Saves update the Library entry in place
/// (via <see cref="IEditorCaptureStore.UpdatePng"/>) instead of appending duplicate "Edited" rows.
/// If the editor started without a Library record, the first Save creates one and stores its id so
/// subsequent Saves update it. Also tracks the non-destructive <see cref="EditorDocument"/> snapshot
/// for Save/Apply semantics.
/// </summary>
public sealed class EditorSessionController
{
    private readonly IEditorCaptureStore _store;
    private readonly string _mode;
    private readonly string _title;
    private readonly Func<bool>? _clearOcrTextProvider;
    private readonly IEditorProjectSidecarStore? _sidecarStore;

    public EditorSessionController(
        IEditorCaptureStore store,
        CaptureRecord? record = null,
        string mode = "Edited",
        string title = "",
        Func<bool>? clearOcrTextProvider = null,
        IEditorProjectSidecarStore? sidecarStore = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        CurrentRecord = record;
        _mode = string.IsNullOrWhiteSpace(mode) ? "Edited" : mode;
        _title = title ?? "";
        _clearOcrTextProvider = clearOcrTextProvider;
        _sidecarStore = sidecarStore;
    }

    public CaptureRecord? CurrentRecord { get; private set; }

    /// <summary>Saves to the current Library record (creating it once if needed, then updating in place).</summary>
    public EditorSaveResult Save(byte[] png, int width, int height, IReadOnlyList<Annotation>? annotations = null, EditorDocument? document = null)
    {
        ValidateArgs(png, width, height);
        bool clearOcr = _clearOcrTextProvider?.Invoke() ?? false;

        // Create new only if we never had a record, or the record was deleted externally in the meantime.
        bool existsInStore = CurrentRecord is not null && _store.GetById(CurrentRecord.Id) is not null;
        if (CurrentRecord is null || !existsInStore)
        {
            CaptureRecord created = _store.Add(png, width, height, _mode, _title);
            CurrentRecord = created;
            string? err1 = TrySaveSidecar(created, png, annotations, document);
            created = RefreshRecord(created);
            return new EditorSaveResult(created, CreatedNew: true, UpdatedExisting: false, err1);
        }

        long id = CurrentRecord!.Id;
        if (!_store.UpdatePng(id, png, width, height, clearOcr))
        {
            if (_store.GetById(id) is not null)
                throw new IOException(Localizer.Instance.Get("Editor_Error_LibraryUpdateFailed"));
            return CreateReplacement(png, width, height, annotations, document);
        }

        CaptureRecord? updated = _store.GetById(id);
        if (updated is null)
            return CreateReplacement(png, width, height, annotations, document);
        CurrentRecord = updated;
        string? err2 = TrySaveSidecar(updated, png, annotations, document);
        updated = RefreshRecord(updated);
        return new EditorSaveResult(updated, CreatedNew: false, UpdatedExisting: true, err2);
    }

    /// <summary>Always creates a brand-new Library record and makes it the current target for later Saves.</summary>
    public EditorSaveResult SaveAsNew(byte[] png, int width, int height, IReadOnlyList<Annotation>? annotations = null, EditorDocument? document = null)
    {
        ValidateArgs(png, width, height);
        CaptureRecord created = _store.Add(png, width, height, _mode, _title);
        CurrentRecord = created;
        string? err = TrySaveSidecar(created, png, annotations, document);
        created = RefreshRecord(created);
        return new EditorSaveResult(created, CreatedNew: true, UpdatedExisting: false, err);
    }

    public static EditorCloseAction ResolveCloseChoice(EditorCloseChoice choice) => choice switch
    {
        EditorCloseChoice.Save => EditorCloseAction.SaveAndClose,
        EditorCloseChoice.Discard => EditorCloseAction.DiscardAndClose,
        _ => EditorCloseAction.StayOpen
    };

    private string? TrySaveSidecar(CaptureRecord record, byte[] png, IReadOnlyList<Annotation>? annotations, EditorDocument? document)
    {
        if (_sidecarStore is null) return null;
        try
        {
            if (document is not null) _sidecarStore.SaveSidecar(record.FilePath, png, document);
            else _sidecarStore.SaveSidecar(record.FilePath, png, annotations ?? Array.Empty<Annotation>());
            if (!_store.MarkEditableProjectSaved(record.Id, record.ImageRevision))
                throw new IOException(Localizer.Instance.Get("Editor_Error_ProjectSidecarStale"));
            return null;
        }
        catch (Exception ex)
        {
            try { _store.InvalidateEditableProject(record.Id); }
            catch (Exception invalidateEx) { AppLog.Warn("Could not invalidate the editable project after sidecar save failure", invalidateEx); }
            return ex.Message; // sidecar failure never loses the rendered PNG save
        }
    }

    private EditorSaveResult CreateReplacement(byte[] png, int width, int height, IReadOnlyList<Annotation>? annotations, EditorDocument? document)
    {
        CaptureRecord created = _store.Add(png, width, height, _mode, _title);
        CurrentRecord = created;
        string? error = TrySaveSidecar(created, png, annotations, document);
        created = RefreshRecord(created);
        return new EditorSaveResult(created, CreatedNew: true, UpdatedExisting: false, error);
    }

    private CaptureRecord RefreshRecord(CaptureRecord fallback)
    {
        CaptureRecord current = _store.GetById(fallback.Id)
            ?? throw new IOException(Localizer.Instance.Get("Editor_Error_LibraryRecordRemoved"));
        CurrentRecord = current;
        return current;
    }

    private static void ValidateArgs(byte[] png, int width, int height)
    {
        if (png is null || png.Length == 0) throw new ArgumentException("PNG bytes cannot be empty.", nameof(png));
        if (width <= 0 || height <= 0) throw new ArgumentException("Dimensions must be positive.");
    }
}
