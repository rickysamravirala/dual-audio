namespace DualAudio.Windows.AudioEngine.Sync;

public sealed class DriftControllerConfig
{
    public double TargetFillMs { get; init; } = 120;
    public double MinFillMs { get; init; } = 60;
    public double MaxFillMs { get; init; } = 240;
    /// <summary>Maximum correction magnitude (0.005 = ±0.5%).</summary>
    public double MaxRatioDeviation { get; init; } = 0.005;
    /// <summary>Maximum ratio change per update to avoid audible pitch steps.</summary>
    public double MaxSlewPerSecond { get; init; } = 0.001; // 0.1%/sec
    public double Kp { get; init; } = 0.00004; // ratio per ms of fill error
    public double Ki { get; init; } = 0.000002; // ratio per (ms*sec)
    public double IntegralClampMsSeconds { get; init; } = 5000; // anti-windup
}

/// <summary>
/// PI controller that converts queue fill error into a playback ratio adjustment.
/// Ratio &gt; 1.0 means "consume faster" (drain queue), &lt; 1.0 means "consume slower".
/// </summary>
public sealed class DriftPiController
{
    private readonly DriftControllerConfig _config;
    private double _integral;
    private double _lastRatio = 1.0;

    public DriftPiController(DriftControllerConfig? config = null)
    {
        _config = config ?? new DriftControllerConfig();
        if (_config.MinFillMs >= _config.TargetFillMs || _config.TargetFillMs >= _config.MaxFillMs)
            throw new ArgumentException("Buffer fill bounds must satisfy min < target < max.");
    }

    public double TargetFillMs => _config.TargetFillMs;
    public double MinFillMs => _config.MinFillMs;
    public double MaxFillMs => _config.MaxFillMs;
    public double LastRatio => _lastRatio;
    public double Integral => _integral;

    /// <summary>
    /// Updates the controller and returns the desired playback ratio (source frames per output frame domain).
    /// </summary>
    /// <param name="fillMs">Current queue fill level in milliseconds.</param>
    /// <param name="dtSeconds">Elapsed time since last update, in seconds.</param>
    public double Update(double fillMs, double dtSeconds)
    {
        if (dtSeconds <= 0) return _lastRatio;

        // Positive error => overfilled => speed up consumption (ratio > 1).
        double errorMs = fillMs - _config.TargetFillMs;
        _integral += errorMs * dtSeconds;
        double clamp = _config.IntegralClampMsSeconds;
        if (_integral > clamp) _integral = clamp;
        else if (_integral < -clamp) _integral = -clamp;

        double unclamped = 1.0 + (_config.Kp * errorMs) + (_config.Ki * _integral);
        double min = 1.0 - _config.MaxRatioDeviation;
        double max = 1.0 + _config.MaxRatioDeviation;
        double target = Clamp(unclamped, min, max);

        // Slew-limit to avoid zipper/pitch artifacts.
        double maxDelta = _config.MaxSlewPerSecond * dtSeconds;
        double delta = target - _lastRatio;
        if (delta > maxDelta) delta = maxDelta;
        else if (delta < -maxDelta) delta = -maxDelta;
        _lastRatio += delta;

        return _lastRatio;
    }

    public void Reset(double ratio = 1.0)
    {
        _integral = 0;
        _lastRatio = Clamp(ratio, 1.0 - _config.MaxRatioDeviation, 1.0 + _config.MaxRatioDeviation);
    }

    private static double Clamp(double value, double min, double max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }
}
