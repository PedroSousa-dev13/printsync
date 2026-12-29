using System.Globalization;
using System.IO;
using System.Text;

namespace PrintSync.Services.Logging;

/// <summary>
/// Thread-safe, synchronous-flush rolling file log (one file per local day). Files are opened
/// with FileShare.ReadWrite so log viewers and support scripts can read them live.
/// </summary>
public sealed class FileLog : IDisposable
{
    private const int MaxReadTailBytes = 8 * 1024 * 1024;
    private readonly string _directory;
    private readonly int _maxDays;
    private readonly object _gate = new();
    private FileStream? _stream;
    private StreamWriter? _writer;
    private DateTime _currentDate;
    private bool _disposed;

    public FileLog(string directory, int maxDays = 14)
    {
        _directory = directory ?? throw new ArgumentNullException(nameof(directory));
        _maxDays = Math.Max(1, maxDays);
        Directory.CreateDirectory(_directory);
        CleanupOldFiles();
    }

    public string DirectoryPath => _directory;

    public void Write(string level, string message, Exception? exception = null)
    {
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                EnsureWriterForToday();
                string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                int threadId = Environment.CurrentManagedThreadId;
                string safeMessage = AppLog.RedactSecrets(message ?? "");
                string line = exception is null
                    ? $"{timestamp} [{level.ToUpperInvariant()}] [T{threadId}] {safeMessage}"
                    : $"{timestamp} [{level.ToUpperInvariant()}] [T{threadId}] {safeMessage}{Environment.NewLine}   {AppLog.RedactSecrets(exception.ToString())}";
                _writer!.WriteLine(line);
                _writer.Flush();
            }
            catch
            {
                // Logging must never throw into application code.
            }
        }
    }

    public List<string> ReadRecentLines(int count, string? contains = null)
    {
        if (count <= 0) return new List<string>();

        string? todayFile;
        lock (_gate)
        {
            if (_disposed) return new List<string>();
            try
            {
                EnsureWriterForToday();
                _writer?.Flush();
                todayFile = FilePathFor(_currentDate);
            }
            catch
            {
                return new List<string>();
            }
        }

        try
        {
            if (!File.Exists(todayFile)) return new List<string>();
            using var fs = new FileStream(todayFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool discardFirstLine = false;
            if (fs.Length > MaxReadTailBytes)
            {
                long start = fs.Length - MaxReadTailBytes;
                if (start > 0)
                {
                    fs.Seek(start - 1, SeekOrigin.Begin);
                    int previous = fs.ReadByte();
                    discardFirstLine = previous != '\n' && previous != '\r';
                }
                fs.Seek(start, SeekOrigin.Begin);
            }

            using var reader = new StreamReader(fs, Encoding.UTF8);
            if (discardFirstLine) reader.ReadLine();

            var lines = new Queue<string>();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(contains) ||
                    line.Contains(contains, StringComparison.OrdinalIgnoreCase))
                {
                    lines.Enqueue(line);
                    if (lines.Count > count) lines.Dequeue();
                }
            }
            return new List<string>(lines);
        }
        catch
        {
            return new List<string>();
        }
    }

    private string FilePathFor(DateTime date) =>
        Path.Combine(_directory, $"PrintSync-{date:yyyyMMdd}.log");

    private void EnsureWriterForToday()
    {
        DateTime today = DateTime.Now.Date;
        if (_writer is not null && _currentDate == today) return;

        _writer?.Dispose();
        _stream?.Dispose();
        _writer = null;
        _stream = null;

        _currentDate = today;
        string path = FilePathFor(today);
        _stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _writer = new StreamWriter(_stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };
    }

    private void CleanupOldFiles()
    {
        try
        {
            DateTime cutoff = DateTime.Now.AddDays(-_maxDays);
            foreach (string file in Directory.EnumerateFiles(_directory, "PrintSync-*.log"))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff) File.Delete(file);
                }
                catch { }
            }
        }
        catch { }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _writer?.Flush(); } catch { }
            _writer?.Dispose();
            _stream?.Dispose();
            _writer = null;
            _stream = null;
        }
    }
}
