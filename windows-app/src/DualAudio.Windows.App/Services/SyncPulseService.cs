using System;
using System.Threading;
using System.Threading.Tasks;

namespace DualAudio.Windows.App.Services;

/// <summary>
/// Generates a short repeating metronome click (48kHz stereo float32) and injects it into the running engine.
/// Runs on a background timer thread; injection uses a lock-free SPSC queue inside the engine.
/// </summary>
public sealed class SyncPulseService : IDisposable
{
    private readonly AudioEngineService _engine;
    private readonly object _gate = new();
    private Timer? _timer;
    private int _beat;
    private bool _disposed;

    // Pre-rendered click buffer (48kHz stereo float32), ~20ms 1kHz sine with decay.
    private readonly float[] _click;

    public SyncPulseService(AudioEngineService engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _click = CreateClickBuffer(sampleRate: 48000, channels: 2, durationMs: 20, frequencyHz: 1000.0);
    }

    public bool IsRunning { get { lock (_gate) return _timer is not null; } }

    public event EventHandler? StateChanged;

    public void Start()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_timer is not null) return;
            _beat = 0;
            _timer = new Timer(OnTick, null, dueTime: 0, period: 1000);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_timer is null) return;
            _timer.Dispose();
            _timer = null;
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Toggle()
    {
        if (IsRunning) Stop(); else Start();
    }

    private void OnTick(object? state)
    {
        try
        {
            if (!_engine.IsRunning) return;
            // Inject click. Every 4th beat slightly louder for orientation.
            int beat = Interlocked.Increment(ref _beat);
            if (beat % 4 == 0)
            {
                _engine.InjectSyncPulse(_click);
            }
            else
            {
                // Quieter click: scale by 0.6 into a temp buffer? avoid alloc by using a prebuilt buffer.
                _engine.InjectSyncPulse(_clickQuiet);
            }
        }
        catch
        {
            // Never throw on timer thread.
        }
    }

    // Lazy-created quiet click.
    private readonly float[] _clickQuiet = CreateClickBuffer(48000, 2, 20, 1000.0, amplitude: 0.35f);

    internal static float[] CreateClickBuffer(int sampleRate, int channels, int durationMs, double frequencyHz, float amplitude = 0.75f)
    {
        int frames = (int)(sampleRate * (durationMs / 1000.0));
        var buffer = new float[frames * channels];
        for (int i = 0; i < frames; i++)
        {
            // Exponential decay envelope to avoid click/pop at end.
            double t = (double)i / sampleRate;
            double env = Math.Exp(-t * 60.0);
            float sample = (float)(Math.Sin(2.0 * Math.PI * frequencyHz * t) * env * amplitude);
            for (int c = 0; c < channels; c++)
            {
                buffer[(i * channels) + c] = sample;
            }
        }
        return buffer;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SyncPulseService));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
