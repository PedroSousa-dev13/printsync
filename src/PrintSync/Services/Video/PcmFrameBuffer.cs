namespace PrintSync.Services.Video;

/// <summary>
/// Buffers interleaved 16-bit PCM samples and emits fixed-size frames required by the
/// Media Foundation AAC encoder (1024 samples per channel per frame).
/// </summary>
public sealed class PcmFrameBuffer
{
    public const int DefaultFrameSamples = 1024;
    public const int DefaultChannels = 2;
    public const int BytesPerSample = 2;

    private readonly int _frameBytes;
    private readonly List<byte> _pending = [];

    public PcmFrameBuffer(int frameSamples = DefaultFrameSamples, int channels = DefaultChannels)
    {
        if (frameSamples <= 0 || channels <= 0) throw new ArgumentOutOfRangeException();
        _frameBytes = frameSamples * channels * BytesPerSample;
    }

    public int PendingBytes => _pending.Count;

    public void Reset() => _pending.Clear();

    /// <summary>Appends PCM bytes and returns every complete fixed-size frame now available.</summary>
    public List<byte[]> Append(byte[] pcm)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        var frames = new List<byte[]>();
        if (pcm.Length == 0) return frames;
        _pending.AddRange(pcm);
        while (_pending.Count >= _frameBytes)
        {
            byte[] frame = new byte[_frameBytes];
            _pending.CopyTo(0, frame, 0, _frameBytes);
            _pending.RemoveRange(0, _frameBytes);
            frames.Add(frame);
        }
        return frames;
    }

    /// <summary>Returns buffered tail padded with silence to one full frame (or null if empty).</summary>
    public byte[]? FlushPadded()
    {
        if (_pending.Count == 0) return null;
        byte[] frame = new byte[_frameBytes];
        _pending.CopyTo(0, frame, 0, _pending.Count);
        _pending.Clear();
        return frame;
    }
}
