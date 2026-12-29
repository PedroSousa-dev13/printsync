using System.IO;
using Microsoft.Data.Sqlite;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;

namespace PrintSync.Services;

public sealed class CaptureRecord
{
    public long Id { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public string FilePath { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public string Mode { get; init; } = "";
    public string Title { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public string OcrText { get; init; } = "";
    /// <summary>Decoded QR/barcode text from the capture (M20.1), searchable in the Library.</summary>
    public string QrText { get; init; } = "";
    public long ImageRevision { get; init; }
    /// <summary>-1: legacy/unknown; 0: sidecar is not current; 1: sidecar was saved for this revision.</summary>
    public int EditableProjectState { get; init; } = -1;
}

public sealed class UploadRecord
{
    public long Id { get; init; }
    public long? CaptureId { get; init; }
    public string Provider { get; init; } = "";
    public string Url { get; init; } = "";
    public string DirectUrl { get; init; } = "";
    public string RemoteId { get; init; } = "";
    public string DeleteToken { get; init; } = "";
    public string FileName { get; init; } = "";
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
}

/// <summary>
/// Local capture library: PNG files in %LocalAppData%\PrintSync\Library indexed by SQLite.
/// Keeps at most <see cref="MaxItems"/> newest captures (FIFO).
/// </summary>
public sealed class HistoryStore
{
    public string LibraryDirectory { get; }
    private readonly string _connectionString;
    public int MaxItems { get; set; }

    public HistoryStore(int maxItems, string? dataDirectory = null)
    {
        MaxItems = Math.Max(1, maxItems);
        string directory = dataDirectory ?? AppSettings.DataDirectory;
        Directory.CreateDirectory(directory);
        LibraryDirectory = Path.Combine(directory, "Library");
        Directory.CreateDirectory(LibraryDirectory);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "history.db"),
            Pooling = false,
            DefaultTimeout = 5
        }.ToString();
        Initialize();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        // Wait briefly instead of failing when the background OCR indexer and the UI write at the same time.
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void Initialize()
    {
        using var conn = Open();
        using (var wal = conn.CreateCommand())
        {
            // WAL lets the background OCR indexer write while the UI keeps reading the library.
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            wal.ExecuteScalar();
        }
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS captures (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp TEXT NOT NULL,
                file_path TEXT NOT NULL,
                width INTEGER NOT NULL,
                height INTEGER NOT NULL,
                mode TEXT NOT NULL,
                title TEXT NOT NULL,
                ocr_text TEXT NOT NULL DEFAULT '',
                image_revision INTEGER NOT NULL DEFAULT 0,
                project_state INTEGER NOT NULL DEFAULT -1
            );
            """;
        cmd.ExecuteNonQuery();

        // Add fields to existing databases without changing previous captures or sidecars.
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var migration = conn.BeginTransaction())
        {
            using (var info = conn.CreateCommand())
            {
                info.Transaction = migration;
                info.CommandText = "PRAGMA table_info(captures);";
                using var reader = info.ExecuteReader();
                while (reader.Read()) columns.Add(reader.GetString(1));
            }
            void AddColumn(string name, string sql)
            {
                if (columns.Contains(name)) return;
                using var alter = conn.CreateCommand();
                alter.Transaction = migration;
                alter.CommandText = sql;
                alter.ExecuteNonQuery();
            }
            AddColumn("ocr_text", "ALTER TABLE captures ADD COLUMN ocr_text TEXT NOT NULL DEFAULT ''; ");
            AddColumn("image_revision", "ALTER TABLE captures ADD COLUMN image_revision INTEGER NOT NULL DEFAULT 0;");
            AddColumn("project_state", "ALTER TABLE captures ADD COLUMN project_state INTEGER NOT NULL DEFAULT -1;");
            AddColumn("process_name", "ALTER TABLE captures ADD COLUMN process_name TEXT NOT NULL DEFAULT '';");
            AddColumn("qr_text", "ALTER TABLE captures ADD COLUMN qr_text TEXT NOT NULL DEFAULT '';");
            migration.Commit();
        }

        using (var uploadsCmd = conn.CreateCommand())
        {
            uploadsCmd.CommandText = """
                CREATE TABLE IF NOT EXISTS uploads (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    capture_id INTEGER NULL,
                    provider TEXT NOT NULL,
                    url TEXT NOT NULL DEFAULT '',
                    direct_url TEXT NOT NULL DEFAULT '',
                    remote_id TEXT NOT NULL DEFAULT '',
                    delete_token TEXT NOT NULL DEFAULT '',
                    file_name TEXT NOT NULL DEFAULT '',
                    timestamp TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_uploads_timestamp ON uploads(id DESC);
                """;
            uploadsCmd.ExecuteNonQuery();
        }
    }

    public UploadRecord AddUpload(UploadRecord record)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO uploads (capture_id, provider, url, direct_url, remote_id, delete_token, file_name, timestamp)
            VALUES ($capId, $provider, $url, $directUrl, $remoteId, $deleteToken, $fileName, $ts);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$capId", record.CaptureId.HasValue ? record.CaptureId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$provider", record.Provider ?? "");
        cmd.Parameters.AddWithValue("$url", record.Url ?? "");
        cmd.Parameters.AddWithValue("$directUrl", record.DirectUrl ?? "");
        cmd.Parameters.AddWithValue("$remoteId", record.RemoteId ?? "");
        cmd.Parameters.AddWithValue("$deleteToken", record.DeleteToken ?? "");
        cmd.Parameters.AddWithValue("$fileName", record.FileName ?? "");
        cmd.Parameters.AddWithValue("$ts", record.Timestamp.ToString("O"));
        long id = (long)(cmd.ExecuteScalar() ?? 0L);

        return new UploadRecord
        {
            Id = id,
            CaptureId = record.CaptureId,
            Provider = record.Provider ?? "",
            Url = record.Url ?? "",
            DirectUrl = record.DirectUrl ?? "",
            RemoteId = record.RemoteId ?? "",
            DeleteToken = record.DeleteToken ?? "",
            FileName = record.FileName ?? "",
            Timestamp = record.Timestamp
        };
    }

    public IReadOnlyList<UploadRecord> GetRecentUploads(int limit = 20)
    {
        var list = new List<UploadRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, capture_id, provider, url, direct_url, remote_id, delete_token, file_name, timestamp
            FROM uploads ORDER BY id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new UploadRecord
            {
                Id = reader.GetInt64(0),
                CaptureId = reader.IsDBNull(1) ? null : reader.GetInt64(1),
                Provider = reader.GetString(2),
                Url = reader.GetString(3),
                DirectUrl = reader.GetString(4),
                RemoteId = reader.GetString(5),
                DeleteToken = reader.GetString(6),
                FileName = reader.GetString(7),
                Timestamp = DateTimeOffset.Parse(reader.GetString(8))
            });
        }
        return list;
    }

    /// <summary>Deletes only the local history row (remote deletion is a separate, explicit action).</summary>
    public void DeleteUpload(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM uploads WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes all upload-history rows (local only; never deletes remote images).</summary>
    public void ClearUploads()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM uploads;";
        cmd.ExecuteNonQuery();
    }

    /// <summary>Keeps only the newest <paramref name="maxItems"/> upload records (independent of capture Library retention).</summary>
    public void TrimUploads(int maxItems)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM uploads WHERE id NOT IN (SELECT id FROM uploads ORDER BY id DESC LIMIT $max);";
        cmd.Parameters.AddWithValue("$max", Math.Max(1, maxItems));
        cmd.ExecuteNonQuery();
    }

    public string? GetLatestCaptureFilePath()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path FROM captures ORDER BY id DESC LIMIT 1;";
        return cmd.ExecuteScalar() as string;
    }

    public CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title, string? processName = null)
    {
        var now = DateTimeOffset.Now;
        string fileName = $"PrintSync_{now:yyyy-MM-dd_HH-mm-ss}-{now.Millisecond:000}-{Guid.NewGuid():N}.png";
        string filePath = Path.Combine(LibraryDirectory, fileName);
        bool fileCreated = false;
        bool indexed = false;
        long id = 0;
        try
        {
            using (var file = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                fileCreated = true;
                file.Write(pngBytes);
            }

            using var conn = Open();
            using var transaction = conn.BeginTransaction();
            using var cmd = conn.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = """
                INSERT INTO captures (timestamp, file_path, width, height, mode, title, process_name, image_revision, project_state)
                VALUES ($ts, $path, $w, $h, $mode, $title, $proc, 1, 0);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", now.ToString("O"));
            cmd.Parameters.AddWithValue("$path", filePath);
            cmd.Parameters.AddWithValue("$w", width);
            cmd.Parameters.AddWithValue("$h", height);
            cmd.Parameters.AddWithValue("$mode", mode);
            cmd.Parameters.AddWithValue("$title", title ?? "");
            cmd.Parameters.AddWithValue("$proc", processName ?? "");
            id = (long)(cmd.ExecuteScalar() ?? 0L);
            if (id <= 0) throw new InvalidOperationException(Localizer.Instance.Get("Error_HistoryIndexFailed"));
            transaction.Commit();
            indexed = true;
        }
        catch
        {
            if (fileCreated && !indexed) TryDeleteFile(filePath);
            throw;
        }

        var record = new CaptureRecord
        {
            Id = id,
            Timestamp = now,
            FilePath = filePath,
            Width = width,
            Height = height,
            Mode = mode,
            Title = title ?? "",
            ProcessName = processName ?? "",
            OcrText = "",
            ImageRevision = 1,
            EditableProjectState = 0
        };
        try { Trim(); }
        catch (Exception ex) { AppLog.Warn("Could not trim the capture Library after saving", ex); }
        return record;
    }

    public IReadOnlyList<CaptureRecord> GetRecent(int limit = 100)
    {
        var list = new List<CaptureRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp, file_path, width, height, mode, title, ocr_text, image_revision, project_state, process_name, qr_text
            FROM captures ORDER BY id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(ReadCapture(reader));
        }
        return list;
    }

    /// <summary>Captures without OCR text yet (excluding Ignored entries), newest first, for background backfill.</summary>
    public IReadOnlyList<CaptureRecord> GetUnindexedRecords(int limit = 500)
    {
        var list = new List<CaptureRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp, file_path, width, height, mode, title, ocr_text, image_revision, project_state, process_name, qr_text
            FROM captures WHERE ocr_text = '' AND mode != 'Ignored' ORDER BY id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(ReadCapture(reader));
        return list;
    }

    public CaptureRecord? GetById(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp, file_path, width, height, mode, title, ocr_text, image_revision, project_state, process_name, qr_text
            FROM captures WHERE id = $id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadCapture(reader) : null;
    }

    private static CaptureRecord ReadCapture(Microsoft.Data.Sqlite.SqliteDataReader reader) => new()
    {
        Id = reader.GetInt64(0),
        Timestamp = DateTimeOffset.Parse(reader.GetString(1)),
        FilePath = reader.GetString(2),
        Width = reader.GetInt32(3),
        Height = reader.GetInt32(4),
        Mode = reader.GetString(5),
        Title = reader.GetString(6),
        OcrText = reader.GetString(7),
        ImageRevision = reader.GetInt64(8),
        EditableProjectState = reader.GetInt32(9),
        ProcessName = reader.GetString(10),
        QrText = reader.GetString(11)
    };

    /// <summary>
    /// Replaces the PNG of an existing capture and updates its dimensions without creating a new row.
    /// The original is retained until the database transaction commits; failures restore it where possible.
    /// Preserves ocr_text unless
    /// <paramref name="clearOcrText"/> is true (pass true when a background OCR indexer will re-index it).
    /// Returns false when <paramref name="id"/> does not exist.
    /// </summary>
    public bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false) =>
        UpdatePngCore(id, png, width, height, clearOcrText, static transaction => transaction.Commit());

