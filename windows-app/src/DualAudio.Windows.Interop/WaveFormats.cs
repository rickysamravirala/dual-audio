using System.Runtime.InteropServices;

namespace DualAudio.Windows.Interop;

[Flags]
public enum AudioClientStreamFlags : uint
{
    None = 0,
    AUDCLNT_STREAMFLAGS_CROSSPROCESS = 0x00010000,
    AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000,
    AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000,
    AUDCLNT_STREAMFLAGS_NOPERSIST = 0x00080000,
    AUDCLNT_STREAMFLAGS_RATEADJUST = 0x00100000,
    AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000,
    AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000,
}

public enum AudioClientShareMode
{
    Shared = 0,
    Exclusive = 1,
}

public enum DataFlow
{
    Render = 0,
    Capture = 1,
    All = 2,
}

public enum Role
{
    Console = 0,
    Multimedia = 1,
    Communications = 2,
}

public enum EndpointState : uint
{
    Active = 0x00000001,
    Disabled = 0x00000002,
    NotPresent = 0x00000004,
    Unplugged = 0x00000008,
    All = 0x0000000F,
}

public static class WasapiGuids
{
    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    public static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    public static readonly Guid IID_IAudioClock = new("CD63314F-3FBA-4a1b-812C-EF96358728E7");
    public static readonly Guid IID_IAudioStreamVolume = new("93014887-242D-4068-8A15-CF5E93B90FE3");
    public static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
}

[StructLayout(LayoutKind.Sequential)]
public struct WAVEFORMATEX
{
    public ushort wFormatTag;
    public ushort nChannels;
    public uint nSamplesPerSec;
    public uint nAvgBytesPerSec;
    public ushort nBlockAlign;
    public ushort wBitsPerSample;
    public ushort cbSize;

    public static WAVEFORMATEX PcmFloat32(int sampleRate, int channels)
    {
        ushort bits = 32;
        ushort blockAlign = (ushort)(channels * (bits / 8));
        return new WAVEFORMATEX
        {
            wFormatTag = 3, // WAVE_FORMAT_IEEE_FLOAT
            nChannels = (ushort)channels,
            nSamplesPerSec = (uint)sampleRate,
            nAvgBytesPerSec = (uint)(sampleRate * blockAlign),
            nBlockAlign = blockAlign,
            wBitsPerSample = bits,
            cbSize = 0,
        };
    }
}

/// <summary>WAVEFORMATEXTENSIBLE for explicit float32/extensible negotiation.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct WAVEFORMATEXTENSIBLE
{
    public WAVEFORMATEX Format;
    public ushort wValidBitsPerSample;
    public uint dwChannelMask;
    public Guid SubFormat;

    public static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");
    public static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new("00000001-0000-0010-8000-00aa00389b71");
    public const uint SPEAKER_FRONT_LEFT = 0x1;
    public const uint SPEAKER_FRONT_RIGHT = 0x2;

    public static WAVEFORMATEXTENSIBLE IeeeFloat32Stereo(int sampleRate)
    {
        ushort bits = 32;
        ushort channels = 2;
        ushort blockAlign = (ushort)(channels * (bits / 8));
        return new WAVEFORMATEXTENSIBLE
        {
            Format = new WAVEFORMATEX
            {
                wFormatTag = 0xFFFE, // WAVE_FORMAT_EXTENSIBLE
                nChannels = channels,
                nSamplesPerSec = (uint)sampleRate,
                nAvgBytesPerSec = (uint)(sampleRate * blockAlign),
                nBlockAlign = blockAlign,
                wBitsPerSample = bits,
                cbSize = 22,
            },
            wValidBitsPerSample = 32,
            dwChannelMask = SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT,
            SubFormat = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT,
        };
    }
}
