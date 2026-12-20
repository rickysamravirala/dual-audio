namespace DualAudio.Windows.DeviceManager;

/// <summary>
/// Pure mapping/validation helpers used by UI and engine wiring.
/// </summary>
public static class AudioEndpointSelectionRules
{
    public const int MinOffsetMs = -500;
    public const int MaxOffsetMs = 500;

    public static bool IsLoopbackSafe(string? captureEndpointId, string? renderEndpointId)
    {
        if (string.IsNullOrWhiteSpace(captureEndpointId) || string.IsNullOrWhiteSpace(renderEndpointId))
            return true;
        return !string.Equals(captureEndpointId, renderEndpointId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Maps per-endpoint sync offsets (slider values, -500..+500, positive delays endpoint) to
    /// non-negative engine delay-line milliseconds. The global baseline is shifted so the earliest
    /// endpoint becomes 0ms and the other is delayed.
    /// </summary>
    public static (int delayMsA, int delayMsB) ComputeDelayMilliseconds(int offsetMsA, int offsetMsB)
    {
        offsetMsA = Math.Clamp(offsetMsA, MinOffsetMs, MaxOffsetMs);
        offsetMsB = Math.Clamp(offsetMsB, MinOffsetMs, MaxOffsetMs);
        // Convert "offset" to relative playback time target. Larger offset = later playback.
        // Delay line can only delay, so shift both by min.
        int min = Math.Min(offsetMsA, offsetMsB);
        int delayA = offsetMsA - min;
        int delayB = offsetMsB - min;
        return (delayA, delayB);
    }

    /// <summary>
    /// Suggests a default offset for the faster (wired) endpoint so it aligns behind Bluetooth.
    /// Positive value delays the wired endpoint.
    /// </summary>
    public static int SuggestOffsetForWiredWhenOtherIsBluetooth(TransportKind wiredKind, TransportKind otherKind, int currentOffsetMs)
    {
        if (otherKind == TransportKind.Bluetooth && wiredKind != TransportKind.Bluetooth)
        {
            // Typical BT A2DP latency is ~150-250ms; 180ms is a reasonable default starting point.
            return Math.Clamp(Math.Max(currentOffsetMs, 180), MinOffsetMs, MaxOffsetMs);
        }
        return Math.Clamp(currentOffsetMs, MinOffsetMs, MaxOffsetMs);
    }
}
