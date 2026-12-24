using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Video;

public sealed record VideoRecorderOptions(
    int ScreenX,
    int ScreenY,
    int Width,
    int Height,
    int Fps,
    int VideoBitrateMbps,
    bool IncludeCursor,
    bool CaptureSystemAudio,
    bool CaptureMic,
    string OutputPath);

/// <summary>
/// Streams GDI screen frames at a fixed FPS directly into an MP4 SinkWriter, with optional
/// WASAPI loopback/microphone audio and pause/resume/mute controls (v2.x).
/// </summary>
public sealed class VideoRecorder : IDisposable
{
    private readonly object _writerLock = new();
    private readonly object _audioLock = new();
    private readonly PcmFrameBuffer _audioFrames = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<WasapiAudioCapture> _audioCaptures = [];

    private Mp4Writer? _writer;
    private long _pausedTotal100Ns;
    private long _pausedAt100Ns = -1;
    private long _audioSamplesWritten;
    private byte[]? _loopbackPcm;
    private byte[]? _micPcm;
    private int _audioWarningCount;

    public string? AudioWarning { get; private set; }
    public long Elapsed100Ns { get; private set; }
    public bool IsPaused => _pausedAt100Ns >= 0;
    public bool IsRecording { get; private set; }
    private bool _systemAudioMuted;
    private bool _micMuted;
    public bool SystemAudioMuted
    {
        get => _systemAudioMuted;
        set
        {
            _systemAudioMuted = value;
            foreach (var c in _audioCaptures) if (c.IsLoopback) c.Muted = value;
        }
    }
    public bool MicMuted
    {
        get => _micMuted;
        set
        {
            _micMuted = value;
            foreach (var c in _audioCaptures) if (!c.IsLoopback) c.Muted = value;
        }
    }
    public Func<bool>? ShouldStop { get; set; }
    public Action<TimeSpan>? OnTick { get; set; }

    public void Pause()
    {
        if (!IsRecording || IsPaused) return;
        _pausedAt100Ns = Now100Ns();
    }

    public void Resume()
    {
        if (!IsRecording || !IsPaused) return;
        _pausedTotal100Ns += Now100Ns() - _pausedAt100Ns;
        _pausedAt100Ns = -1;
        lock (_audioLock)
        {
            // Drop any audio buffered while paused and realign the audio clock to the video clock.
            _audioFrames.Reset();
            _loopbackPcm = null;
            _micPcm = null;
            _audioSamplesWritten = CurrentElapsed100Ns() * AudioFormatConverter.TargetSampleRate / FrameScheduler.TicksPerSecond;
        }
    }

