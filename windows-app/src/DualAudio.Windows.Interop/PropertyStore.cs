using System.Runtime.InteropServices;

namespace DualAudio.Windows.Interop;

[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IPropertyStore
{
    [PreserveSig]
    int GetCount(out uint cProps);

    [PreserveSig]
    int GetAt(uint iProp, out PROPERTYKEY pkey);

    [PreserveSig]
    int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

    [PreserveSig]
    int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);

    [PreserveSig]
    int Commit();
}

[StructLayout(LayoutKind.Sequential)]
public struct PROPERTYKEY
{
    public Guid fmtid;
    public uint pid;

    public PROPERTYKEY(Guid fmtid, uint pid)
    {
        this.fmtid = fmtid;
        this.pid = pid;
    }
}

[StructLayout(LayoutKind.Explicit)]
public struct PROPVARIANT : IDisposable
{
    [FieldOffset(0)] public ushort vt;
    [FieldOffset(2)] public ushort wReserved1;
    [FieldOffset(4)] public ushort wReserved2;
    [FieldOffset(6)] public ushort wReserved3;
    [FieldOffset(8)] public IntPtr pointerValue;
    [FieldOffset(8)] public uint uintValue;
    [FieldOffset(8)] public int intValue;
    [FieldOffset(8)] public ushort ushortValue;

    public VarEnum VarType => (VarEnum)vt;

    public string? GetString()
    {
        return VarType switch
        {
            VarEnum.VT_LPWSTR => Marshal.PtrToStringUni(pointerValue),
            _ => null,
        };
    }

    public uint GetUInt() => uintValue;
    public int GetInt() => intValue;
    public ushort GetUShort() => ushortValue;

    public void Dispose()
    {
        PropVariantClear(ref this);
        GC.SuppressFinalize(this);
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT pvar);
}

public static class PropertyKeys
{
    // PKEY_Device_FriendlyName
    public static readonly PROPERTYKEY PKEY_Device_FriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
    // PKEY_Device_DeviceDesc
    public static readonly PROPERTYKEY PKEY_Device_DeviceDesc = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);
    // PKEY_DeviceInterface_FriendlyName
    public static readonly PROPERTYKEY PKEY_DeviceInterface_FriendlyName = new(new Guid("026e516e-b814-414b-83cd-856d6fef4822"), 2);
    // PKEY_Device_EnumeratorName
    public static readonly PROPERTYKEY PKEY_Device_EnumeratorName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);
    // PKEY_AudioEndpoint_FormFactor
    public static readonly PROPERTYKEY PKEY_AudioEndpoint_FormFactor = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0);
    // PKEY_AudioEndpoint_GUID (container)
    public static readonly PROPERTYKEY PKEY_AudioEndpoint_GUID = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 4);
}

public enum AudioEndpointFormFactor : uint
{
    RemoteNetworkDevice = 0,
    Speakers = 1,
    LineLevel = 2,
    Headphones = 3,
    Microphone = 4,
    Headset = 5,
    Handset = 6,
    UnknownDigitalPassthrough = 7,
    SPDIF = 8,
    DigitalAudioDisplayDevice = 9,
    UnknownFormFactor = 0xFFFFFFFF,
}

public static class PropertyStoreAccess
{
    public const int STGM_READ = 0;
}
