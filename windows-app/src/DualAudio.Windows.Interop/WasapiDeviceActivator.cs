using DualAudio.Windows.Core;

namespace DualAudio.Windows.Interop;

public static class WasapiDeviceActivator
{
    public static IMMDevice GetDeviceById(string endpointId)
    {
        var enumerator = MmDeviceEnumeratorFactory.Create();
        try
        {
            HResult.ThrowOnFailure(enumerator.GetDevice(endpointId, out IMMDevice? device), "IMMDeviceEnumerator.GetDevice");
            return device ?? throw new InvalidOperationException($"Device '{endpointId}' not found.");
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.ReleaseComObject(enumerator);
        }
    }

    public static IMMDevice GetDefaultRenderEndpoint()
    {
        var enumerator = MmDeviceEnumeratorFactory.Create();
        try
        {
            HResult.ThrowOnFailure(enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out IMMDevice? device), "GetDefaultAudioEndpoint(Render)");
            return device ?? throw new InvalidOperationException("No default render endpoint.");
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.ReleaseComObject(enumerator);
        }
    }

    public static string GetDeviceId(IMMDevice device)
    {
        HResult.ThrowOnFailure(device.GetId(out string? id), "IMMDevice.GetId");
        return id ?? throw new InvalidOperationException("Device ID was null.");
    }
}
