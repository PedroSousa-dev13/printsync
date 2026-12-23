using System.IO;
using RapidOcrNet;
using SkiaSharp;
using RapidResult = RapidOcrNet.OcrResult;

namespace PrintSync.Services.Ocr;

/// <summary>
/// Default OCR provider: RapidOcrNet (Apache-2.0) running PaddleOCR PP-OCRv5 Latin ONNX models
/// through ONNX Runtime. The models are bundled with the NuGet package under models/v5 and
/// cover Portuguese and other Latin-script languages. No network access is used.
/// </summary>
public sealed class RapidOcrProvider : IOcrProvider, IDisposable
{
    private readonly object _gate = new();
    private RapidOcr? _engine;

    public string Name => "RapidOCR";

    public async Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
    {
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            RapidOcr engine = GetEngine();
            using SKBitmap bitmap = SKBitmap.Decode(pngBytes)
                ?? throw new InvalidOperationException("Could not decode the image for OCR.");
            cancellationToken.ThrowIfCancellationRequested();
            RapidResult result = engine.Detect(bitmap, RapidOcrOptions.Default);
            cancellationToken.ThrowIfCancellationRequested();

            var lines = new List<string>();
            if (result.TextBlocks is not null)
            {
                foreach (var block in result.TextBlocks)
                {
                    if (!string.IsNullOrWhiteSpace(block.Text)) lines.Add(block.Text.Trim());
                }
            }

            string text = lines.Count > 0 ? string.Join(Environment.NewLine, lines) : (result.StrRes ?? "").Trim();
            return new OcrResult { Text = text, Lines = lines, ProviderName = Name };
        }, cancellationToken);
    }

    private RapidOcr GetEngine()
    {
        lock (_gate)
        {
            if (_engine is not null) return _engine;

            // Normally next to the executable; when hosted by another project (e.g. tests) the
            // models are copied next to PrintSync.dll instead.
            string[] roots = [AppContext.BaseDirectory, Path.GetDirectoryName(typeof(RapidOcrProvider).Assembly.Location) ?? ""];
            string? modelsDir = roots
                .Select(root => Path.Combine(root, "models", "v5"))
                .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "latin_PP-OCRv5_rec_mobile_infer.onnx")));
            if (modelsDir is null)
                throw new FileNotFoundException("RapidOCR models are missing from the models/v5 folder.");

            var engine = new RapidOcr();
            try
            {
                engine.InitModels();
            }
            catch
            {
                engine.Dispose();
                throw;
            }
            _engine = engine;
            return _engine;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _engine?.Dispose();
            _engine = null;
        }
    }
}
