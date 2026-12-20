using DualAudio.Windows.AudioEngine.Dsp;
using Xunit;

namespace DualAudio.Windows.AudioEngine.Tests;

public class DelayLineTests
{
    [Fact]
    public void ZeroDelay_PassesThrough()
    {
        var dl = new DelayLine(0);
        float[] data = { 1, 2, 3, 4 };
        dl.ProcessInPlace(data);
        Assert.Equal(new float[] { 1, 2, 3, 4 }, data);
    }

    [Fact]
    public void Delay_DelaysSamplesByConfiguredAmount()
    {
        // 2-sample delay (e.g. 1 frame stereo)
        var dl = new DelayLine(2);

        float[] chunk1 = { 0.1f, 0.2f };
        dl.ProcessInPlace(chunk1);
        // First output should be initial silence.
        Assert.Equal(new float[] { 0f, 0f }, chunk1);

        float[] chunk2 = { 0.3f, 0.4f };
        dl.ProcessInPlace(chunk2);
        // Should now output the first chunk.
        Assert.Equal(new float[] { 0.1f, 0.2f }, chunk2);

        float[] chunk3 = { 0.5f, 0.6f };
        dl.ProcessInPlace(chunk3);
        Assert.Equal(new float[] { 0.3f, 0.4f }, chunk3);
    }

    [Fact]
    public void Delay_AlignmentAcrossMultipleFrames_MatchesExpectedOffset()
    {
        // Delay of 4 samples = 2 stereo frames at 48kHz.
        var dl = new DelayLine(4);
        float[] input = { 1, 1, 2, 2, 3, 3, 4, 4 };
        float[] output = new float[8];

        // Process in 2-frame chunks.
        Array.Copy(input, 0, output, 0, 4);
        dl.ProcessInPlace(output.AsSpan(0, 4)); // should emit silence
        Assert.Equal(new float[] { 0, 0, 0, 0 }, output[..4]);

        Array.Copy(input, 4, output, 4, 4);
        dl.ProcessInPlace(output.AsSpan(4, 4)); // should emit frames 1,2
        Assert.Equal(new float[] { 1, 1, 2, 2 }, output[4..8]);

        // Feed two more frames to flush remaining.
        float[] tail = { 5, 5, 6, 6 };
        dl.ProcessInPlace(tail);
        Assert.Equal(new float[] { 3, 3, 4, 4 }, tail);
    }

    [Fact]
    public void Reset_ReprimesWithSilence()
    {
        var dl = new DelayLine(2);
        float[] a = { 1, 2 };
        dl.ProcessInPlace(a); // primes with input, outputs silence
        dl.Reset();

        float[] b = { 9, 9 };
        dl.ProcessInPlace(b);
        Assert.Equal(new float[] { 0f, 0f }, b); // silence after reset
    }
}
