namespace PrintSync.Services.Ocr;

/// <summary>OCR text block with bounding box in original image pixel coordinates.</summary>
public sealed record OcrBlock
{
    public string Text { get; init; } = "";
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public double? Confidence { get; init; }
}

/// <summary>Result of a local OCR pass.</summary>
public sealed class OcrResult
{
    public string Text { get; init; } = "";
    public IReadOnlyList<string> Lines { get; init; } = [];
    public IReadOnlyList<OcrBlock> Blocks { get; init; } = [];
    public int ImageWidth { get; init; }
    public int ImageHeight { get; init; }
    public string ProviderName { get; init; } = "";
}

/// <summary>Pluggable local OCR engine. Implementations must work fully offline.</summary>
public interface IOcrProvider
{
    string Name { get; }
    Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default);
}
