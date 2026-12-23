using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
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
        if (decoder.PixelWidth > max || decoder.PixelHeight > max)
        {
            double scale = Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight);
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
            foreach (var line in result.Lines)
            {
                if (!string.IsNullOrWhiteSpace(line.Text)) lines.Add(line.Text.Trim());
            }
            return new OcrResult
            {
                Text = string.Join(Environment.NewLine, lines),
                Lines = lines,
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

        throw new InvalidOperationException("Windows OCR has no recognizer language installed.");
    }
}