    public async Task<string> RecordAsync(VideoRecorderOptions options, CancellationToken cancellationToken = default)
    {
        (int width, int height) = Nv12Converter.ToEven(options.Width, options.Height);
        int fps = Math.Clamp(options.Fps, 5, 30);
        IsRecording = true;

        using var writer = new Mp4Writer(
            options.OutputPath, width, height, fps,
            videoBitrate: Math.Clamp(options.VideoBitrateMbps, 1, 20) * 1_000_000,
            audioSampleRate: AudioFormatConverter.TargetSampleRate,
            audioChannels: AudioFormatConverter.TargetChannels);
        _writer = writer;

        if (options.CaptureSystemAudio) StartAudio(loopback: true);
        if (options.CaptureMic) StartAudio(loopback: false);

        byte[]? bgra = null;
        int strideNeeded = width * 4;
        int nextFrame = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested && ShouldStop?.Invoke() != true)
            {
                Elapsed100Ns = CurrentElapsed100Ns();
                OnTick?.Invoke(TimeSpan.FromTicks(Elapsed100Ns));

                if (IsPaused)
                {
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                int delay = FrameScheduler.MillisecondsUntilFrame(nextFrame, Elapsed100Ns, fps);
                if (delay > 0)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                using Bitmap frame = ScreenCapture.CaptureRegion(
                    options.ScreenX, options.ScreenY, width, height, options.IncludeCursor);
                bgra = ExtractBgra(frame, ref bgra, strideNeeded);
                lock (_writerLock)
                    writer.WriteVideoFrame(bgra, width, height, Elapsed100Ns);
                nextFrame++;
            }

            byte[]? tail;
            lock (_audioLock) tail = _audioFrames.FlushPadded();
            if (tail is not null) WriteAudio(writer, tail);
            writer.FinalizeFile();
            return options.OutputPath;
        }
        finally
        {
            IsRecording = false;
            _writer = null;
            foreach (WasapiAudioCapture capture in _audioCaptures) capture.Dispose();
            _audioCaptures.Clear();
        }
    }

    private void StartAudio(bool loopback)
    {
        if (!WasapiAudioCapture.TryStart(loopback, pcm => OnAudioPcm(pcm, loopback), out WasapiAudioCapture? capture, out string? error))
        {
            RecordAudioWarning(loopback ? "system audio" : "microphone", error);
            return;
        }
        if (capture is not null)
        {
            capture.Muted = loopback ? SystemAudioMuted : MicMuted;
            _audioCaptures.Add(capture);
        }
    }

    private void RecordAudioWarning(string source, string? error)
    {
        if (_audioWarningCount++ > 0) return;
        AudioWarning = $"{source}: {error}";
        AppLog.Warn($"MP4 audio capture unavailable ({source}): {error}");
    }

    private void OnAudioPcm(byte[] pcm, bool loopback)
    {
        if (IsPaused || _writer is null) return;
        List<byte[]> frames;
        lock (_audioLock)
        {
            if (loopback) _loopbackPcm = pcm; else _micPcm = pcm;
            byte[] combined = _loopbackPcm is null ? _micPcm!
                : _micPcm is null ? _loopbackPcm
                : AudioFormatConverter.Mix(_loopbackPcm, _micPcm);
            frames = _audioFrames.Append(combined);
        }
        foreach (byte[] frame in frames) WriteAudio(_writer, frame);
    }

    private void WriteAudio(Mp4Writer writer, byte[] frame)
    {
        long timestamp;
        lock (_audioLock)
        {
            timestamp = _audioSamplesWritten * FrameScheduler.TicksPerSecond / AudioFormatConverter.TargetSampleRate;
            _audioSamplesWritten += PcmFrameBuffer.DefaultFrameSamples;
        }
        lock (_writerLock)
        {
            try { writer.WriteAudioPcm(frame, timestamp); }
            catch (Exception ex) { AppLog.Warn("MP4 audio sample write failed: " + ex.Message); }
        }
    }

    private long Now100Ns() => FrameScheduler.StopwatchTo100Ns(_clock.ElapsedTicks);

    private long CurrentElapsed100Ns()
    {
        long now = Now100Ns();
        long paused = _pausedTotal100Ns + (IsPaused ? now - _pausedAt100Ns : 0);
        return Math.Max(0, now - paused);
    }

    private static byte[] ExtractBgra(Bitmap frame, ref byte[]? reusable, int strideNeeded)
    {
        BitmapData data = frame.LockBits(new Rectangle(0, 0, frame.Width, frame.Height),
            ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            if (reusable is null || reusable.Length < strideNeeded * frame.Height)
                reusable = new byte[strideNeeded * frame.Height];
            for (int y = 0; y < frame.Height; y++)
            {
                IntPtr row = data.Scan0 + (data.Stride < 0 ? (frame.Height - 1 - y) * stride : y * stride);
                Marshal.Copy(row, reusable, y * strideNeeded, strideNeeded);
            }
            return reusable;
        }
        finally { frame.UnlockBits(data); }
    }

    public void Dispose()
    {
        foreach (WasapiAudioCapture capture in _audioCaptures) capture.Dispose();
        _audioCaptures.Clear();
    }
}
