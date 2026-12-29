using System.Runtime.InteropServices;
using PrintSync.Services.Localization;
using static PrintSync.Services.Video.MediaFoundationInterop;
using IMFMediaBuffer = PrintSync.Services.Video.MediaFoundationInterop.IMFMediaBuffer;
using IMFMediaType = PrintSync.Services.Video.MediaFoundationInterop.IMFMediaType;
using IMFSample = PrintSync.Services.Video.MediaFoundationInterop.IMFSample;
using IMFSinkWriter = PrintSync.Services.Video.MediaFoundationInterop.IMFSinkWriter;

namespace PrintSync.Services.Video;

/// <summary>
/// Writes an H.264 MP4 (with optional AAC audio) using the Windows Media Foundation SinkWriter.
/// Uses the software H.264 encoder with CPU NV12 conversion — no GPU driver required.
/// </summary>
public sealed class Mp4Writer : IDisposable
{
    private static readonly object MfLock = new();
    private static int _mfUsers;

    private IMFSinkWriter? _writer;
    private uint _videoStream = uint.MaxValue;
    private uint _audioStream = uint.MaxValue;
    private bool _finalized;
    private bool _disposed;

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }
    public int AudioSampleRate { get; }
    public int AudioChannels { get; }

    public bool HasAudio => _audioStream != uint.MaxValue;

    public Mp4Writer(
        string outputPath,
        int width,
        int height,
        int fps = 15,
        int videoBitrate = 4_000_000,
        int audioSampleRate = 48000,
        int audioChannels = 2,
        int audioBitrate = 128_000)
    {
        if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException(Localizer.Instance.Get("Video_Error_OutputPathRequired"), nameof(outputPath));
        if (fps <= 0 || fps > 60) throw new ArgumentOutOfRangeException(nameof(fps));
        (Width, Height) = Nv12Converter.ToEven(width, height);
        Fps = fps;
        AudioSampleRate = audioSampleRate;
        AudioChannels = audioChannels;

        lock (MfLock)
        {
            CheckHr(MFStartup(MfVersion, MfStartupFull), "MFStartup");
            _mfUsers++;
        }
        try
        {
            CheckHr(MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, IntPtr.Zero, out IMFSinkWriter writer),
                "MFCreateSinkWriterFromURL");
            _writer = writer;

            Guid majorVideo = MFMediaType_Video;
            Guid h264 = MFVideoFormat_H264;
            Guid nv12 = MFVideoFormat_NV12;
            ulong frameSize = Pack2UInt32((uint)Width, (uint)Height);
            ulong frameRate = Pack2UInt32((uint)Fps, 1);
            ulong par = Pack2UInt32(1, 1);

            IMFMediaType videoOut = CreateMediaType();
            try
            {
                Guid keyMajor = MF_MT_MAJOR_TYPE, keySub = MF_MT_SUBTYPE, keyBitrate = MF_MT_AVG_BITRATE;
                Guid keyInterlace = MF_MT_INTERLACE_MODE, keySize = MF_MT_FRAME_SIZE;
                Guid keyRate = MF_MT_FRAME_RATE, keyPar = MF_MT_PIXEL_ASPECT_RATIO;
                Guid keyStride = MF_MT_DEFAULT_STRIDE;

                CheckHr(videoOut.SetGUID(ref keyMajor, ref majorVideo), "video out major type");
                CheckHr(videoOut.SetGUID(ref keySub, ref h264), "video out subtype");
                CheckHr(videoOut.SetUINT32(ref keyBitrate, (uint)Math.Clamp(videoBitrate, 200_000, 50_000_000)), "video bitrate");
                CheckHr(videoOut.SetUINT32(ref keyInterlace, 2), "video interlace"); // MFVideoInterlace_Progressive
                CheckHr(videoOut.SetUINT64(ref keySize, frameSize), "video frame size");
                CheckHr(videoOut.SetUINT64(ref keyRate, frameRate), "video frame rate");
                CheckHr(videoOut.SetUINT64(ref keyPar, par), "video PAR");
                CheckHr(writer.AddStream(videoOut, out _videoStream), "AddStream(video)");
            }
            finally { Release(ref videoOut); }

            IMFMediaType videoIn = CreateMediaType();
            try
            {
                Guid keyMajor = MF_MT_MAJOR_TYPE, keySub = MF_MT_SUBTYPE, keyInterlace = MF_MT_INTERLACE_MODE;
                Guid keySize = MF_MT_FRAME_SIZE, keyRate = MF_MT_FRAME_RATE, keyPar = MF_MT_PIXEL_ASPECT_RATIO;
                Guid keyStride = MF_MT_DEFAULT_STRIDE;

                CheckHr(videoIn.SetGUID(ref keyMajor, ref majorVideo), "video in major type");
                CheckHr(videoIn.SetGUID(ref keySub, ref nv12), "video in subtype");
                CheckHr(videoIn.SetUINT32(ref keyInterlace, 2), "video in interlace");
                CheckHr(videoIn.SetUINT64(ref keySize, frameSize), "video in frame size");
                CheckHr(videoIn.SetUINT64(ref keyRate, frameRate), "video in frame rate");
                CheckHr(videoIn.SetUINT64(ref keyPar, par), "video in PAR");
                CheckHr(videoIn.SetUINT32(ref keyStride, (uint)Width), "video in stride");
                CheckHr(writer.SetInputMediaType(_videoStream, videoIn, IntPtr.Zero), "SetInputMediaType(video)");
            }
            finally { Release(ref videoIn); }

            if (audioSampleRate > 0 && audioChannels is >= 1 and <= 2)
            {
                Guid majorAudio = MFMediaType_Audio, aac = MFAudioFormat_AAC, pcm = MFAudioFormat_PCM;
                IMFMediaType audioOut = CreateMediaType();
                try
                {
                    Guid keyMajor = MF_MT_MAJOR_TYPE, keySub = MF_MT_SUBTYPE, keyChannels = MF_MT_AUDIO_NUM_CHANNELS;
                    Guid keyRate = MF_MT_AUDIO_SAMPLES_PER_SECOND, keyAlign = MF_MT_AUDIO_BLOCK_ALIGNMENT;
                    Guid keyBps = MF_MT_AUDIO_AVG_BYTES_PER_SECOND, keyBits = MF_MT_AUDIO_BITS_PER_SAMPLE;
                    Guid keyIndependent = MF_MT_ALL_SAMPLES_INDEPENDENT;

                    CheckHr(audioOut.SetGUID(ref keyMajor, ref majorAudio), "audio out major type");
                    CheckHr(audioOut.SetGUID(ref keySub, ref aac), "audio out subtype");
                    CheckHr(audioOut.SetUINT32(ref keyChannels, (uint)audioChannels), "audio out channels");
                    CheckHr(audioOut.SetUINT32(ref keyRate, (uint)audioSampleRate), "audio out sample rate");
                    CheckHr(audioOut.SetUINT32(ref keyAlign, (uint)(audioChannels * 2)), "audio out block align");
                    CheckHr(audioOut.SetUINT32(ref keyBps, (uint)(audioBitrate / 8)), "audio out bitrate");
                    CheckHr(audioOut.SetUINT32(ref keyBits, 16), "audio out bits");
                    CheckHr(audioOut.SetUINT32(ref keyIndependent, 1), "audio out independent");
                    CheckHr(writer.AddStream(audioOut, out _audioStream), "AddStream(audio)");
                }
                finally { Release(ref audioOut); }

                IMFMediaType audioIn = CreateMediaType();
                try
                {
                    Guid keyMajor = MF_MT_MAJOR_TYPE, keySub = MF_MT_SUBTYPE, keyChannels = MF_MT_AUDIO_NUM_CHANNELS;
                    Guid keyRate = MF_MT_AUDIO_SAMPLES_PER_SECOND, keyAlign = MF_MT_AUDIO_BLOCK_ALIGNMENT;
                    Guid keyBps = MF_MT_AUDIO_AVG_BYTES_PER_SECOND, keyBits = MF_MT_AUDIO_BITS_PER_SAMPLE;
                    int blockAlign = audioChannels * 2;

                    CheckHr(audioIn.SetGUID(ref keyMajor, ref majorAudio), "audio in major type");
                    CheckHr(audioIn.SetGUID(ref keySub, ref pcm), "audio in subtype");
                    CheckHr(audioIn.SetUINT32(ref keyChannels, (uint)audioChannels), "audio in channels");
                    CheckHr(audioIn.SetUINT32(ref keyRate, (uint)audioSampleRate), "audio in sample rate");
                    CheckHr(audioIn.SetUINT32(ref keyAlign, (uint)blockAlign), "audio in block align");
                    CheckHr(audioIn.SetUINT32(ref keyBps, (uint)(audioSampleRate * blockAlign)), "audio in bytes/sec");
                    CheckHr(audioIn.SetUINT32(ref keyBits, 16), "audio in bits");
                    CheckHr(writer.SetInputMediaType(_audioStream, audioIn, IntPtr.Zero), "SetInputMediaType(audio)");
                }
                finally { Release(ref audioIn); }
            }

            CheckHr(writer.BeginWriting(), "BeginWriting");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Converts a top-down BGRA32 frame to NV12 and writes it at <paramref name="timestamp100Ns"/>.</summary>
    public void WriteVideoFrame(byte[] bgra, int width, int height, long timestamp100Ns)
    {
        EnsureOpen();
        byte[] nv12 = Nv12Converter.ConvertBgraToNv12(bgra, width, height, width * 4);
        WriteSample(_videoStream, nv12, timestamp100Ns, FrameScheduler.FrameDuration100Ns(Fps));
    }

    public void WriteNv12Frame(byte[] nv12, long timestamp100Ns)
    {
        EnsureOpen();
        if (nv12.Length != Nv12Converter.RequiredLength(Width, Height))
            throw new ArgumentException(Localizer.Instance.Get("Video_Error_Nv12BufferWrongSize"), nameof(nv12));
        WriteSample(_videoStream, nv12, timestamp100Ns, FrameScheduler.FrameDuration100Ns(Fps));
    }

    /// <summary>Writes interleaved 16-bit PCM audio (already chunked to the AAC encoder frame size).</summary>
    public void WriteAudioPcm(byte[] pcm, long timestamp100Ns)
    {
        EnsureOpen();
        if (!HasAudio || pcm.Length == 0) return;
        long duration = (long)((double)pcm.Length / (AudioSampleRate * AudioChannels * 2) * FrameScheduler.TicksPerSecond);
        WriteSample(_audioStream, pcm, timestamp100Ns, duration);
    }

    public void FinalizeFile()
    {
        if (_finalized || _writer is null) return;
        CheckHr(_writer.Finalize(), "IMFSinkWriter.Finalize");
        _finalized = true;
    }

    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finalized) throw new InvalidOperationException(Localizer.Instance.Get("Video_Error_WriterFinalized"));
    }

    private void WriteSample(uint streamIndex, byte[] data, long timestamp100Ns, long duration100Ns)
    {
        IMFSinkWriter writer = _writer ?? throw new InvalidOperationException(Localizer.Instance.Get("Video_Error_SinkWriterNotReady"));
        IMFMediaBuffer buffer = CreateBuffer(data);
        IMFSample sample = CreateSample();
        try
        {
            CheckHr(sample.AddBuffer(buffer), "IMFSample.AddBuffer");
            CheckHr(sample.SetSampleTime(timestamp100Ns), "IMFSample.SetSampleTime");
            CheckHr(sample.SetSampleDuration(duration100Ns), "IMFSample.SetSampleDuration");
            CheckHr(writer.WriteSample(streamIndex, sample), "IMFSinkWriter.WriteSample");
        }
        finally
        {
            Release(ref sample);
            Release(ref buffer);
        }
    }

    private static IMFMediaType CreateMediaType()
    {
        CheckHr(MFCreateMediaType(out IMFMediaType type), "MFCreateMediaType");
        return type;
    }

    private static IMFMediaBuffer CreateBuffer(byte[] data)
    {
        CheckHr(MFCreateMemoryBuffer((uint)data.Length, out IMFMediaBuffer buffer), "MFCreateMemoryBuffer");
        try
        {
            CheckHr(buffer.Lock(out IntPtr ptr, out _, out _), "IMFMediaBuffer.Lock");
            try { Marshal.Copy(data, 0, ptr, data.Length); }
            finally { CheckHr(buffer.Unlock(), "IMFMediaBuffer.Unlock"); }
            CheckHr(buffer.SetCurrentLength((uint)data.Length), "IMFMediaBuffer.SetCurrentLength");
            return buffer;
        }
        catch
        {
            Release(ref buffer);
            throw;
        }
    }

    private static IMFSample CreateSample()
    {
        CheckHr(MFCreateSample(out IMFSample sample), "MFCreateSample");
        return sample;
    }

    private static void Release<T>(ref T com) where T : class?
    {
        if (com is null) return;
        try { Marshal.FinalReleaseComObject(com); }
        catch { /* RCW already released */ }
        com = null!;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_finalized && _writer is not null)
            {
                // Best-effort finalize so a partially written MP4 gets a valid moov atom.
                try { CheckHr(_writer.Finalize(), "IMFSinkWriter.Finalize (dispose)"); }
                catch { /* recording was aborted; file will be discarded by caller */ }
                _finalized = true;
            }
        }
        finally
        {
            Release(ref _writer);
            lock (MfLock)
            {
                if (_mfUsers > 0 && --_mfUsers == 0)
                {
                    try { MFShutdown(); } catch { /* best effort */ }
                }
            }
        }
    }
}
