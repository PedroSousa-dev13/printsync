using System.IO;
using PrintSync.Services.Localization;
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
    // Tuned against a 1920x1080, 17-line screenshot benchmark: the default "all cores" inter-op
    // setting and single-threaded recognizer left most cores idle or oversubscribed. Four ONNX
    // threads plus parallel line recognition roughly halves warm latency while keeping the
    // angle classifier enabled for rotated text.
    private static readonly int MaxParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4);
    private static readonly RapidOcrOptions Options = RapidOcrOptions.Default with
    {
        RecMaxDegreeOfParallelism = MaxParallelism
    };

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
                ?? throw new InvalidOperationException(Localizer.Instance.Get("Ocr_Error_DecodeFailed"));
            cancellationToken.ThrowIfCancellationRequested();
            int imageWidth = bitmap.Width, imageHeight = bitmap.Height;
            RapidResult result = engine.Detect(bitmap, Options);
            cancellationToken.ThrowIfCancellationRequested();

            var lines = new List<string>();
            var blocks = new List<OcrBlock>();
            if (result.TextBlocks is not null)
            {
                foreach (var block in result.TextBlocks)
                {
                    string line = block.Text?.Trim() ?? "";
                    if (line.Length == 0) continue;
                    lines.Add(line);

                    SKPointI[] points = block.BoxPoints;
                    if (points is { Length: > 0 })
                    {
                        int minX = points.Min(p => p.X);
                        int minY = points.Min(p => p.Y);
                        int maxX = points.Max(p => p.X);
                        int maxY = points.Max(p => p.Y);
                        blocks.Add(new OcrBlock
                        {
                            Text = line,
                            X = minX,
                            Y = minY,
                            Width = Math.Max(0, maxX - minX),
                            Height = Math.Max(0, maxY - minY),
                            Confidence = double.IsFinite(block.BoxScore) ? Math.Clamp(block.BoxScore, 0, 1) : null
                        });
                    }
                    else
                    {
                        blocks.Add(new OcrBlock { Text = line });
                    }
                }
            }

            string text = lines.Count > 0 ? string.Join(Environment.NewLine, lines) : (result.StrRes ?? "").Trim();
            return new OcrResult { Text = text, Lines = lines, Blocks = blocks, ImageWidth = imageWidth, ImageHeight = imageHeight, ProviderName = Name };
        }, cancellationToken);
    }

    private RapidOcr GetEngine()
    {
        lock (_gate)
        {
            if (_engine is not null) return _engine;

            // Models are copied to the output/publish folder next to the executable (also in tests).
            // AppContext.BaseDirectory works in both normal and single-file publishes.
            string modelsDir = Path.Combine(AppContext.BaseDirectory, "models", "v5");

            // Pass absolute paths: the parameterless InitModels() resolves "models/v5" against
            // the process working directory, which is not guaranteed to be the app folder.
            string det = Path.Combine(modelsDir, "ch_PP-OCRv5_mobile_det.onnx");
            string cls = Path.Combine(modelsDir, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx");
            string rec = Path.Combine(modelsDir, "latin_PP-OCRv5_rec_mobile_infer.onnx");
            string dict = Path.Combine(modelsDir, "ppocrv5_latin_dict.txt");
            foreach (string file in new[] { det, cls, rec, dict })
            {
                if (!File.Exists(file))
                    throw new FileNotFoundException(Localizer.Instance.Get("Ocr_Error_ModelFileMissing"), file);
            }

            var engine = new RapidOcr();
            try
            {
                engine.InitModels(det, cls, rec, dict, MaxParallelism);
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
