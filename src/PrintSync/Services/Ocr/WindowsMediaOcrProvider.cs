using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using PrintSync.Services.Localization;
using WinOcrResult = Windows.Media.Ocr.OcrResult;

namespace PrintSync.Services.Ocr;

/// <summary>
/// Fallback OCR provider using the built-in Windows.Media.Ocr engine (Windows language packs).
/// Prefers Portuguese, then the user's profile languages, then any installed recognizer.
/// </summary>
public sealed class WindowsMediaOcrProvider : IOcrProvider
{
    public string Name => "Windows OCR";

    public async Task<OcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OcrEngine engine = CreateEngine();

        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(pngBytes);
            await writer.StoreAsync().AsTask(cancellationToken);
            await writer.FlushAsync().AsTask(cancellationToken);
            writer.DetachStream();
        }
        stream.Seek(0);

        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        uint max = OcrEngine.MaxImageDimension;
        SoftwareBitmap bitmap;
        double coordinateScale = 1.0;
        if (decoder.PixelWidth > max || decoder.PixelHeight > max)
        {
            double scale = Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight);
            coordinateScale = scale;
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Floor(decoder.PixelWidth * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Floor(decoder.PixelHeight * scale)),
                InterpolationMode = BitmapInterpolationMode.Linear
            };
            bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(cancellationToken);
        }
        else
        {
            bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
                .AsTask(cancellationToken);
        }

        using (bitmap)
        {
            WinOcrResult result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken);
            var lines = new List<string>();
            var blocks = new List<OcrBlock>();
            double inverseScale = 1.0 / Math.Max(0.0001, coordinateScale);
            foreach (var line in result.Lines)
            {
                string text = line.Text?.Trim() ?? "";
                if (text.Length == 0) continue;
                lines.Add(text);

                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                bool hasRect = false;
                if (line.Words is not null)
                {
                    foreach (var word in line.Words)
                    {
                        var rect = word.BoundingRect;
                        if (rect.Width <= 0 && rect.Height <= 0) continue;
                        hasRect = true;
                        minX = Math.Min(minX, rect.X);
                        minY = Math.Min(minY, rect.Y);
                        maxX = Math.Max(maxX, rect.X + rect.Width);
                        maxY = Math.Max(maxY, rect.Y + rect.Height);
                    }
                }
                blocks.Add(hasRect
                    ? new OcrBlock
                    {
                        Text = text,
                        X = minX * inverseScale,
                        Y = minY * inverseScale,
                        Width = Math.Max(0, (maxX - minX) * inverseScale),
                        Height = Math.Max(0, (maxY - minY) * inverseScale)
                    }
                    : new OcrBlock { Text = text });
            }
            return new OcrResult
            {
                Text = string.Join(Environment.NewLine, lines),
                Lines = lines,
                Blocks = blocks,
                ImageWidth = (int)decoder.PixelWidth,
                ImageHeight = (int)decoder.PixelHeight,
                ProviderName = Name
            };
        }
    }

    private static OcrEngine CreateEngine()
    {
        foreach (string tag in new[] { "pt-PT", "pt-BR", "en-US" })
        {
            try
            {
                OcrEngine? engine = OcrEngine.TryCreateFromLanguage(new Language(tag));
                if (engine is not null) return engine;
            }
            catch
            {
                // Language tag unavailable on this machine; try the next fallback.
            }
        }

        OcrEngine? fromProfile = OcrEngine.TryCreateFromUserProfileLanguages();
        if (fromProfile is not null) return fromProfile;

        foreach (Language language in OcrEngine.AvailableRecognizerLanguages)
        {
            OcrEngine? engine = OcrEngine.TryCreateFromLanguage(language);
            if (engine is not null) return engine;
        }

        throw new InvalidOperationException(Localizer.Instance.Get("Error_WindowsOcrNoRecognizer"));
    }
}
