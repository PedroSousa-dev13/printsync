using System.IO;
using Microsoft.Data.Sqlite;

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
    public string OcrText { get; init; } = "";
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
            Pooling = false
        }.ToString();
        Initialize();
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void Initialize()
    {
        using var conn = Open();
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
                ocr_text TEXT NOT NULL DEFAULT ''
            );
            """;
        cmd.ExecuteNonQuery();

        // Databases created before OCR support need the ocr_text column added.
        bool hasOcrColumn = false;
        using (var info = conn.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(captures);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "ocr_text", StringComparison.OrdinalIgnoreCase))
                {
                    hasOcrColumn = true;
                    break;
                }
            }
        }
        if (!hasOcrColumn)
        {
            using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE captures ADD COLUMN ocr_text TEXT NOT NULL DEFAULT '';";
            alter.ExecuteNonQuery();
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

    public string? GetLatestCaptureFilePath()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT file_path FROM captures ORDER BY id DESC LIMIT 1;";
        return cmd.ExecuteScalar() as string;
    }

    public CaptureRecord Add(byte[] pngBytes, int width, int height, string mode, string title)
    {
        var now = DateTimeOffset.Now;
        string fileName = $"PrintSync_{now:yyyy-MM-dd_HH-mm-ss}-{now.Millisecond:000}.png";
        string filePath = Path.Combine(LibraryDirectory, fileName);
        File.WriteAllBytes(filePath, pngBytes);

        long id;
        using (var conn = Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                INSERT INTO captures (timestamp, file_path, width, height, mode, title)
                VALUES ($ts, $path, $w, $h, $mode, $title);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$ts", now.ToString("O"));
            cmd.Parameters.AddWithValue("$path", filePath);
            cmd.Parameters.AddWithValue("$w", width);
            cmd.Parameters.AddWithValue("$h", height);
            cmd.Parameters.AddWithValue("$mode", mode);
            cmd.Parameters.AddWithValue("$title", title ?? "");
            id = (long)(cmd.ExecuteScalar() ?? 0L);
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
            OcrText = ""
        };
        Trim();
        return record;
    }

    public IReadOnlyList<CaptureRecord> GetRecent(int limit = 100)
    {
        var list = new List<CaptureRecord>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp, file_path, width, height, mode, title, ocr_text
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

    public CaptureRecord? GetById(long id)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp, file_path, width, height, mode, title, ocr_text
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
        OcrText = reader.GetString(7)
    };

    /// <summary>
    /// Replaces the PNG file of an existing capture atomically (via a sibling temp file + File.Move)
    /// and updates its dimensions without creating a new row. Preserves ocr_text unless
    /// <paramref name="clearOcrText"/> is true (pass true when a background OCR indexer will re-index it).
    /// Returns false when <paramref name="id"/> does not exist.
    /// </summary>
    public bool UpdatePng(long id, byte[] png, int width, int height, bool clearOcrText = false)
    {
        if (png is null || png.Length == 0 || width <= 0 || height <= 0) return false;

        string? path;
        using (var conn = Open())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT file_path FROM captures WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            path = cmd.ExecuteScalar() as string;
        }
        if (string.IsNullOrWhiteSpace(path)) return false;

        string directory = Path.GetDirectoryName(path) ?? LibraryDirectory;
        Directory.CreateDirectory(directory);
        string tmpPath = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tmpPath, png);
            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tmpPath);
            throw;
        }

        using (var conn2 = Open())
        using (var update = conn2.CreateCommand())
        {
            update.CommandText = clearOcrText
                ? "UPDATE captures SET width = $w, height = $h, ocr_text = '' WHERE id = $id;"
                : "UPDATE captures SET width = $w, height = $h WHERE id = $id;";
            update.Parameters.AddWithValue("$w", width);
            update.Parameters.AddWithValue("$h", height);
            update.Parameters.AddWithValue("$id", id);
            return update.ExecuteNonQuery() > 0;
        }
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
            try { TryDeleteFile(Path.ChangeExtension(filePath, ".psync")); } catch { }
        }
    }

    private static void TryDeleteFile(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A locked or already deleted file must not break history operations.
        }
    }
}
