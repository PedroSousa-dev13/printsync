using System.Diagnostics;
using System.Drawing;

namespace PrintSync.Services.Capture;

/// <summary>Records a fixed physical screen rectangle into a sequence of bitmaps for GIF encoding.</summary>
public static class GifRecorder
{
    public const int DefaultFps = 10;
    public const int MaxDurationSeconds = 15;
    public static readonly int[] DurationChoices = [3, 5, 8];

    public static async Task<List<Bitmap>> RecordAsync(int screenX, int screenY, int width, int height,
        int durationSeconds, int fps = DefaultFps, IProgress<int>? percentProgress = null,
        CancellationToken cancellationToken = default)
    {
        durationSeconds = Math.Clamp(durationSeconds, 1, MaxDurationSeconds);
        fps = Math.Clamp(fps, 2, 20);
        int targetFrames = durationSeconds * fps;
        var frames = new List<Bitmap>(targetFrames);
        var clock = Stopwatch.StartNew();

        for (int i = 0; i < targetFrames; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long targetMs = i * 1000L / fps;
            long remaining = targetMs - clock.ElapsedMilliseconds;
            if (remaining > 4) await Task.Delay((int)remaining, cancellationToken).ConfigureAwait(false);

            frames.Add(ScreenCapture.CaptureRegion(screenX, screenY, width, height));
            percentProgress?.Report((int)Math.Clamp((i + 1) * 100L / targetFrames, 0, 100));
        }

        return frames;
    }

    public static int DelayCentisecondsForFps(int fps = DefaultFps) => Math.Clamp(100 / Math.Max(1, fps), 2, 100);
}
