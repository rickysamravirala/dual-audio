using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DualAudio.Windows.Interop;

public static partial class NativeMethods
{
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial SafeWaitHandle CreateEventW(IntPtr lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetEvent(SafeWaitHandle hEvent);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForSingleObject(SafeWaitHandle hHandle, uint dwMilliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    public static partial uint WaitForMultipleObjects(uint nCount, IntPtr lpHandles, [MarshalAs(UnmanagedType.Bool)] bool bWaitAll, uint dwMilliseconds);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryPerformanceCounter(out long lpPerformanceCount);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool QueryPerformanceFrequency(out long lpFrequency);

    [LibraryImport("avrt.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    public static partial IntPtr AvSetMmThreadCharacteristicsW(string taskName, ref uint taskIndex);

    [LibraryImport("avrt.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    [LibraryImport("avrt.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AvSetMmThreadPriority(IntPtr avrtHandle, AvrtPriority priority);

    public const uint WAIT_OBJECT_0 = 0x00000000;
    public const uint WAIT_TIMEOUT = 0x00000102;
    public const uint WAIT_FAILED = 0xFFFFFFFF;
    public const uint INFINITE = 0xFFFFFFFF;
}

public enum AvrtPriority
{
    VeryLow = -2,
    Low = -1,
    Normal = 0,
    High = 1,
    Critical = 2,
}

/// <summary>
/// RAII wrapper that registers the current thread with MMCSS (e.g. "Pro Audio").
/// Must be created and disposed on the same thread (audio render/capture thread).
/// </summary>
public sealed class MmcssThreadRegistration : IDisposable
{
    private IntPtr _handle;
    private readonly string _taskName;
    private uint _taskIndex;

    private MmcssThreadRegistration(string taskName, IntPtr handle, uint taskIndex)
    {
        _taskName = taskName;
        _handle = handle;
        _taskIndex = taskIndex;
    }

    public static MmcssThreadRegistration? TryEnable(string taskName = "Pro Audio")
    {
        uint index = 0;
        IntPtr handle = NativeMethods.AvSetMmThreadCharacteristicsW(taskName, ref index);
        if (handle == IntPtr.Zero)
        {
            // MMCSS unavailable (e.g. non-Windows / missing service); caller may proceed at normal priority.
            return null;
        }
        return new MmcssThreadRegistration(taskName, handle, index);
    }

    public bool SetPriority(AvrtPriority priority)
    {
        if (_handle == IntPtr.Zero) return false;
        return NativeMethods.AvSetMmThreadPriority(_handle, priority);
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            NativeMethods.AvRevertMmThreadCharacteristics(handle);
        }
        GC.SuppressFinalize(this);
    }

    ~MmcssThreadRegistration() => Dispose();
}

