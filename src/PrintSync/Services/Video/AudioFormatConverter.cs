using PrintSync.Services.Localization;

namespace PrintSync.Services.Video;

/// <summary>
/// Pure conversion of WASAPI capture buffers to interleaved 16-bit stereo 48 kHz PCM
/// for the Media Foundation AAC encoder (supports PCM16 and IEEE float32, mono/stereo/multichannel).
/// </summary>
public static class AudioFormatConverter
{
    public const int TargetSampleRate = 48000;
    public const int TargetChannels = 2;

    /// <summary>Converts raw interleaved samples to 16-bit stereo at 48 kHz.</summary>
    public static byte[] Convert(
        byte[] raw,
        int channels,
        int bitsPerSample,
        int sampleRate,
        bool isFloat = false,
        int targetSampleRate = TargetSampleRate)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (channels is < 1 or > 8 || bitsPerSample is not (16 or 32) || sampleRate <= 0 || targetSampleRate <= 0)
            throw new ArgumentException(Localizer.Instance.Get("Video_Error_UnsupportedAudioFormat"));

        int bytesPerSample = bitsPerSample / 8;
        int frameBytes = channels * bytesPerSample;
        int frames = raw.Length / frameBytes;
        if (frames == 0) return [];

        // Downmix to stereo first (average of all channels; mono duplicates).
        float[] left = new float[frames];
        float[] right = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            int offset = i * frameBytes;
            float l = 0, r = 0;
            for (int c = 0; c < channels; c++)
            {
                float value = isFloat
                    ? BitConverter.ToSingle(raw, offset + c * 4)
                    : BitConverter.ToInt16(raw, offset + c * 2) / 32768f;
                value = Math.Clamp(value, -1f, 1f);
                if (c == 0) l += value;
                if (c == 1 || channels == 1) r += value;
                else if (c > 1) { l += value * 0.5f; r += value * 0.5f; }
            }
            left[i] = channels == 1 ? l : l / (1f + (channels - 2) * 0.5f);
            right[i] = channels == 1 ? r : r / (1f + (channels - 2) * 0.5f);
        }

        if (sampleRate == targetSampleRate)
        {
            byte[] output = new byte[frames * 4];
            for (int i = 0; i < frames; i++)
            {
                WriteSample(output, i * 4, left[i], right[i]);
            }
            return output;
        }

        int outFrames = Math.Max(1, (int)Math.Round((double)frames * targetSampleRate / sampleRate));
        byte[] resampled = new byte[outFrames * 4];
        double ratio = (double)sampleRate / targetSampleRate;
        for (int j = 0; j < outFrames; j++)
        {
            double pos = j * ratio;
            int i0 = Math.Min(frames - 1, (int)pos);
            int i1 = Math.Min(frames - 1, i0 + 1);
            float frac = (float)(pos - i0);
            float l = left[i0] + (left[i1] - left[i0]) * frac;
            float r = right[i0] + (right[i1] - right[i0]) * frac;
            WriteSample(resampled, j * 4, l, r);
        }
        return resampled;
    }

    /// <summary>Averages two equal-length PCM16 stereo buffers (e.g. loopback + microphone), with clamping.</summary>
    public static byte[] Mix(byte[] a, byte[] b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Length != b.Length) throw new ArgumentException(Localizer.Instance.Get("Video_Error_BufferLengthMismatch"));
        byte[] result = new byte[a.Length];
        for (int i = 0; i < a.Length; i += 2)
        {
            int sa = BitConverter.ToInt16(a, i);
            int sb = BitConverter.ToInt16(b, i);
            short mixed = (short)Math.Clamp((sa + sb) / 2, short.MinValue, short.MaxValue);
            BitConverter.TryWriteBytes(result.AsSpan(i, 2), mixed);
        }
        return result;
    }

    private static void WriteSample(byte[] output, int offset, float left, float right)
    {
        short l = (short)Math.Clamp((int)Math.Round(left * 32767f), short.MinValue, short.MaxValue);
        short r = (short)Math.Clamp((int)Math.Round(right * 32767f), short.MinValue, short.MaxValue);
        BitConverter.TryWriteBytes(output.AsSpan(offset, 2), l);
        BitConverter.TryWriteBytes(output.AsSpan(offset + 2, 2), r);
    }
}
