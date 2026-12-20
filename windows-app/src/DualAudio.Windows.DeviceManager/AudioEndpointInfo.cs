namespace DualAudio.Windows.DeviceManager;

public enum TransportKind
{
    Unknown = 0,
    Bluetooth,
    Usb,
    Hdmi,
    DisplayPort,
    Pci,
    Virtual,
    Wired,
}

public sealed record AudioEndpointInfo(
    string Id,
    string FriendlyName,
    string DeviceDescription,
    TransportKind Transport,
    string FormFactor,
    bool IsDefault,
    bool IsActive)
{
    public string TransportBadge => Transport switch
    {
        TransportKind.Bluetooth => "Bluetooth",
        TransportKind.Usb => "Wired/USB",
        TransportKind.Hdmi => "HDMI",
        TransportKind.DisplayPort => "DisplayPort",
        TransportKind.Pci => "Wired (PCI)",
        TransportKind.Virtual => "Virtual",
        TransportKind.Wired => "Wired",
        _ => "Unknown",
    };

    public bool IsBluetooth => Transport == TransportKind.Bluetooth;

    public string DisplayLabel => $"{FriendlyName} [{TransportBadge}]";
}
