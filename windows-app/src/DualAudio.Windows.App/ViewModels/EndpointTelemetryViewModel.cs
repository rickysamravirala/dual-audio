using CommunityToolkit.Mvvm.ComponentModel;

namespace DualAudio.Windows.App.ViewModels;

public sealed partial class EndpointTelemetryViewModel : ObservableObject
{
    [ObservableProperty] private string _queueDepth = "Queue: --";
    [ObservableProperty] private string _drift = "Drift: --";
    [ObservableProperty] private string _ratio = "Resample: --";
    [ObservableProperty] private string _errors = "Underruns/Overruns/Invalid: --";

    public void Update(string name, double queueDepthMs, double driftPpm, double ratio, long underruns, long overruns, long invalidated)
    {
        QueueDepth = $"{name} queue: {queueDepthMs:F1} ms";
        Drift = $"{name} drift: {driftPpm:+0.00;-0.00;0.00} ppm";
        Ratio = $"{name} resample: {ratio:F6}x";
        Errors = $"{name} underruns/overruns/invalid: {underruns}/{overruns}/{invalidated}";
    }

    public void Clear(string name)
    {
        QueueDepth = $"{name} queue: --";
        Drift = $"{name} drift: --";
        Ratio = $"{name} resample: --";
        Errors = $"{name} underruns/overruns/invalid: --";
    }
}
