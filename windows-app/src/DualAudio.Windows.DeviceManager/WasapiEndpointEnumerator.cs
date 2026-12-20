using System.Runtime.InteropServices;
using DualAudio.Windows.Interop;

namespace DualAudio.Windows.DeviceManager;

public sealed class WasapiEndpointEnumerator : IDisposable
{
    private readonly IMMDeviceEnumerator _enumerator;
    private readonly MmNotificationClient _notificationClient;
    private bool _notificationsRegistered;
    private bool _disposed;

    public WasapiEndpointEnumerator()
    {
        _enumerator = MmDeviceEnumeratorFactory.Create();
        _notificationClient = new MmNotificationClient();
        _notificationClient.DeviceChanged += (_, e) => EndpointsChanged?.Invoke(this, e);
    }

    public event EventHandler<DeviceNotificationEventArgs>? EndpointsChanged;

    public void RegisterNotifications()
    {
        ThrowIfDisposed();
        if (_notificationsRegistered) return;
        HResult.ThrowOnFailure(_enumerator.RegisterEndpointNotificationCallback(_notificationClient), "RegisterEndpointNotificationCallback");
        _notificationsRegistered = true;
    }

    public void UnregisterNotifications()
    {
        if (!_notificationsRegistered) return;
        try { _enumerator.UnregisterEndpointNotificationCallback(_notificationClient); } catch { /* best effort */ }
        _notificationsRegistered = false;
    }

    public IReadOnlyList<AudioEndpointInfo> GetActiveRenderEndpoints()
    {
        ThrowIfDisposed();
        var result = new List<AudioEndpointInfo>();
        string? defaultId = TryGetDefaultRenderId();

        HResult.ThrowOnFailure(_enumerator.EnumAudioEndpoints(DataFlow.Render, EndpointState.Active, out IMMDeviceCollection? collection), "EnumAudioEndpoints(Render,Active)");
        if (collection is null) return result;

        try
        {
            HResult.ThrowOnFailure(collection.GetCount(out uint count), "IMMDeviceCollection.GetCount");
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                try
                {
                    HResult.ThrowOnFailure(collection.Item(i, out device), "IMMDeviceCollection.Item");
                    if (device is null) continue;
                    var info = ReadEndpointInfo(device, defaultId);
                    if (info is not null) result.Add(info);
                }
                finally
                {
                    if (device is not null) Marshal.ReleaseComObject(device);
                }
            }
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }

        return result
            .OrderByDescending(d => d.IsDefault)
            .ThenBy(d => d.FriendlyName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public string? TryGetDefaultRenderId()
    {
        ThrowIfDisposed();
        IMMDevice? device = null;
        try
        {
            int hr = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out device);
            if (hr < 0 || device is null) return null;
            HResult.ThrowOnFailure(device.GetId(out string? id), "IMMDevice.GetId(default)");
            return id;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (device is not null) Marshal.ReleaseComObject(device);
        }
    }

