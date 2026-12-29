using System.Runtime.InteropServices;
using PrintSync.Services.Localization;

namespace PrintSync.Services.Video;

/// <summary>
/// Minimal, exact-vtable COM interop for the Windows Media Foundation SinkWriter (H.264 MP4 + AAC).
/// Vtable slot order was verified against the Windows SDK headers (mfobjects.h / mfreadwrite.h).
/// Unused slots are declared as placeholders to preserve exact offsets.
/// </summary>
internal static class MediaFoundationInterop
{
    public const int MfVersion = 0x00020070;
    public const uint MfStartupFull = 0;

    // Attribute GUIDs (mfapi.h)
    public static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    public static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    public static readonly Guid MF_MT_AUDIO_BLOCK_ALIGNMENT = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    public static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    public static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    public static readonly Guid MF_MT_ALL_SAMPLES_INDEPENDENT = new("c9173739-5e56-461c-b713-46fb995cb95f");

    // Media types (mfapi.h)
    public static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71"); // 'vids'
    public static readonly Guid MFMediaType_Audio = new("73647561-0000-0010-8000-00aa00389b71"); // 'auds'
    public static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71"); // 'H264'
    public static readonly Guid MFVideoFormat_NV12 = new("3231564e-0000-0010-8000-00aa00389b71"); // 'NV12'
    public static readonly Guid MFAudioFormat_PCM = new("00000001-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFAudioFormat_AAC = new("00001610-0000-0010-8000-00aa00389b71");

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFStartup(uint version, uint dwFlags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMediaType(out IMFMediaType ppMFType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateSample(out IMFSample ppIMFSample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);

    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int MFCreateSinkWriterFromURL(
        string pwszOutputURL, IntPtr pByteStream, IntPtr pAttributes, out IMFSinkWriter ppSinkWriter);

    public static ulong Pack2UInt32(uint high, uint low) => ((ulong)high << 32) | low;

    public static void CheckHr(int hr, string operation)
    {
        if (hr < 0) throw new COMException(Localizer.Instance.Format("Error_VideoOperationFailed", operation, hr.ToString("X8")), hr);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaType
    {
        // IMFAttributes slots 0..29
        [PreserveSig] int A00(); [PreserveSig] int A01(); [PreserveSig] int A02(); [PreserveSig] int A03();
        [PreserveSig] int A04(); [PreserveSig] int A05(); [PreserveSig] int A06(); [PreserveSig] int A07();
        [PreserveSig] int A08(); [PreserveSig] int A09(); [PreserveSig] int A10(); [PreserveSig] int A11();
        [PreserveSig] int A12(); [PreserveSig] int A13(); [PreserveSig] int A14(); [PreserveSig] int A15();
        [PreserveSig] int A16(); [PreserveSig] int A17();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue); // slot 18
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue); // slot 19
        [PreserveSig] int A20();
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue); // slot 21
        [PreserveSig] int A22(); [PreserveSig] int A23(); [PreserveSig] int A24();
        [PreserveSig] int A25(); [PreserveSig] int A26(); [PreserveSig] int A27();
        [PreserveSig] int A28(); [PreserveSig] int A29();
        // IMFMediaType slots 30..34
        [PreserveSig] int M30(); [PreserveSig] int M31(); [PreserveSig] int M32();
        [PreserveSig] int M33(); [PreserveSig] int M34();
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSample
    {
        // IMFAttributes slots 0..29
        [PreserveSig] int A00(); [PreserveSig] int A01(); [PreserveSig] int A02(); [PreserveSig] int A03();
        [PreserveSig] int A04(); [PreserveSig] int A05(); [PreserveSig] int A06(); [PreserveSig] int A07();
        [PreserveSig] int A08(); [PreserveSig] int A09(); [PreserveSig] int A10(); [PreserveSig] int A11();
        [PreserveSig] int A12(); [PreserveSig] int A13(); [PreserveSig] int A14(); [PreserveSig] int A15();
        [PreserveSig] int A16(); [PreserveSig] int A17(); [PreserveSig] int A18(); [PreserveSig] int A19();
        [PreserveSig] int A20(); [PreserveSig] int A21(); [PreserveSig] int A22(); [PreserveSig] int A23();
        [PreserveSig] int A24(); [PreserveSig] int A25(); [PreserveSig] int A26(); [PreserveSig] int A27();
        [PreserveSig] int A28(); [PreserveSig] int A29();
        // IMFSample slots 30..43
        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags); // 30
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags); // 31
        [PreserveSig] int GetSampleTime(out long phnsSampleTime); // 32
        [PreserveSig] int SetSampleTime(long hnsSampleTime); // 33
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration); // 34
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration); // 35
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount); // 36
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer); // 37
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer); // 38
        [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer); // 39
        [PreserveSig] int RemoveBufferByIndex(uint dwIndex); // 40
        [PreserveSig] int RemoveAllBuffers(); // 41
        [PreserveSig] int GetTotalLength(out uint pcbTotalLength); // 42
        [PreserveSig] int CopyToBuffer(IntPtr pBuffer); // 43
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
        [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
        [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSinkWriter
    {
        [PreserveSig] int AddStream(IMFMediaType pTargetMediaType, out uint pdwStreamIndex);
        [PreserveSig] int SetInputMediaType(uint dwStreamIndex, IMFMediaType pInputMediaType, IntPtr pEncodingParameters);
        [PreserveSig] int BeginWriting();
        [PreserveSig] int WriteSample(uint dwStreamIndex, IMFSample pSample);
        [PreserveSig] int SendStreamTick(uint dwStreamIndex, long llTimestamp);
        [PreserveSig] int PlaceMarker(uint dwStreamIndex, IntPtr pvContext);
        [PreserveSig] int NotifyEndOfSegment(uint dwStreamIndex);
        [PreserveSig] int Flush(uint dwStreamIndex);
        [PreserveSig] int Finalize();
        [PreserveSig] int GetServiceForStream();
        [PreserveSig] int GetStatistics();
    }
}
