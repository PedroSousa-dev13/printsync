namespace PrintSync.Services.Ocr;

/// <summary>Result of a local OCR pass.</summary>
public sealed class OcrResult
{
    public string Text { get; init; } = "";
    public IReadOnlyList<string> Lines { get; init; } = [];
    public string ProviderName { get; init; } = "";
}

/// <summary>Pluggable local OCR engine. Implementations must work fully offline.</summary>
public interface IOcrProvider
{
    string Name { get; }
    Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default);
}
