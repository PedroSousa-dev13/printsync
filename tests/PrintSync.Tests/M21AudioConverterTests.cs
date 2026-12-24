using PrintSync.Services.Video;

namespace PrintSync.Tests;

public class M21AudioConverterTests
{
    [Fact]
    public void Convert_Pcm16Stereo48k_PassesThroughExactly()
    {
        byte[] src = new byte[8];
        short l = 12345, r = -6789;
        BitConverter.TryWriteBytes(src.AsSpan(0, 2), l);
        BitConverter.TryWriteBytes(src.AsSpan(2, 2), r);
        byte[] dst = AudioFormatConverter.Convert(src, 2, 16, 48000);
        Assert.Equal(src, dst);
    }

    [Fact]
    public void Convert_MonoPcm16_DuplicatesToStereo()
    {
        byte[] src = new byte[4];
        BitConverter.TryWriteBytes(src.AsSpan(0, 2), (short)16000);
        BitConverter.TryWriteBytes(src.AsSpan(2, 2), (short)-16000);
        byte[] dst = AudioFormatConverter.Convert(src, 1, 16, 48000);
        Assert.Equal(8, dst.Length);
        Assert.Equal(16000, BitConverter.ToInt16(dst, 0));
        Assert.Equal(16000, BitConverter.ToInt16(dst, 2));
        Assert.Equal(-16000, BitConverter.ToInt16(dst, 4));
        Assert.Equal(-16000, BitConverter.ToInt16(dst, 6));
    }

    [Fact]
    public void Convert_Float32Stereo_ClampsAndConverts()
    {
        byte[] src = new byte[16];
        BitConverter.TryWriteBytes(src.AsSpan(0, 4), 0.5f);
        BitConverter.TryWriteBytes(src.AsSpan(4, 4), -0.5f);
        BitConverter.TryWriteBytes(src.AsSpan(8, 4), 2.0f);
        BitConverter.TryWriteBytes(src.AsSpan(12, 4), -2.0f);
        byte[] dst = AudioFormatConverter.Convert(src, 2, 32, 48000, isFloat: true);
        Assert.Equal(16384, BitConverter.ToInt16(dst, 0));
        Assert.Equal(-16384, BitConverter.ToInt16(dst, 2));
        Assert.Equal(32767, BitConverter.ToInt16(dst, 4));
        Assert.Equal(-32767, BitConverter.ToInt16(dst, 6));
    }

    [Fact]
    public void Convert_ResamplesToTargetRate()
    {
        byte[] src = new byte[4 * 24]; // 24 frames at 24 kHz
        for (int i = 0; i < 24; i++) BitConverter.TryWriteBytes(src.AsSpan(i * 4, 2), (short)(i * 1000));
        byte[] dst = AudioFormatConverter.Convert(src, 2, 16, 24000, targetSampleRate: 48000);
        Assert.Equal(48 * 4, dst.Length);
        Assert.Equal(0, BitConverter.ToInt16(dst, 0));
        Assert.Equal(1000, BitConverter.ToInt16(dst, 8)); // 2nd output frame ≈ 0.5 input frame
    }

    [Fact]
    public void PcmFrameBuffer_UsedWithAacFrameSize()
    {
        var buffer = new PcmFrameBuffer();
        var frames = buffer.Append(new byte[PcmFrameBuffer.DefaultFrameSamples * 4]);
        Assert.Single(frames);
        Assert.Equal(4096, frames[0].Length);
    }
}
