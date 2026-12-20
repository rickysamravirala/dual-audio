using System.Runtime.InteropServices;

namespace DualAudio.Windows.Interop;

[ComImport]
[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMNotificationClient
{
    [PreserveSig]
    int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, EndpointState newState);

    [PreserveSig]
    int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);

    [PreserveSig]
    int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);

    [PreserveSig]
    int OnDefaultDeviceChanged(DataFlow flow, Role role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);

    [PreserveSig]
    int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PROPERTYKEY key);
}

public enum DeviceStateChangeKind
{
    Added,
    Removed,
    StateChanged,
    DefaultChanged,
    PropertyChanged,
}

public sealed class DeviceNotificationEventArgs : EventArgs
{
    public DeviceNotificationEventArgs(DeviceStateChangeKind kind, string? deviceId = null, EndpointState? newState = null)
    {
        Kind = kind;
        DeviceId = deviceId;
        NewState = newState;
    }

    public DeviceStateChangeKind Kind { get; }
    public string? DeviceId { get; }
    public EndpointState? NewState { get; }
}

/// <summary>
/// Managed wrapper for IMMNotificationClient callbacks. Registration/unregistration is handled by caller.
/// </summary>
public sealed class MmNotificationClient : IMMNotificationClient
{
    public event EventHandler<DeviceNotificationEventArgs>? DeviceChanged;

    public int OnDeviceStateChanged(string deviceId, EndpointState newState)
    {
        DeviceChanged?.Invoke(this, new DeviceNotificationEventArgs(DeviceStateChangeKind.StateChanged, deviceId, newState));
        return HResult.S_OK;
    }

    public int OnDeviceAdded(string pwstrDeviceId)
    {
        DeviceChanged?.Invoke(this, new DeviceNotificationEventArgs(DeviceStateChangeKind.Added, pwstrDeviceId));
        return HResult.S_OK;
    }

    public int OnDeviceRemoved(string deviceId)
    {
        DeviceChanged?.Invoke(this, new DeviceNotificationEventArgs(DeviceStateChangeKind.Removed, deviceId));
        return HResult.S_OK;
    }

    public int OnDefaultDeviceChanged(DataFlow flow, Role role, string pwstrDefaultDeviceId)
    {
        DeviceChanged?.Invoke(this, new DeviceNotificationEventArgs(DeviceStateChangeKind.DefaultChanged, pwstrDefaultDeviceId));
        return HResult.S_OK;
    }

    public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key)
    {
        DeviceChanged?.Invoke(this, new DeviceNotificationEventArgs(DeviceStateChangeKind.PropertyChanged, pwstrDeviceId));
        return HResult.S_OK;
    }
}
