namespace DualAudio.Windows.Interop;

public static class HResult
{
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int AUDCLNT_E_BUFFER_TOO_LARGE = unchecked((int)0x88890006);
    public const int AUDCLNT_S_BUFFER_EMPTY = unchecked((int)0x08890001);
    public const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
    public const int AUDCLNT_E_SERVICE_NOT_RUNNING = unchecked((int)0x88890010);

    public static void ThrowOnFailure(int hr, string operation)
    {
        if (hr < 0)
            throw new System.Runtime.InteropServices.COMException($"{operation} failed (hr=0x{hr:X8})", hr);
    }

    public static bool Succeeded(int hr) => hr >= 0;
    public static bool IsDeviceInvalidated(int hr) => hr == AUDCLNT_E_DEVICE_INVALIDATED;
}
