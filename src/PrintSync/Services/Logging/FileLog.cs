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
        lock (_gate)
        {
            if (_disposed) return new List<string>();
            try
            {
                EnsureWriterForToday();
                _writer?.Flush();

                var lines = new List<string>();
                string todayFile = FilePathFor(DateTime.Now);
                if (File.Exists(todayFile))
                {
                    using var fs = new FileStream(todayFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(fs, Encoding.UTF8);
                    string? line;
                    while ((line = reader.ReadLine()) is not null)
                    {
                        if (string.IsNullOrWhiteSpace(contains) ||
                            line.Contains(contains, StringComparison.OrdinalIgnoreCase))
                        {
                            lines.Add(line);
                        }
                    }
                }
                if (lines.Count > count) lines.RemoveRange(0, lines.Count - count);
                return lines;
            }
            catch
            {
                return new List<string>();
            }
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
