using System.IO;
using System.Threading;
using PrintSync.Services.Video;

namespace PrintSync.Tests;

public class M21Mp4WriterTests
{
    [Fact]
    public void Mp4Writer_WritesH264AacMp4_WithValidAtoms()
    {
        string dir = Path.Combine(Path.GetTempPath(), "psync-m21-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "test.mp4");
        try
        {
            const int width = 160, height = 120, fps = 15;
            using (var writer = new Mp4Writer(path, width, height, fps, videoBitrate: 800_000, audioSampleRate: 48000, audioChannels: 2))
            {
                Assert.True(writer.HasAudio);
                byte[] bgra = new byte[width * height * 4];
                for (int frame = 0; frame < 30; frame++)
                {
                    for (int i = 0; i < bgra.Length; i += 4)
                    {
                        bgra[i] = (byte)(frame * 4);
                        bgra[i + 1] = (byte)(i % 256);
                        bgra[i + 2] = 200;
                        bgra[i + 3] = 255;
                    }
                    writer.WriteVideoFrame(bgra, width, height, frame * FrameScheduler.FrameDuration100Ns(fps));
                }
                // 1024 stereo 16-bit PCM frames = 4096 bytes.
                byte[] pcm = new byte[1024 * 2 * 2];
                for (int block = 0; block < 3; block++)
                    writer.WriteAudioPcm(pcm, block * 1024 * FrameScheduler.TicksPerSecond / 48000);
                writer.FinalizeFile();
            }

            Assert.True(File.Exists(path));
            byte[] bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 1000, $"MP4 too small: {bytes.Length} bytes");
            Assert.Contains(System.Text.Encoding.ASCII.GetBytes("ftyp"), bytes);
            Assert.Contains(System.Text.Encoding.ASCII.GetBytes("moov"), bytes);
            Assert.Contains(System.Text.Encoding.ASCII.GetBytes("avc1"), bytes);
            Assert.Contains(System.Text.Encoding.ASCII.GetBytes("mp4a"), bytes);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task VideoRecorder_ShortCapture_ProducesMp4AndSurvivesMissingAudioDevice()
    {
        string dir = Path.Combine(Path.GetTempPath(), "psync-m21-rec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "rec.mp4");
        try
        {
            var options = new VideoRecorderOptions(
                0, 0, 160, 120, 15, 1,
                IncludeCursor: false, CaptureSystemAudio: true, CaptureMic: true, OutputPath: path);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
            using var recorder = new VideoRecorder();
            string result = await recorder.RecordAsync(options, cts.Token);
            Assert.Equal(path, result);
            Assert.True(File.Exists(path));
            byte[] bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Length > 500, $"MP4 too small: {bytes.Length} bytes");
            Assert.Contains(System.Text.Encoding.ASCII.GetBytes("ftyp"), bytes);
            Assert.Contains(System.Text.Encoding.ASCII.GetBytes("moov"), bytes);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
