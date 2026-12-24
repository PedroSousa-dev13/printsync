using System.Drawing;
using PrintSync.Services.Video;

namespace PrintSync.Tests;

public class M21VideoHelpersTests
{
    [Fact]
    public void ToEven_And_RequiredLength()
    {
        Assert.Equal((640, 360), Nv12Converter.ToEven(641, 361));
        Assert.Equal((2, 2), Nv12Converter.ToEven(1, 3));
        Assert.Equal(640 * 360 + 320 * 180 * 2, Nv12Converter.RequiredLength(640, 360));
        Assert.Throws<ArgumentException>(() => Nv12Converter.RequiredLength(641, 360));
    }

    [Fact]
    public void ConvertBgraToNv12_UniformColors_MatchExpectedLumaAndChroma()
    {
        // Solid white in BGRA (B=255,G=255,R=255,A=255).
        byte[] bgra = new byte[4 * 4 * 4];
        for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = 255; bgra[i + 1] = 255; bgra[i + 2] = 255; bgra[i + 3] = 255; }
        byte[] nv12 = Nv12Converter.ConvertBgraToNv12(bgra, 4, 4, 16);
        Assert.Equal(4 * 4 + 2 * 2 * 2, nv12.Length);
        for (int i = 0; i < 16; i++) Assert.Equal(235, nv12[i]);
        for (int i = 16; i < nv12.Length; i++) Assert.Equal(128, nv12[i]);

        // Solid black.
        Array.Clear(bgra);
        byte[] black = Nv12Converter.ConvertBgraToNv12(bgra, 4, 4, 16);
        for (int i = 0; i < 16; i++) Assert.Equal(16, black[i]);
        for (int i = 16; i < black.Length; i++) Assert.Equal(128, black[i]);
    }

    [Fact]
    public void ConvertBgraToNv12_OddDimensionsAndStridePadding_Works()
    {
        byte[] bgra = new byte[(7 * 4 + 12) * 5];
        byte[] nv12 = Nv12Converter.ConvertBgraToNv12(bgra, 7, 5, 7 * 4 + 12);
        Assert.Equal(Nv12Converter.RequiredLength(6, 4), nv12.Length);
    }

    [Fact]
    public void PcmFrameBuffer_EmitsFixedFramesAndPadsTail()
    {
        var buffer = new PcmFrameBuffer(frameSamples: 4, channels: 2);
        int frameBytes = 4 * 2 * 2;
        Assert.Empty(buffer.Append(new byte[frameBytes - 1]));
        Assert.Single(buffer.Append(new byte[1]));
        var frames = buffer.Append(new byte[frameBytes * 2 + 3]);
        Assert.Equal(2, frames.Count);
        Assert.All(frames, f => Assert.Equal(frameBytes, f.Length));
        Assert.Equal(3, buffer.PendingBytes);
        byte[] tail = buffer.FlushPadded()!;
        Assert.Equal(frameBytes, tail.Length);
        Assert.Equal(0, buffer.PendingBytes);
        Assert.Null(buffer.FlushPadded());
    }

    [Fact]
    public void FrameScheduler_TimingAndFormatting()
    {
        Assert.Equal(FrameScheduler.TicksPerSecond / 15, FrameScheduler.FrameDuration100Ns(15));
        Assert.Equal(0, FrameScheduler.FrameIndexAt(0, 15));
        Assert.Equal(1, FrameScheduler.FrameIndexAt(FrameScheduler.TicksPerSecond / 15, 15));
        Assert.Equal(66, FrameScheduler.MillisecondsUntilFrame(1, 0, 15));
        Assert.Equal(0, FrameScheduler.MillisecondsUntilFrame(1, FrameScheduler.TicksPerSecond / 15, 15));
        Assert.Equal("00:05", FrameScheduler.FormatElapsed(5 * FrameScheduler.TicksPerSecond));
        Assert.Equal("01:02", FrameScheduler.FormatElapsed(62 * FrameScheduler.TicksPerSecond));
        Assert.Equal(FrameScheduler.TicksPerSecond, FrameScheduler.StopwatchTo100Ns(1000, 1000));
    }
}
