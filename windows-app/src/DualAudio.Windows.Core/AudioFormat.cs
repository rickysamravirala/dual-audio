namespace DualAudio.Windows.Core;

public readonly record struct AudioFormat(int SampleRate, int Channels)
{
    public static AudioFormat Canonical48kStereo => new(48000, 2);
    public int BytesPerSample => sizeof(float);
    public int BlockAlign => Channels * BytesPerSample;
    public int FramesForDurationMs(double ms) => (int)Math.Round(SampleRate * (ms / 1000.0));
    public double MsForFrames(int frames) => frames * 1000.0 / SampleRate;
    public TimeSpan TimeForFrames(long frames) => TimeSpan.FromSeconds((double)frames / SampleRate);
}

public readonly record struct EndpointId(string Value)
{
    public override string ToString() => Value;
}

/// <summary>Identifies a render endpoint and guards loopback feedback.</summary>
public readonly record struct EndpointRef(EndpointId Id, string Name, bool IsRender)
{
    public bool IsLoopbackSafeAgainst(EndpointRef captureEndpoint)
    {
        // A render endpoint must not be used as the capture source for its own loopback path.
        // For process/system loopback we compare endpoint IDs explicitly.
        return !string.Equals(Id.Value, captureEndpoint.Id.Value, StringComparison.OrdinalIgnoreCase);
    }
}
