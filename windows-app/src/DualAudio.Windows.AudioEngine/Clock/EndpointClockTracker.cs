using DualAudio.Windows.Interop;

namespace DualAudio.Windows.AudioEngine.Clock;

public readonly record struct ClockSample(
    long DevicePositionFrames,
    long DeviceQpcTicks,
    long HostQpcTicks,
    ulong DeviceFrequency);

/// <summary>
/// Tracks endpoint clock using IAudioClock::GetPosition/GetFrequency correlated with QPC.
/// Computes actual consumption rate and ppm drift vs nominal sample rate.
/// </summary>
public sealed class EndpointClockTracker
{
    private readonly int _nominalSampleRate;
    private bool _hasBaseline;
    private long _baseDeviceFrames;
    private long _baseQpcTicks;
    private double _smoothedPpm;

    public EndpointClockTracker(int nominalSampleRate)
    {
        if (nominalSampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(nominalSampleRate));
        _nominalSampleRate = nominalSampleRate;
    }

    public double SmoothedPpm => _smoothedPpm;

    public void Reset()
    {
        _hasBaseline = false;
        _baseDeviceFrames = 0;
        _baseQpcTicks = 0;
        _smoothedPpm = 0;
    }

    public ClockSample Read(IAudioClock clock)
    {
        int hr = clock.GetPosition(out ulong pos, out ulong qpcPos);
        HResult.ThrowOnFailure(hr, "IAudioClock.GetPosition");
        hr = clock.GetFrequency(out ulong freq);
        HResult.ThrowOnFailure(hr, "IAudioClock.GetFrequency");
        long hostQpc = QpcClock.NowTicks();
        return new ClockSample((long)pos, (long)qpcPos, hostQpc, freq);
    }

    /// <summary>
    /// Updates drift estimate from a clock sample.
    /// Returns ppm error (positive means device consumes faster than nominal).
    /// </summary>
    public double Update(ClockSample sample)
    {
        if (!_hasBaseline)
        {
            _baseDeviceFrames = sample.DevicePositionFrames;
            _baseQpcTicks = sample.HostQpcTicks;
            _hasBaseline = true;
            _smoothedPpm = 0;
            return 0;
        }

        long deltaFrames = sample.DevicePositionFrames - _baseDeviceFrames;
        long deltaQpc = sample.HostQpcTicks - _baseQpcTicks;
        if (deltaFrames <= 0 || deltaQpc <= 0)
        {
            return _smoothedPpm;
        }

        double elapsedSeconds = QpcClock.TicksToSeconds(deltaQpc);
        if (elapsedSeconds <= 0.01)
        {
            // Too early for stable estimate.
            return _smoothedPpm;
        }

        double actualRate = deltaFrames / elapsedSeconds;
        double ppm = ((actualRate / _nominalSampleRate) - 1.0) * 1_000_000.0;

        // Exponential smoothing to reduce QPC/jitter noise.
        const double alpha = 0.05;
        _smoothedPpm = _hasBaseline && _baseDeviceFrames != sample.DevicePositionFrames
            ? (_smoothedPpm + (alpha * (ppm - _smoothedPpm)))
            : ppm;

        // Periodically rebase to avoid large integer delta precision issues.
        if (elapsedSeconds > 10.0)
        {
            _baseDeviceFrames = sample.DevicePositionFrames;
            _baseQpcTicks = sample.HostQpcTicks;
        }

        return _smoothedPpm;
    }
}
