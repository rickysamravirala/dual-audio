namespace DualAudio.Windows.Interop;

/// <summary>High-resolution clock wrapper around QueryPerformanceCounter.</summary>
public static class QpcClock
{
    public static readonly long Frequency;
    public static readonly double SecondsPerTick;
    public static readonly double TicksPerSecond;

    static QpcClock()
    {
        if (!NativeMethods.QueryPerformanceFrequency(out Frequency) || Frequency <= 0)
            throw new PlatformNotSupportedException("QueryPerformanceFrequency is not available.");
        SecondsPerTick = 1.0 / Frequency;
        TicksPerSecond = Frequency;
    }

    public static long NowTicks()
    {
        NativeMethods.QueryPerformanceCounter(out var ticks);
        return ticks;
    }

    public static double TicksToSeconds(long ticks) => ticks * SecondsPerTick;
    public static long SecondsToTicks(double seconds) => (long)(seconds * TicksPerSecond);
}
