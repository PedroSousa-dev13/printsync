using System.Drawing;

namespace PrintSync.Services.Editor;

/// <summary>Minimal storage surface used by the editor session so it can be unit-tested with fakes.</summary>
public interface IEditorCaptureStore
{
    CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title);
    bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false);
    CaptureRecord? GetById(long id);
}

/// <summary>Adapts the real SQLite <see cref="HistoryStore"/> to <see cref="IEditorCaptureStore"/>.</summary>
public sealed class HistoryEditorCaptureStore(HistoryStore store) : IEditorCaptureStore
{
    public CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title) =>
        store.Add(pngBytes, width, height, mode, title);

    public bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false) =>
        store.UpdatePng(id, png, width, height, clearOcrText);

    public CaptureRecord? GetById(long id) => store.GetById(id);
}

/// <summary>Optional hook for saving editable sidecar files (M14 .psync projects).</summary>
public interface IEditorProjectSidecarStore
{
    void SaveSidecar(string recordFilePath, byte[] png, IReadOnlyList<Annotation> annotations);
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
    public EditorSaveResult Save(byte[] png, int width, int height, IReadOnlyList<Annotation>? annotations = null)
    {
        ValidateArgs(png, width, height);
        bool clearOcr = _clearOcrTextProvider?.Invoke() ?? false;

        // Create new only if we never had a record, or the record was deleted externally in the meantime.
        bool existsInStore = CurrentRecord is not null && _store.GetById(CurrentRecord.Id) is not null;
        if (CurrentRecord is null || !existsInStore)
        {
            CaptureRecord created = _store.Add(png, width, height, _mode, _title);
            CurrentRecord = created;
            string? err1 = TrySaveSidecar(created, png, annotations);
            return new EditorSaveResult(created, CreatedNew: true, UpdatedExisting: false, err1);
        }

        long id = CurrentRecord!.Id;
        _store.UpdatePng(id, png, width, height, clearOcr);
        CaptureRecord updated = _store.GetById(id) ?? new CaptureRecord
        {
            Id = CurrentRecord.Id,
            Timestamp = CurrentRecord.Timestamp,
            FilePath = CurrentRecord.FilePath,
            Mode = CurrentRecord.Mode,
            Title = CurrentRecord.Title,
            OcrText = CurrentRecord.OcrText,
            Width = width,
            Height = height
        };
        CurrentRecord = updated;
        string? err2 = TrySaveSidecar(updated, png, annotations);
        return new EditorSaveResult(updated, CreatedNew: false, UpdatedExisting: true, err2);
    }

    /// <summary>Always creates a brand-new Library record and makes it the current target for later Saves.</summary>
    public EditorSaveResult SaveAsNew(byte[] png, int width, int height, IReadOnlyList<Annotation>? annotations = null)
    {
        ValidateArgs(png, width, height);
        CaptureRecord created = _store.Add(png, width, height, _mode, _title);
        CurrentRecord = created;
        string? err = TrySaveSidecar(created, png, annotations);
        return new EditorSaveResult(created, CreatedNew: true, UpdatedExisting: false, err);
    }

    public static EditorCloseAction ResolveCloseChoice(EditorCloseChoice choice) => choice switch
    {
        EditorCloseChoice.Save => EditorCloseAction.SaveAndClose,
        EditorCloseChoice.Discard => EditorCloseAction.DiscardAndClose,
        _ => EditorCloseAction.StayOpen
    };

    private string? TrySaveSidecar(CaptureRecord record, byte[] png, IReadOnlyList<Annotation>? annotations)
    {
        if (_sidecarStore is null) return null;
        try
        {
            _sidecarStore.SaveSidecar(record.FilePath, png, annotations ?? Array.Empty<Annotation>());
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message; // sidecar failure never loses the rendered PNG save
        }
    }

    private static void ValidateArgs(byte[] png, int width, int height)
    {
        if (png is null || png.Length == 0) throw new ArgumentException("PNG bytes cannot be empty.", nameof(png));
        if (width <= 0 || height <= 0) throw new ArgumentException("Dimensions must be positive.");
    }
}
