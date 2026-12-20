namespace DualAudio.Windows.DeviceManager;

public sealed class DeviceProfile
{
    public string EndpointId { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = string.Empty;
    public float Gain { get; set; } = 1.0f; // 0.0 - 1.0
    public bool Muted { get; set; }
    /// <summary>Sync offset in milliseconds (-500..+500). Positive delays this endpoint (plays later).</summary>
    public int SyncOffsetMs { get; set; }
    /// <summary>Last role selected for this device: "Capture", "OutputA", "OutputB", or empty.</summary>
    public string LastSelectedRole { get; set; } = string.Empty;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}