    private static AudioEndpointInfo? ReadEndpointInfo(IMMDevice device, string? defaultId)
    {
        HResult.ThrowOnFailure(device.GetId(out string? id), "IMMDevice.GetId");
        if (string.IsNullOrWhiteSpace(id)) return null;

        HResult.ThrowOnFailure(device.GetState(out EndpointState state), "IMMDevice.GetState");
        if (state != EndpointState.Active) return null;

        string friendly = string.Empty;
        string desc = string.Empty;
        string enumeratorName = string.Empty;
        string ifaceName = string.Empty;
        AudioEndpointFormFactor formFactor = AudioEndpointFormFactor.UnknownFormFactor;

        IntPtr storePtr = IntPtr.Zero;
        IPropertyStore? store = null;
        try
        {
            int hr = device.OpenPropertyStore(PropertyStoreAccess.STGM_READ, out storePtr);
            if (hr >= 0 && storePtr != IntPtr.Zero)
            {
                store = (IPropertyStore)Marshal.GetObjectForIUnknown(storePtr);
                friendly = ReadString(store, PropertyKeys.PKEY_Device_FriendlyName)
                           ?? ReadString(store, PropertyKeys.PKEY_DeviceInterface_FriendlyName)
                           ?? string.Empty;
                desc = ReadString(store, PropertyKeys.PKEY_Device_DeviceDesc) ?? string.Empty;
                enumeratorName = ReadString(store, PropertyKeys.PKEY_Device_EnumeratorName) ?? string.Empty;
                ifaceName = ReadString(store, PropertyKeys.PKEY_DeviceInterface_FriendlyName) ?? string.Empty;
                formFactor = ReadFormFactor(store);
            }
        }
        catch
        {
            // Property store failures should not block enumeration.
        }
        finally
        {
            if (store is not null) Marshal.ReleaseComObject(store);
            if (storePtr != IntPtr.Zero) Marshal.Release(storePtr);
        }

        if (string.IsNullOrWhiteSpace(friendly)) friendly = desc;
        if (string.IsNullOrWhiteSpace(friendly)) friendly = id;

        var transport = ClassifyTransport(enumeratorName, friendly, desc, ifaceName);
        return new AudioEndpointInfo(
            id,
            friendly,
            desc,
            transport,
            formFactor.ToString(),
            IsDefault: string.Equals(defaultId, id, StringComparison.OrdinalIgnoreCase),
            IsActive: true);
    }

    private static string? ReadString(IPropertyStore store, PROPERTYKEY key)
    {
        var pv = new PROPVARIANT();
        try
        {
            int hr = store.GetValue(ref key, out pv);
            if (hr < 0) return null;
            return pv.GetString();
        }
        finally
        {
            pv.Dispose();
        }
    }

    private static AudioEndpointFormFactor ReadFormFactor(IPropertyStore store)
    {
        var key = PropertyKeys.PKEY_AudioEndpoint_FormFactor;
        var pv = new PROPVARIANT();
        try
        {
            int hr = store.GetValue(ref key, out pv);
            if (hr < 0) return AudioEndpointFormFactor.UnknownFormFactor;
            // FormFactor is usually VT_UI4.
            uint value = pv.VarType == VarEnum.VT_UI4 ? pv.GetUInt() : (uint)pv.GetInt();
            return Enum.IsDefined(typeof(AudioEndpointFormFactor), value)
                ? (AudioEndpointFormFactor)value
                : AudioEndpointFormFactor.UnknownFormFactor;
        }
        finally
        {
            pv.Dispose();
        }
    }

    internal static TransportKind ClassifyTransport(string enumeratorName, string friendlyName, string description, string interfaceName)
    {
        string all = $"{enumeratorName} {friendlyName} {description} {interfaceName}".ToLowerInvariant();

        if (ContainsAny(all, "bthenum", "bluetooth", "a2dp", "bth", "hands-free ag audio", "le audio"))
            return TransportKind.Bluetooth;
        if (ContainsAny(all, "usb", "vid_", "pid_"))
            return TransportKind.Usb;
        if (ContainsAny(all, "hdmi"))
            return TransportKind.Hdmi;
        if (ContainsAny(all, "displayport", "dp"))
            return TransportKind.DisplayPort;
        if (ContainsAny(all, "hdaudio", "pci", "realtek", "intel smart sound"))
            return TransportKind.Pci;
        if (ContainsAny(all, "virtual", "vb-audio", "cable", "voicemeeter", "loopback"))
            return TransportKind.Virtual;
        if (ContainsAny(all, "analog", "line", "jack", "headphone", "speakers"))
            return TransportKind.Wired;

        // EnumeratorName is the most reliable when present.
        if (enumeratorName.Contains("BTH", StringComparison.OrdinalIgnoreCase) || enumeratorName.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase))
            return TransportKind.Bluetooth;
        if (enumeratorName.Contains("USB", StringComparison.OrdinalIgnoreCase)) return TransportKind.Usb;
        if (enumeratorName.Contains("HDAUDIO", StringComparison.OrdinalIgnoreCase)) return TransportKind.Pci;

        return TransportKind.Unknown;
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (var n in needles)
        {
            if (haystack.Contains(n, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(WasapiEndpointEnumerator));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterNotifications();
        Marshal.ReleaseComObject(_enumerator);
    }
}
