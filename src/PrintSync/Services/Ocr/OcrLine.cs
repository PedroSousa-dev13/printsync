namespace PrintSync.Services.Ocr;

/// <summary>Visual line of OCR text: one or more word blocks grouped into a single selectable phrase.</summary>
public sealed record OcrLine
{
    public string Text { get; init; } = "";
    public IReadOnlyList<OcrBlock> Blocks { get; init; } = [];
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
}
