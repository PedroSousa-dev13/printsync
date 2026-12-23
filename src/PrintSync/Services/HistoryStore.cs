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
                title TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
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
            Title = title ?? ""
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
            SELECT id, timestamp, file_path, width, height, mode, title
            FROM captures ORDER BY id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new CaptureRecord
            {
                Id = reader.GetInt64(0),
                Timestamp = DateTimeOffset.Parse(reader.GetString(1)),
                FilePath = reader.GetString(2),
                Width = reader.GetInt32(3),
                Height = reader.GetInt32(4),
                Mode = reader.GetString(5),
                Title = reader.GetString(6)
            });
        }
        return list;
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
        }
        TryDeleteFile(path);
    }

    private void Trim()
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
            TryDeleteFile(path);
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
