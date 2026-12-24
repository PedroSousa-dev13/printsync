using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;

namespace PrintSync.Services.Capture;

/// <summary>
/// Pure frame-difference helpers for M19.3 CaptureWait. Operating on downscaled grayscale
/// samples keeps the math cheap and independent of WPF/GDI so it can be unit-tested directly.
/// </summary>
public static class DiffCalculator
{
    public const double DefaultStableThreshold = 1.0;
    public const int DefaultRequiredStableSamples = 3;

    /// <summary>Mean absolute per-pixel difference in the 0..255 range. Returns 0 for empty/equal samples.</summary>
    public static double MeanAbsoluteDifference(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        int length = Math.Min(first.Length, second.Length);
        if (length == 0) return 0;
        long sum = 0;
        for (int i = 0; i < length; i++)
        {
            int diff = first[i] - second[i];
            sum += diff < 0 ? -diff : diff;
        }
        return (double)sum / length;
    }

    /// <summary>
    /// True when at least <paramref name="requiredSamples"/> consecutive frame differences are all
    /// below <paramref name="threshold"/>.
    /// </summary>
    public static bool IsStable(
        IReadOnlyList<double> consecutiveDiffs,
        double threshold = DefaultStableThreshold,
        int requiredSamples = DefaultRequiredStableSamples)
    {
        int needed = Math.Max(1, requiredSamples);
        if (consecutiveDiffs is null || consecutiveDiffs.Count < needed) return false;
        for (int i = consecutiveDiffs.Count - needed; i < consecutiveDiffs.Count; i++)
        {
            if (!(consecutiveDiffs[i] < threshold)) return false;
        }
        return true;
    }
}

/// <summary>
/// Waits for the screen region to stop changing before a capture (menus opening, apps painting).
/// Samples a small downscaled grayscale strip every ~100 ms on a background thread and gives up
/// at the configured timeout so a running video can never block capture forever.
/// </summary>
public sealed class ScreenStabilizer
{
    private readonly Func<byte[]> _sampleProvider;

    /// <param name="sampleProvider">Returns a grayscale byte array of consistent length for each frame.</param>
    public ScreenStabilizer(Func<byte[]> sampleProvider) =>
        _sampleProvider = sampleProvider ?? throw new ArgumentNullException(nameof(sampleProvider));

    /// <summary>
    /// Creates a sampler that captures a cheap downscaled grayscale view of <paramref name="targetRect"/>.
    /// </summary>
    public static ScreenStabilizer ForScreenRectangle(Rectangle targetRect)
    {
        int width = Math.Clamp(targetRect.Width / 4, 24, 320);
        int height = Math.Clamp(targetRect.Height / 4, 16, 200);
        byte[] sample = new byte[width * height];

        byte[] Sample()
        {
            using var small = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(small))
            {
                g.CopyFromScreen(targetRect.X, targetRect.Y, 0, 0, new Size(width, height), CopyPixelOperation.SourceCopy);
            }

            BitmapData data = small.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                byte[] row = new byte[stride];
                for (int y = 0; y < height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data.Scan0, y * stride), row, 0, stride);
                    int dst = y * width;
                    for (int x = 0; x < width; x++)
                    {
                        int src = x * 3;
                        // Rec. 601 luma approximation on BGR bytes; integer math avoids float drift.
                        sample[dst + x] = (byte)((row[src] * 11 + row[src + 1] * 59 + row[src + 2] * 30) / 100);
                    }
                }
            }
            finally
            {
                small.UnlockBits(data);
            }

            return (byte[])sample.Clone();
        }

        return new ScreenStabilizer(Sample);
    }

    /// <summary>
    /// Returns true once the screen has been stable for at least <paramref name="stableMs"/> with
    /// <see cref="DiffCalculator.DefaultRequiredStableSamples"/> consecutive low-diff frames, or
    /// false when <paramref name="timeoutMs"/> elapses.
    /// </summary>
    public async Task<bool> WaitUntilStableAsync(
        int timeoutMs,
        int stableMs,
        int sampleIntervalMs = 100,
        CancellationToken cancellationToken = default)
    {
        int timeout = Math.Max(0, timeoutMs);
        int stable = Math.Max(0, stableMs);
        int interval = Math.Clamp(sampleIntervalMs, 10, 1000);
        if (timeout == 0 || stable == 0) return true;

        return await Task.Run(() =>
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var diffs = new List<double>(8);
            byte[]? previous = null;
            long? stableSince = null;

            while (stopwatch.ElapsedMilliseconds < timeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] current;
                try { current = _sampleProvider(); }
                catch { return false; }

                if (previous is not null)
                {
                    diffs.Add(DiffCalculator.MeanAbsoluteDifference(previous, current));
                    if (diffs.Count > 8) diffs.RemoveAt(0);
                    if (DiffCalculator.IsStable(diffs))
                    {
                        stableSince ??= stopwatch.ElapsedMilliseconds;
                        if (stopwatch.ElapsedMilliseconds - stableSince.Value >= stable)
                            return true;
                    }
                    else
                    {
                        stableSince = null;
                    }
                }
                previous = current;

                int remaining = timeout - (int)stopwatch.ElapsedMilliseconds;
                if (remaining <= 0) break;
                try { Thread.Sleep(Math.Min(interval, remaining)); }
                catch (ThreadInterruptedException) { break; }
            }
            return false;
        }, cancellationToken).ConfigureAwait(false);
    }
}
