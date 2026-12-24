using System.Diagnostics;

namespace PrintSync.Services.Video;

/// <summary>Pure timestamp helpers for MP4 recording (100-ns Media Foundation time base).</summary>
public static class FrameScheduler
{
    public const long TicksPerSecond = 10_000_000;

    public static long StopwatchTo100Ns(long ticks, long frequency = -1)
    {
        long freq = frequency > 0 ? frequency : Stopwatch.Frequency;
        if (freq <= 0) return 0;
        return (long)((double)ticks * TicksPerSecond / freq);
    }

    public static long FrameDuration100Ns(int fps) => TicksPerSecond / Math.Max(1, fps);

    /// <summary>Index of the frame scheduled at or before <paramref name="elapsed100Ns"/>.</summary>
    public static int FrameIndexAt(long elapsed100Ns, int fps) =>
        elapsed100Ns <= 0 ? 0 : (int)Math.Floor((double)elapsed100Ns * Math.Max(1, fps) / TicksPerSecond + 1e-6);

    /// <summary>Delay until the next scheduled frame; 0 when already due.</summary>
    public static int MillisecondsUntilFrame(int nextFrameIndex, long elapsed100Ns, int fps)
    {
        long target = nextFrameIndex * TicksPerSecond / Math.Max(1, fps);
        long remainingMs = (target - elapsed100Ns) / 10_000;
        return remainingMs <= 0 ? 0 : (int)Math.Min(remainingMs, int.MaxValue);
    }

    /// <summary>Formats a 100-ns duration as mm:ss for the recording HUD.</summary>
    public static string FormatElapsed(long elapsed100Ns)
    {
        long totalSeconds = Math.Max(0, elapsed100Ns / TicksPerSecond);
        return $"{totalSeconds / 60:00}:{totalSeconds % 60:00}";
    }
}
