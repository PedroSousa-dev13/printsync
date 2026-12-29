using System.Collections.Concurrent;
using System.IO;
using System.Threading.Channels;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Ocr;

/// <summary>
/// Indexes Library captures with OCR in the background so Library search works without manual OCR.
/// Live captures use a bounded channel (oldest dropped when full); backfill uses a separate FIFO
/// queue so a long backfill is never truncated. PauseScope() suspends indexing during captures.
/// </summary>
public sealed class BackgroundOcrIndexer : IDisposable
{
    private readonly record struct IndexItem(long Id, string? Path);

    private readonly HistoryStore _history;
    private readonly OcrService _ocr;
    private readonly Action<long, string>? _onIndexed;
    private readonly Func<long, string?>? _pathResolver;
    private readonly Func<AppSettings>? _settingsProvider;
    private readonly Channel<IndexItem> _live;
    private readonly ChannelReader<IndexItem> _reader;
    private readonly ChannelWriter<IndexItem> _writer;
    private readonly ConcurrentQueue<IndexItem> _backfill = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private int _pauseCount;
    private int _completedCount;
    private volatile bool _processing;
    private bool _disposed;

    public BackgroundOcrIndexer(
        HistoryStore history,
        OcrService ocr,
        Action<long, string>? onIndexed = null,
        Func<long, string?>? pathResolver = null,
        int liveCapacity = 64,
        Func<AppSettings>? settingsProvider = null)
    {
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _ocr = ocr ?? throw new ArgumentNullException(nameof(ocr));
        _onIndexed = onIndexed;
        _pathResolver = pathResolver;
        _settingsProvider = settingsProvider;
        _live = Channel.CreateBounded<IndexItem>(new BoundedChannelOptions(Math.Max(1, liveCapacity))
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        _reader = _live.Reader;
        _writer = _live.Writer;
        _loop = Task.Run(ProcessLoopAsync);
    }

    public int PendingCount => _reader.Count + _backfill.Count;
    public int CompletedCount => Volatile.Read(ref _completedCount);

    public void Enqueue(long id, string? pngPath = null) => _writer.TryWrite(new IndexItem(id, pngPath));

    public void EnqueueBackfill(IEnumerable<(long Id, string FilePath)> items)
    {
        if (items is null) return;
        foreach ((long id, string filePath) in items)
            _backfill.Enqueue(new IndexItem(id, filePath));
    }

    /// <summary>Suspends indexing until disposed; reference-counted so nested scopes are safe.</summary>
    public IDisposable PauseScope()
    {
        Interlocked.Increment(ref _pauseCount);
        return new PauseToken(this);
    }

    private sealed class PauseToken(BackgroundOcrIndexer owner) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                Interlocked.Decrement(ref owner._pauseCount);
        }
    }

    private async Task ProcessLoopAsync()
    {
        CancellationToken ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            IndexItem item;
            if (_backfill.TryDequeue(out IndexItem backfillItem)) item = backfillItem;
            else if (_reader.TryRead(out IndexItem liveItem)) item = liveItem;
            else
            {
                try
                {
                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    Task<bool> waitTask = _reader.WaitToReadAsync(waitCts.Token).AsTask();
                    Task finished = await Task.WhenAny(waitTask, Task.Delay(80, ct)).ConfigureAwait(false);
                    if (finished != waitTask) waitCts.Cancel();
                    else await waitTask.ConfigureAwait(false);
                    try { await waitTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
                }
                catch (OperationCanceledException) { break; }
                continue;
            }

            while (Volatile.Read(ref _pauseCount) > 0 && !ct.IsCancellationRequested)
            {
                try { await Task.Delay(120, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
            if (ct.IsCancellationRequested) return;

            _processing = true;
            try { await ProcessItemAsync(item, ct).ConfigureAwait(false); }
            finally { _processing = false; }
        }
    }

    private async Task ProcessItemAsync(IndexItem item, CancellationToken ct)
    {
        try
        {
            CaptureRecord? record = null;
            try { record = _history.GetById(item.Id); }
            catch (Exception ex) { AppLog.Warn($"Background OCR could not read capture {item.Id} from HistoryStore: {ex.Message}"); }

            AppSettings? settings = null;
            try { settings = _settingsProvider?.Invoke(); }
            catch (Exception ex) { AppLog.Warn("Background OCR could not read settings: " + ex.Message); }
            if (settings is not null)
            {
                if (!settings.AutoOcrIndexing) return;
                if (record is not null && PrivacyRules.IsExcludedFromAutoOcr(settings, record.ProcessName, record.Title)) return;
            }

            string? path = item.Path;
            if (string.IsNullOrWhiteSpace(path)) path = record?.FilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                try { path = _pathResolver?.Invoke(item.Id); }
                catch (Exception ex)
                {
                    AppLog.Warn($"Background OCR could not resolve the image path for capture {item.Id}: {ex.Message}");
                    path = null;
                }
            }
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            byte[] png = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            OcrResult result = await _ocr.RecognizeAsync(png, ct).ConfigureAwait(false);
            string text = result.Text ?? "";
            _history.SetOcrText(item.Id, text);
            Interlocked.Increment(ref _completedCount);
            try { _onIndexed?.Invoke(item.Id, text); }
            catch (Exception ex) { AppLog.Warn("Background OCR callback failed: " + ex.Message); }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Warn($"Background OCR failed for capture {item.Id}: {ex.Message}");
        }
    }

    public async Task<bool> WaitUntilIdleAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (PendingCount == 0 && !_processing) return true;
            try { await Task.Delay(30, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
        }
        return PendingCount == 0 && !_processing;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        _writer.TryComplete();
        // Never block the UI thread waiting for an in-flight OCR pass; release the CTS only after
        // the loop has observed cancellation, otherwise Task.Delay registrations could throw.
        _ = _loop.ContinueWith(t =>
        {
            _ = t.Exception;
            try { _cts.Dispose(); } catch { }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
