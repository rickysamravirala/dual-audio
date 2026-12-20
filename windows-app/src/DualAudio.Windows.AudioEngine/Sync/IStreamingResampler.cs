namespace DualAudio.Windows.AudioEngine.Sync;

/// <summary>
/// Abstraction for a streaming resampler. Implementations must be allocation-free on Process().
/// ratio = inputFramesConsumed / outputFramesProduced.
/// </summary>
public interface IStreamingResampler
{
    int Channels { get; }
    void Reset();
    void Process(
        ReadOnlySpan<float> input,
        Span<float> output,
        double ratio,
        ref double sourcePosition,
        out int inputFramesConsumed,
        out int outputFramesProduced);
}