    internal bool UpdatePngCore(long id, byte[] png, int width, int height, bool clearOcrText, Action<SqliteTransaction> commitTransaction)
    {
        ArgumentNullException.ThrowIfNull(commitTransaction);
        if (png is null || png.Length == 0 || width <= 0 || height <= 0) return false;

        using var conn = Open();
        using var transaction = conn.BeginTransaction();
        string? path = null;
        string? tmpPath = null;
        string? backupPath = null;
        bool tempCreated = false;
        bool backupCreated = false;
        bool replaced = false;
        bool committed = false;
        try
        {
            using (var select = conn.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = "SELECT file_path FROM captures WHERE id = $id;";
                select.Parameters.AddWithValue("$id", id);
                path = select.ExecuteScalar() as string;
            }
            if (string.IsNullOrWhiteSpace(path)) return false;

            string directory = Path.GetDirectoryName(path) ?? LibraryDirectory;
            Directory.CreateDirectory(directory);
            string unique = Guid.NewGuid().ToString("N");
            tmpPath = Path.Combine(directory, $".{unique}.tmp");
            backupPath = Path.Combine(directory, $".{unique}.bak");
            using (var file = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                tempCreated = true;
                file.Write(png);
            }

            using (var update = conn.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = clearOcrText
                    ? "UPDATE captures SET width = $w, height = $h, ocr_text = '', image_revision = image_revision + 1, project_state = 0 WHERE id = $id;"
                    : "UPDATE captures SET width = $w, height = $h, image_revision = image_revision + 1, project_state = 0 WHERE id = $id;";
                update.Parameters.AddWithValue("$w", width);
                update.Parameters.AddWithValue("$h", height);
                update.Parameters.AddWithValue("$id", id);
                if (update.ExecuteNonQuery() <= 0) return false;
            }

            if (File.Exists(path))
            {
                if (File.Exists(backupPath)) throw new IOException(Localizer.Instance.Get("Error_HistoryBackupNameInUse"));
                File.Replace(tmpPath, path, backupPath, ignoreMetadataErrors: true);
                backupCreated = true;
            }
            else
            {
                File.Move(tmpPath, path, overwrite: false);
            }
            tempCreated = false;
            replaced = true;
            commitTransaction(transaction);
            committed = true;
            return true;
        }
        catch (Exception ex)
        {
            if (replaced && !committed && backupCreated && path is not null && backupPath is not null)
            {
                try
                {
                    File.Move(backupPath, path, overwrite: true);
                    backupCreated = false;
                }
                catch (Exception restoreException)
                {
                    AppLog.Error($"Failed to restore the previous Library image; backup retained at '{backupPath}'", restoreException);
                    throw new IOException(Localizer.Instance.Format("Error_HistoryRestoreBackupFailed", backupPath), ex);
                }
            }
            throw;
        }
        finally
        {
            if (tempCreated) TryDeleteFile(tmpPath);
            if (committed && backupCreated) TryDeleteFile(backupPath);
        }
    }

