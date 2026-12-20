namespace DualAudio.Windows.AudioEngine.Dsp;

/// <summary>
/// Per-endpoint gain/mute state. Atomic fields for cross-thread updates from UI/control thread.
/// </summary>
public sealed class EndpointGain
{
    private int _gainMilli; // 1000 = unity
    private int _muted;     // 0/1

    public EndpointGain(float initialGain = 1.0f, bool muted = false)
    {
        _gainMilli = (int)Math.Round(initialGain * 1000f);
        _muted = muted ? 1 : 0;
    }

    public float Gain
    {
        get => Volatile.Read(ref _gainMilli) / 1000f;
        set => Volatile.Write(ref _gainMilli, (int)Math.Round(Math.Clamp(value, 0f, 4f) * 1000f));
    }

    public bool Muted
    {
        get => Volatile.Read(ref _muted) != 0;
        set => Volatile.Write(ref _muted, value ? 1 : 0);
    }

    /// <summary>Applies gain/mute in-place. No allocations.</summary>
    public void Apply(Span<float> samples)
    {
        if (Volatile.Read(ref _muted) != 0)
        {
            samples.Clear();
            return;
        }

        float gain = Volatile.Read(ref _gainMilli) / 1000f;
        if (Math.Abs(gain - 1.0f) < 0.0001f) return;
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] *= gain;
        }
    }
}
