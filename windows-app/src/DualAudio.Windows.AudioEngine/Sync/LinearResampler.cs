using DualAudio.Windows.AudioEngine.Diagnostics;

namespace DualAudio.Windows.AudioEngine.Sync;

/// <summary>
/// Streaming linear resampler with an adjustable ratio.
/// ratio = inputSamplesConsumedPerOutputSample (i.e. source frames / output frames).
/// > 1.0 drains source faster (used when queue is over target).
/// < 1.0 drains source slower (used when queue is under target).
///
/// Design goals: no allocations, deterministic, safe on RT thread.
/// Quality note: linear interpolation is a minimal, vetted baseline; the IStreamingResampler
/// interface allows swapping in a polyphase/sinc resampler behind the same API (or a C-ABI P/Invoke).
/// </summary>
public sealed class LinearResampler : IStreamingResampler
{
    private readonly int _channels;
    private readonly float[] _lastFrame;
    private bool _hasLastFrame;

    public LinearResampler(int channels)
    {
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        _channels = channels;
        _lastFrame = new float[channels];
    }

    public int Channels => _channels;
    public bool HasLastFrame => _hasLastFrame;

    public void Reset()
    {
        Array.Clear(_lastFrame);
        _hasLastFrame = false;
    }

    public void Prime(ReadOnlySpan<float> frame)
    {
        if (frame.Length < _channels) return;
        frame.Slice(0, _channels).CopyTo(_lastFrame);
        _hasLastFrame = true;
    }

    /// <summary>
    /// Resamples interleaved frames from <paramref name="input"/> into <paramref name="output"/>.
    /// sourcePosition is the fractional index within <paramref name="input"/> (in frames) of the next output sample.
    /// It may be negative when the interpolation anchor is the previous chunk's last frame.
    /// On return, sourcePosition is advanced and normalized so the caller should drop <paramref name="inputFramesConsumed"/>
    /// frames from the front of the source and then subtract consumed frames from sourcePosition (done by this method).
    /// </summary>
    public void Process(
        ReadOnlySpan<float> input,
        Span<float> output,
        double ratio,
        ref double sourcePosition,
        out int inputFramesConsumed,
        out int outputFramesProduced)
    {
        if (ratio <= 0) throw new ArgumentOutOfRangeException(nameof(ratio));

        int availableInputFrames = input.Length / _channels;
        int maxOutputFrames = output.Length / _channels;
        int produced = 0;

        while (produced < maxOutputFrames)
        {
            double src = sourcePosition;
            int i0 = (int)Math.Floor(src);
            double frac = src - i0;
            int i1 = i0 + 1;

            // Need i1 within input to interpolate. Allow i0 == -1 (use lastFrame).
            if (i1 >= availableInputFrames)
            {
                break;
            }
            if (i0 < -1)
            {
                sourcePosition = -1;
                i0 = -1;
                frac = sourcePosition - i0;
                i1 = 0;
            }

            int outOffset = produced * _channels;
            if (i0 < 0)
            {
                if (!_hasLastFrame)
                {
                    // No history: copy nearest input frame.
                    int inOffset = i1 * _channels;
                    for (int c = 0; c < _channels; c++) output[outOffset + c] = input[inOffset + c];
                }
                else
                {
                    float t = (float)frac;
                    int inOffset1 = i1 * _channels;
                    for (int c = 0; c < _channels; c++)
                    {
                        float a = _lastFrame[c];
                        float b = input[inOffset1 + c];
                        output[outOffset + c] = a + ((b - a) * t);
                    }
                }
            }
            else
            {
                int inOffset0 = i0 * _channels;
                if (frac <= 1e-9)
                {
                    for (int c = 0; c < _channels; c++) output[outOffset + c] = input[inOffset0 + c];
                }
                else
                {
                    int inOffset1 = i1 * _channels;
                    float t = (float)frac;
                    for (int c = 0; c < _channels; c++)
                    {
                        float a = input[inOffset0 + c];
                        float b = input[inOffset1 + c];
                        output[outOffset + c] = a + ((b - a) * t);
                    }
                }
            }

            produced++;
            sourcePosition += ratio;
        }

        // Consume whole frames that are no longer needed.
        // Keep one frame of history (the last consumed frame) so interpolation can reference it.
        int safeConsume = (int)Math.Floor(sourcePosition) - 1;
        if (safeConsume < 0) safeConsume = 0;
        if (safeConsume > availableInputFrames) safeConsume = availableInputFrames;

        if (safeConsume > 0)
        {
            int lastOffset = (safeConsume - 1) * _channels;
            input.Slice(lastOffset, _channels).CopyTo(_lastFrame);
            _hasLastFrame = true;
        }

        sourcePosition -= safeConsume;
        inputFramesConsumed = safeConsume;
        outputFramesProduced = produced;
    }
}