    /// <summary>Marks a sidecar current only if the underlying image has not changed since it was saved.</summary>
    public bool MarkEditableProjectSaved(long id, long imageRevision)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE captures SET project_state = 1 WHERE id = $id AND image_revision = $revision;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$revision", imageRevision);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Prevents an uncertain sidecar from being reopened as current.</summary>
    public void InvalidateEditableProject(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE captures SET project_state = 0 WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Stores (or replaces) the OCR text extracted for a capture, used by history search.</summary>
    public void SetOcrText(long id, string text)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE captures SET ocr_text = $text WHERE id = $id;";
        cmd.Parameters.AddWithValue("$text", text ?? "");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Stores decoded QR/barcode text for a capture (M20.1), used by history search.</summary>
    public void SetQrText(long id, string text)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE captures SET qr_text = $text WHERE id = $id;";
        cmd.Parameters.AddWithValue("$text", text ?? "");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        string? path = null;
        using (var conn = Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT file_path FROM captures WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            path = cmd.ExecuteScalar() as string;
            cmd.CommandText = "DELETE FROM captures WHERE id = $id;";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "UPDATE uploads SET capture_id = NULL WHERE capture_id = $id;";
            cmd.ExecuteNonQuery();
        }
        DeleteFilesForRecord(path);
    }

