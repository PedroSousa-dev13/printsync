using System.Runtime.InteropServices;
using static PrintSync.Services.Video.WasapiInterop;
using IAudioCaptureClient = PrintSync.Services.Video.WasapiInterop.IAudioCaptureClient;
using IAudioClient = PrintSync.Services.Video.WasapiInterop.IAudioClient;
using IMMDevice = PrintSync.Services.Video.WasapiInterop.IMMDevice;
using IMMDeviceEnumerator = PrintSync.Services.Video.WasapiInterop.IMMDeviceEnumerator;

namespace PrintSync.Services.Video;

/// <summary>
/// Captures system audio (WASAPI loopback) or the default microphone as interleaved
/// 16-bit stereo 48 kHz PCM on a dedicated background thread. Failures are non-fatal.
/// </summary>
public sealed class WasapiAudioCapture : IDisposable
{
    private const int ClsCtxAll = 23;

    private IMMDeviceEnumerator? _enumerator;
    private IMMDevice? _device;
    private IAudioClient? _client;
    private IAudioCaptureClient? _capture;
    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _muted;

    private int _sourceChannels = 2;
    private int _sourceBits = 16;
    private int _sourceSampleRate = 48000;
    private bool _sourceIsFloat;

    public bool IsLoopback { get; }
    public bool Muted { get => _muted; set => _muted = value; }
    public bool IsRunning => _thread is { IsAlive: true };
    public string? Error { get; private set; }
    public Action<byte[]>? PcmData { get; set; }

    private WasapiAudioCapture(bool loopback) => IsLoopback = loopback;

    /// <summary>Tries to start capture; returns false with <paramref name="error"/> when no audio device is available.</summary>
    public static bool TryStart(bool loopback, Action<byte[]> onPcm, out WasapiAudioCapture? capture, out string? error)
    {
        capture = null;
        error = null;
        var instance = new WasapiAudioCapture(loopback) { PcmData = onPcm };
        try
        {
            instance.Initialize();
            instance._thread = new Thread(instance.Loop) { IsBackground = true, Name = loopback ? "PrintSync-Loopback" : "PrintSync-Mic" };
            instance._thread.Start();
            capture = instance;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            instance.Dispose();
            return false;
        }
    }

    private void Initialize()
    {
        Guid clsid = CLSID_MMDeviceEnumerator;
        Guid iidEnum = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
        CheckHr(CoCreateInstance(ref clsid, IntPtr.Zero, ClsCtxAll, ref iidEnum, out IntPtr enumPtr), "CoCreateInstance(MMDeviceEnumerator)");
        try { _enumerator = (IMMDeviceEnumerator)Marshal.GetObjectForIUnknown(enumPtr); }
        finally { Marshal.Release(enumPtr); }

        int flow = IsLoopback ? EDataFlowRender : EDataFlowCapture;
        CheckHr(_enumerator.GetDefaultAudioEndpoint(flow, ERoleMultimedia, out _device), "GetDefaultAudioEndpoint");

        Guid iidClient = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        CheckHr(_device.Activate(ref iidClient, ClsCtxAll, IntPtr.Zero, out IntPtr clientPtr), "Activate(IAudioClient)");
        try { _client = (IAudioClient)Marshal.GetObjectForIUnknown(clientPtr); }
        finally { Marshal.Release(clientPtr); }

        uint flags = IsLoopback ? AUDCLNT_STREAMFLAGS_LOOPBACK : 0;
        WAVEFORMATEX requested = new()
        {
            wFormatTag = 1, // WAVE_FORMAT_PCM
            nChannels = 2,
            nSamplesPerSec = AudioFormatConverter.TargetSampleRate,
            nBlockAlign = 4,
            nAvgBytesPerSec = AudioFormatConverter.TargetSampleRate * 4,
            wBitsPerSample = 16,
            cbSize = 0
        };
        IntPtr formatPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WAVEFORMATEX>());
        try
        {
            Marshal.StructureToPtr(requested, formatPtr, false);
            int hr = _client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, BufferDuration100Ns, 0, formatPtr, IntPtr.Zero);
            if (hr < 0)
            {
                // Device mix format may be float32 or a different sample rate; convert to PCM16 stereo 48 kHz.
                CheckHr(_client.GetMixFormat(out IntPtr mixPtr), "GetMixFormat");
                try
                {
                    WAVEFORMATEX mix = Marshal.PtrToStructure<WAVEFORMATEX>(mixPtr);
                    _sourceChannels = mix.nChannels;
                    _sourceBits = mix.wBitsPerSample;
                    _sourceSampleRate = (int)mix.nSamplesPerSec;
                    _sourceIsFloat = mix.wFormatTag == 3
                        || (mix.wFormatTag == 0xFFFE && mix.cbSize >= 22 && Marshal.ReadInt32(mixPtr, 24) == 3);
                    CheckHr(_client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, BufferDuration100Ns, 0, mixPtr, IntPtr.Zero),
                        "IAudioClient.Initialize(mix format)");
                }
                finally { Marshal.FreeCoTaskMem(mixPtr); }
            }
        }
        finally { Marshal.FreeCoTaskMem(formatPtr); }

        Guid iidCapture = IID_IAudioCaptureClient;
        CheckHr(_client.GetService(ref iidCapture, out IntPtr capturePtr), "IAudioClient.GetService(IAudioCaptureClient)");
        try { _capture = (IAudioCaptureClient)Marshal.GetObjectForIUnknown(capturePtr); }
        finally { Marshal.Release(capturePtr); }

        CheckHr(_client.Start(), "IAudioClient.Start");
    }

    private void Loop()
    {
        while (!_stop)
        {
            try
            {
                CheckHr(_capture!.GetNextPacketSize(out uint packetFrames), "GetNextPacketSize");
                if (packetFrames == 0)
                {
                    Thread.Sleep(20);
                    continue;
                }
                while (packetFrames > 0 && !_stop)
                {
                    CheckHr(_capture.GetBuffer(out IntPtr data, out uint frames, out uint flags,
                        out _, out _), "IAudioCaptureClient.GetBuffer");
                    int bytesPerFrame = _sourceChannels * (_sourceBits / 8);
                    int byteCount = (int)frames * bytesPerFrame;
                    byte[] raw = new byte[byteCount];
                    Marshal.Copy(data, raw, 0, byteCount);
                    bool silent = (flags & 0x00000002) != 0; // AUDCLNT_BUFFERFLAGS_SILENT
                    CheckHr(_capture.ReleaseBuffer(frames), "IAudioCaptureClient.ReleaseBuffer");

                    if (!silent && !_muted && byteCount > 0)
                    {
                        byte[] pcm = AudioFormatConverter.Convert(raw, _sourceChannels, _sourceBits,
                            _sourceSampleRate, _sourceIsFloat);
                        PcmData?.Invoke(pcm);
                    }
                    CheckHr(_capture.GetNextPacketSize(out packetFrames), "GetNextPacketSize");
                }
            }
            catch (Exception ex)
            {
                Error = ex.Message;
                break;
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        if (_thread is not null && _thread.IsAlive && Thread.CurrentThread != _thread)
        {
            try { _thread.Join(500); } catch { /* best effort */ }
        }
        _thread = null;
        try { _client?.Stop(); } catch { /* device may have disappeared */ }
        Release(ref _capture);
        Release(ref _client);
        Release(ref _device);
        Release(ref _enumerator);
    }

    private static void Release<T>(ref T com) where T : class?
    {
        if (com is null) return;
        try { Marshal.FinalReleaseComObject(com); } catch { }
        com = null!;
    }
}
