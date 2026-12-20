using DualAudio.Windows.AudioEngine.Buffers;

namespace DualAudio.Windows.AudioEngine.Dsp;

/// <summary>
/// Per-endpoint delay line implemented as a ring buffer prefilled with silence.
/// Delay is applied by writing input then reading delayed output; total latency added is DelaySamples.
/// The delay is configured when the line is created/reset (not dynamically resized on RT path).
/// </summary>
public sealed class DelayLine
{
    private readonly LockFreeFloatRingBuffer _buffer;
    private readonly int _delaySamples;

    public DelayLine(int delaySamples)
    {
        if (delaySamples < 0) throw new ArgumentOutOfRangeException(nameof(delaySamples));
        _delaySamples = delaySamples;
        // +1 to keep write/read indices from colliding on full/empty ambiguity.
        _buffer = new LockFreeFloatRingBuffer(Math.Max(2, delaySamples + 1));
        if (delaySamples > 0)
        {
            int written = _buffer.WriteSilence(delaySamples);
            if (written != delaySamples)
                throw new InvalidOperationException("Failed to prime delay line.");
        }
    }

    public int DelaySamples => _delaySamples;

    /// <summary>
    /// Processes samples in-place: pushes input into delay line and replaces with delayed output.
    /// Caller must provide a buffer where input samples are already present.
    /// </summary>
    public void ProcessInPlace(Span<float> samples)
    {
        if (_delaySamples == 0) return;

        // Write current (undelayed) samples, then read delayed samples into same span.
        // This works because we prefilled with delaySamples of silence.
        int written = _buffer.Write(samples);
        // If the buffer couldn't accept all samples, keep alignment by dropping oldest.
        if (written < samples.Length)
        {
            _buffer.Drop(samples.Length - written);
            written += _buffer.Write(samples.Slice(written));
        }

        int read = _buffer.Read(samples);
        if (read < samples.Length)
        {
            // Underflow (should not happen when primed correctly): output silence for remainder.
            samples.Slice(read).Clear();
        }
    }

    public void Reset()
    {
        _buffer.Clear();
        if (_delaySamples > 0)
        {
            _buffer.WriteSilence(_delaySamples);
        }
    }
}