    /// <summary>Applies the current <see cref="MaxItems"/> retention limit immediately.</summary>
    public void Trim()
    {
        var stale = new List<(long Id, string Path)>();
        using (var conn = Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, file_path FROM captures
                WHERE id NOT IN (SELECT id FROM captures ORDER BY id DESC LIMIT $max);
                """;
            cmd.Parameters.AddWithValue("$max", MaxItems);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) stale.Add((reader.GetInt64(0), reader.GetString(1)));
        }
        if (stale.Count == 0) return;

        using var conn2 = Open();
        foreach (var (id, path) in stale)
        {
            using var del = conn2.CreateCommand();
            del.CommandText = "DELETE FROM captures WHERE id = $id;";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
            using var unlinkUploads = conn2.CreateCommand();
            unlinkUploads.CommandText = "UPDATE uploads SET capture_id = NULL WHERE capture_id = $id;";
            unlinkUploads.Parameters.AddWithValue("$id", id);
            unlinkUploads.ExecuteNonQuery();
            DeleteFilesForRecord(path);
        }
    }

    /// <summary>Deletes a capture's PNG and its optional .psync editable sidecar (never leaves orphan files).</summary>
    internal static void DeleteFilesForRecord(string? filePath)
    {
        TryDeleteFile(filePath);
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            try { TryDeleteFile(Path.ChangeExtension(filePath, ".psync")); }
            catch (Exception ex) { AppLog.Warn($"Could not delete editable sidecar for '{filePath}': {ex.Message}"); }
        }
    }

    private static void TryDeleteFile(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            // A locked or already deleted file must not break history operations.
            AppLog.Warn($"Could not delete Library file '{path}': {ex.Message}");
        }
    }
}
