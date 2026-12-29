using PrintSync.Services.Localization;

namespace PrintSync.Services.Ocr;

/// <summary>
/// Runs OCR with the first working provider (RapidOCR by default, Windows OCR as fallback),
/// keeps the last successful provider and serializes requests.
/// </summary>
public sealed class OcrService : IDisposable
{
    private readonly IReadOnlyList<IOcrProvider> _providers;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IOcrProvider? _preferred;

    public OcrService(IEnumerable<IOcrProvider> providers)
    {
        _providers = providers.ToList();
        if (_providers.Count == 0) throw new ArgumentException("At least one OCR provider is required.", nameof(providers));
    }

    public static OcrService CreateDefault() => new([new RapidOcrProvider(), new WindowsMediaOcrProvider()]);

    public async Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var errors = new List<string>();

            if (_preferred is not null)
            {
                try
                {
                    return await _preferred.RecognizeAsync(pngBytes, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{_preferred.Name}: {ex.Message}");
                }
            }

            foreach (IOcrProvider provider in _providers)
            {
                if (ReferenceEquals(provider, _preferred)) continue;
                try
                {
                    OcrResult result = await provider.RecognizeAsync(pngBytes, cancellationToken);
                    _preferred = provider;
                    return result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{provider.Name}: {ex.Message}");
                }
            }

            throw new InvalidOperationException(
                Localizer.Instance.Format("Error_OcrProvidersFailed", string.Join(" | ", errors)));
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        foreach (IOcrProvider provider in _providers)
            (provider as IDisposable)?.Dispose();
        _gate.Dispose();
    }
}
