using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DualAudio.Protocol.V1;
using DualAudio.Windows.App.Services;
using DualAudio.Windows.AudioEngine.Buffers;
using DualAudio.Windows.AudioEngine.Dsp;
using DualAudio.Windows.DeviceManager;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;

namespace DualAudio.Windows.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DeviceEnumerationService _devices;
    private readonly AudioEngineService _engine;
    private readonly SyncPulseService _syncPulse;
    private readonly DeviceProfileStore _profiles;
    private readonly DispatcherQueue _dispatcher;
    private readonly DispatcherQueueTimer _telemetryTimer;
    private bool _suppressSelectionSideEffects;
    private bool _disposed;

    public ObservableCollection<AudioEndpointInfo> CaptureDevices { get; } = new();
    public ObservableCollection<AudioEndpointInfo> OutputDevices { get; } = new();

    public EndpointTelemetryViewModel TelemetryA { get; } = new();
    public EndpointTelemetryViewModel TelemetryB { get; } = new();

    public ObservableCollection<CodecOption> LanBridgeCodecs { get; } = new()
    {
        new CodecOption(AudioCodec.AUDIO_CODEC_OPUS),
        new CodecOption(AudioCodec.AUDIO_CODEC_PCM16),
        new CodecOption(AudioCodec.AUDIO_CODEC_PCM_FLOAT32),
    };

    [ObservableProperty] private AudioEndpointInfo? _selectedCaptureDevice;
    [ObservableProperty] private AudioEndpointInfo? _selectedOutputA;
    [ObservableProperty] private AudioEndpointInfo? _selectedOutputB;

    [ObservableProperty] private double _volumeA = 100;
    [ObservableProperty] private double _volumeB = 100;
    [ObservableProperty] private bool _mutedA;
    [ObservableProperty] private bool _mutedB;
    [ObservableProperty] private double _offsetA;
    [ObservableProperty] private double _offsetB;

    [ObservableProperty] private bool _lanBridgeEnabled;
    [ObservableProperty] private string _lanBridgeHost = "Android";
    [ObservableProperty] private int _lanBridgeDataPort = 59111;
    [ObservableProperty] private int _lanBridgeControlPort = 59110;
    [ObservableProperty] private CodecOption? _lanBridgeCodec;
    [ObservableProperty] private string _lanBridgeStatus = "LAN bridge off";
    [ObservableProperty] private int _lanBridgePacketsSent;
    [ObservableProperty] private int _lanBridgePacketsLost;

    [ObservableProperty] private string _statusText = "Stopped";
    [ObservableProperty] private SolidColorBrush _statusColor = new(Microsoft.UI.Colors.Gray);
    [ObservableProperty] private string _captureWarning = "Capture uses WASAPI loopback of the selected render endpoint. Do not select the same endpoint as an output.";
    [ObservableProperty] private string _outputAWarning = string.Empty;
    [ObservableProperty] private string _outputBWarning = string.Empty;
    [ObservableProperty] private string _syncPulseStatus = "Sync pulse stopped.";
    [ObservableProperty] private string _footerHint = "Tip: delay the faster/wired endpoint (positive offset) so it lines up with Bluetooth.";
    [ObservableProperty] private bool _isMinimizedToTray;

    public string OffsetALabel => FormatOffsetLabel(OffsetA, SelectedOutputA);
    public string OffsetBLabel => FormatOffsetLabel(OffsetB, SelectedOutputB);

    public bool IsRunning
    {
        get => _engine.IsRunning;
        set
        {
            if (value == _engine.IsRunning) return;
            if (value) StartEngine();
            else StopEngine();
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(StatusColor));
        }
    }

    public MainViewModel(DeviceEnumerationService devices, AudioEngineService engine, SyncPulseService syncPulse, DeviceProfileStore profiles)
    {
        _devices = devices;
        _engine = engine;
        _syncPulse = syncPulse;
        _profiles = profiles;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _telemetryTimer = _dispatcher.CreateTimer();
        _telemetryTimer.Interval = TimeSpan.FromMilliseconds(500);
        _telemetryTimer.Tick += (_, _) => RefreshTelemetry();

        _devices.DevicesChanged += Devices_DevicesChanged;
        _syncPulse.StateChanged += (_, _) => _dispatcher.TryEnqueue(() => SyncPulseStatus = _syncPulse.IsRunning ? "Sync pulse playing (1 Hz metronome click)." : "Sync pulse stopped.");

        RefreshDevices();
        TelemetryA.Clear("A");
        TelemetryB.Clear("B");
    }

    [RelayCommand]
    public void RefreshDevices()
    {
        _suppressSelectionSideEffects = true;
        try
        {
            var previousCapture = SelectedCaptureDevice?.Id;
            var previousA = SelectedOutputA?.Id;
            var previousB = SelectedOutputB?.Id;

            var endpoints = _devices.GetActiveRenderEndpoints();
            CaptureDevices.Clear();
            OutputDevices.Clear();
            foreach (var ep in endpoints)
            {
                CaptureDevices.Add(ep);
                OutputDevices.Add(ep);
            }

            string? defaultId = _devices.GetDefaultRenderEndpointId();
            SelectedCaptureDevice = CaptureDevices.FirstOrDefault(d => d.Id == previousCapture)
                                    ?? CaptureDevices.FirstOrDefault(d => d.Id == defaultId)
                                    ?? CaptureDevices.FirstOrDefault();
            SelectedOutputA = OutputDevices.FirstOrDefault(d => d.Id == previousA) ?? PickDefaultOutputA(defaultId);
            SelectedOutputB = OutputDevices.FirstOrDefault(d => d.Id == previousB) ?? PickDefaultOutputB(defaultId, SelectedOutputA?.Id);

            ApplyProfilesForSelection();
            ValidateSelections();
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }
    }

    private AudioEndpointInfo? PickDefaultOutputA(string? defaultId)
    {
        // Prefer a non-default endpoint if possible to reduce accidental capture==output selection.
        return OutputDevices.FirstOrDefault(d => !string.Equals(d.Id, defaultId, StringComparison.OrdinalIgnoreCase))
               ?? OutputDevices.FirstOrDefault();
    }

    private AudioEndpointInfo? PickDefaultOutputB(string? defaultId, string? selectedA)
    {
        var bt = OutputDevices.FirstOrDefault(d => d.IsBluetooth && d.Id != selectedA);
        if (bt is not null) return bt;
        return OutputDevices.FirstOrDefault(d => d.Id != selectedA && d.Id != defaultId)
               ?? OutputDevices.FirstOrDefault(d => d.Id != selectedA)
               ?? OutputDevices.FirstOrDefault();
    }

    [RelayCommand]
    public void ToggleSyncPulse() => _syncPulse.Toggle();

    [RelayCommand]
    public void ToggleLanBridge()
    {
        LanBridgeEnabled = !LanBridgeEnabled;
        if (LanBridgeEnabled)
        {
            // Create a bridge ring buffer sized for ~10 seconds of 48k stereo.
            int capacitySamples = AudioMath.MsToFrames(10000, 48000) * 2;
            var bridgeSource = new LockFreeFloatRingBuffer(capacitySamples);
            _engine.SetBridgeSink(bridgeSource);
            LanBridgeStatus = $"LAN bridge on (host {LanBridgeHost}, data port {LanBridgeDataPort})";
        }
        else
        {
            _engine.SetBridgeSink(null);
            LanBridgeStatus = "LAN bridge off";
        }
    }

    private void Devices_DevicesChanged(object? sender, EventArgs e)
    {
        _dispatcher.TryEnqueue(() =>
        {
            RefreshDevices();
            // If a running endpoint disappeared, stop for safety.
            if (_engine.IsRunning)
            {
                var aMissing = SelectedOutputA is null || !OutputDevices.Any(d => d.Id == SelectedOutputA.Id);
                var bMissing = SelectedOutputB is null || !OutputDevices.Any(d => d.Id == SelectedOutputB.Id);
                var capMissing = SelectedCaptureDevice is null || !CaptureDevices.Any(d => d.Id == SelectedCaptureDevice.Id);
                if (aMissing || bMissing || capMissing)
                {
                    StopEngine();
                    StatusText = "Stopped (device change detected).";
                    StatusColor = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
                    OnPropertyChanged(nameof(IsRunning));
                }
            }
        });
    }

    private void StartEngine()
    {
        ValidateSelections();
        if (SelectedCaptureDevice is null || SelectedOutputA is null || SelectedOutputB is null)
        {
            StatusText = "Select capture and two output devices.";
            StatusColor = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
            return;
        }
        if (!AudioEndpointSelectionRules.IsLoopbackSafe(SelectedCaptureDevice.Id, SelectedOutputA.Id) ||
            !AudioEndpointSelectionRules.IsLoopbackSafe(SelectedCaptureDevice.Id, SelectedOutputB.Id))
        {
            StatusText = "Cannot start: capture endpoint must not match an output endpoint.";
            StatusColor = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
            return;
        }
        if (string.Equals(SelectedOutputA.Id, SelectedOutputB.Id, StringComparison.OrdinalIgnoreCase))
        {
            StatusText = "Select two different output devices.";
            StatusColor = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
            return;
        }

        try
        {
            _engine.Start(SelectedCaptureDevice, SelectedOutputA, SelectedOutputB, (int)OffsetA, (int)OffsetB, (float)(VolumeA / 100.0), (float)(VolumeB / 100.0), MutedA, MutedB);
            _profiles.SetLastSelectedRole(SelectedCaptureDevice.Id, "Capture", SelectedCaptureDevice.FriendlyName);
            _profiles.SetLastSelectedRole(SelectedOutputA.Id, "OutputA", SelectedOutputA.FriendlyName);
            _profiles.SetLastSelectedRole(SelectedOutputB.Id, "OutputB", SelectedOutputB.FriendlyName);
            PersistCurrentProfiles();
            _profiles.Save();
            _telemetryTimer.Start();
            StatusText = "Running";
            StatusColor = new SolidColorBrush(Microsoft.UI.Colors.ForestGreen);
        }
        catch (Exception ex)
        {
            StatusText = $"Start failed: {ex.Message}";
            StatusColor = new SolidColorBrush(Microsoft.UI.Colors.OrangeRed);
        }
    }

    private void StopEngine()
    {
        try
        {
            _syncPulse.Stop();
            _engine.Stop();
            PersistCurrentProfiles();
            _profiles.Save();
        }
        finally
        {
            _telemetryTimer.Stop();
            StatusText = "Stopped";
            StatusColor = new SolidColorBrush(Microsoft.UI.Colors.Gray);
            TelemetryA.Clear("A");
            TelemetryB.Clear("B");
        }
    }

    private void RefreshTelemetry()
    {
        if (!_engine.IsRunning) return;
        var snap = _engine.GetMetricsSnapshot();
        TelemetryA.Update("A", snap.Endpoint.QueueDepthMs, snap.Endpoint.DriftPpm, snap.Endpoint.Ratio, snap.Endpoint.Underruns, snap.Endpoint.Overruns, snap.Endpoint.DeviceInvalidated);
        TelemetryB.Update("B", snap.EndpointB.QueueDepthMs, snap.EndpointB.DriftPpm, snap.EndpointB.Ratio, snap.EndpointB.Underruns, snap.EndpointB.Overruns, snap.EndpointB.DeviceInvalidated);
    }

    partial void OnSelectedCaptureDeviceChanged(AudioEndpointInfo? value)
    {
        if (_suppressSelectionSideEffects) return;
        ValidateSelections();
        if (value is not null) { _profiles.SetLastSelectedRole(value.Id, "Capture", value.FriendlyName); _profiles.Save(); }
    }

    partial void OnSelectedOutputAChanged(AudioEndpointInfo? value)
    {
        if (_suppressSelectionSideEffects) return;
        LoadProfileForA(value);
        AutoSuggestOffset();
        ValidateSelections();
        OnPropertyChanged(nameof(OffsetALabel));
        if (value is not null) { _profiles.SetLastSelectedRole(value.Id, "OutputA", value.FriendlyName); PersistCurrentProfiles(); _profiles.Save(); }
    }

    partial void OnSelectedOutputBChanged(AudioEndpointInfo? value)
    {
        if (_suppressSelectionSideEffects) return;
        LoadProfileForB(value);
        AutoSuggestOffset();
        ValidateSelections();
        OnPropertyChanged(nameof(OffsetBLabel));
        if (value is not null) { _profiles.SetLastSelectedRole(value.Id, "OutputB", value.FriendlyName); PersistCurrentProfiles(); _profiles.Save(); }
    }

    partial void OnVolumeAChanged(double value)
    {
        if (SelectedOutputA is not null) _engine.ApplyGain(SelectedOutputA.Id, (float)(value / 100.0));
        if (!_suppressSelectionSideEffects) { PersistCurrentProfiles(); _profiles.Save(); }
    }

    partial void OnVolumeBChanged(double value)
    {
        if (SelectedOutputB is not null) _engine.ApplyGain(SelectedOutputB.Id, (float)(value / 100.0));
        if (!_suppressSelectionSideEffects) { PersistCurrentProfiles(); _profiles.Save(); }
    }

    partial void OnMutedAChanged(bool value)
    {
        if (SelectedOutputA is not null) _engine.ApplyMute(SelectedOutputA.Id, value);
        if (!_suppressSelectionSideEffects) { PersistCurrentProfiles(); _profiles.Save(); }
    }

    partial void OnMutedBChanged(bool value)
    {
        if (SelectedOutputB is not null) _engine.ApplyMute(SelectedOutputB.Id, value);
        if (!_suppressSelectionSideEffects) { PersistCurrentProfiles(); _profiles.Save(); }
    }

    partial void OnOffsetAChanged(double value)
    {
        _engine.ApplyOffsets((int)OffsetA, (int)OffsetB);
        OnPropertyChanged(nameof(OffsetALabel));
        OnPropertyChanged(nameof(OffsetBLabel));
        if (!_suppressSelectionSideEffects) { PersistCurrentProfiles(); _profiles.Save(); }
    }

    partial void OnOffsetBChanged(double value)
    {
        _engine.ApplyOffsets((int)OffsetA, (int)OffsetB);
        OnPropertyChanged(nameof(OffsetALabel));
        OnPropertyChanged(nameof(OffsetBLabel));
        if (!_suppressSelectionSideEffects) { PersistCurrentProfiles(); _profiles.Save(); }
    }

    private void ApplyProfilesForSelection()
    {
        if (SelectedOutputA is not null) LoadProfileForA(SelectedOutputA);
        if (SelectedOutputB is not null) LoadProfileForB(SelectedOutputB);
    }

    private void LoadProfileForA(AudioEndpointInfo? ep)
    {
        if (ep is null) return;
        var p = _profiles.GetOrCreate(ep.Id, ep.FriendlyName);
        _suppressSelectionSideEffects = true;
        try
        {
            VolumeA = Math.Round(p.Gain * 100.0);
            MutedA = p.Muted;
            OffsetA = p.SyncOffsetMs;
        }
        finally { _suppressSelectionSideEffects = false; }
    }

    private void LoadProfileForB(AudioEndpointInfo? ep)
    {
        if (ep is null) return;
        var p = _profiles.GetOrCreate(ep.Id, ep.FriendlyName);
        _suppressSelectionSideEffects = true;
        try
        {
            VolumeB = Math.Round(p.Gain * 100.0);
            MutedB = p.Muted;
            OffsetB = p.SyncOffsetMs;
        }
        finally { _suppressSelectionSideEffects = false; }
    }

    private void AutoSuggestOffset()
    {
        if (SelectedOutputA is null || SelectedOutputB is null) return;
        // Default suggestion: keep Bluetooth at 0 and delay wired endpoint behind it.
        _suppressSelectionSideEffects = true;
        try
        {
            if (SelectedOutputA.IsBluetooth && !SelectedOutputB.IsBluetooth && Math.Abs(OffsetB) < 1 && Math.Abs(OffsetA) < 1)
            {
                OffsetB = AudioEndpointSelectionRules.SuggestOffsetForWiredWhenOtherIsBluetooth(SelectedOutputB.Transport, SelectedOutputA.Transport, (int)OffsetB);
            }
            else if (SelectedOutputB.IsBluetooth && !SelectedOutputA.IsBluetooth && Math.Abs(OffsetA) < 1 && Math.Abs(OffsetB) < 1)
            {
                OffsetA = AudioEndpointSelectionRules.SuggestOffsetForWiredWhenOtherIsBluetooth(SelectedOutputA.Transport, SelectedOutputB.Transport, (int)OffsetA);
            }
        }
        finally { _suppressSelectionSideEffects = false; }
    }

    private void ValidateSelections()
    {
        OutputAWarning = string.Empty;
        OutputBWarning = string.Empty;
        CaptureWarning = "Capture uses WASAPI loopback of the selected render endpoint. Do not select the same endpoint as an output.";

        if (SelectedCaptureDevice is not null && SelectedOutputA is not null && !AudioEndpointSelectionRules.IsLoopbackSafe(SelectedCaptureDevice.Id, SelectedOutputA.Id))
            OutputAWarning = "Warning: Output A matches capture endpoint (loopback feedback risk). Choose a different output.";
        if (SelectedCaptureDevice is not null && SelectedOutputB is not null && !AudioEndpointSelectionRules.IsLoopbackSafe(SelectedCaptureDevice.Id, SelectedOutputB.Id))
            OutputBWarning = "Warning: Output B matches capture endpoint (loopback feedback risk). Choose a different output.";
        if (SelectedOutputA is not null && SelectedOutputB is not null && string.Equals(SelectedOutputA.Id, SelectedOutputB.Id, StringComparison.OrdinalIgnoreCase))
            OutputBWarning = "Warning: Output B is the same as Output A. Pick two different endpoints.";

        if (SelectedCaptureDevice is not null && (string.Equals(SelectedCaptureDevice.Id, SelectedOutputA?.Id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(SelectedCaptureDevice.Id, SelectedOutputB?.Id, StringComparison.OrdinalIgnoreCase)))
        {
            CaptureWarning = "Warning: selected capture endpoint is also selected as an output. This is blocked to prevent feedback.";
        }
    }

    private void PersistCurrentProfiles()
    {
        if (SelectedOutputA is not null)
        {
            _profiles.Upsert(new DeviceProfile
            {
                EndpointId = SelectedOutputA.Id,
                FriendlyName = SelectedOutputA.FriendlyName,
                Gain = (float)(VolumeA / 100.0),
                Muted = MutedA,
                SyncOffsetMs = (int)OffsetA,
                LastSelectedRole = "OutputA",
            });
        }
        if (SelectedOutputB is not null)
        {
            _profiles.Upsert(new DeviceProfile
            {
                EndpointId = SelectedOutputB.Id,
                FriendlyName = SelectedOutputB.FriendlyName,
                Gain = (float)(VolumeB / 100.0),
                Muted = MutedB,
                SyncOffsetMs = (int)OffsetB,
                LastSelectedRole = "OutputB",
            });
        }
    }

    private static string FormatOffsetLabel(double offsetMs, AudioEndpointInfo? device)
    {
        var name = device?.FriendlyName ?? "device";
        int ms = (int)offsetMs;
        if (ms == 0) return $"{name}: no manual offset (0 ms).";
        if (ms > 0) return $"{name}: delayed by {ms} ms (plays later).";
        return $"{name}: {-ms} ms earlier target (other endpoint will be delayed to align).";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _devices.DevicesChanged -= Devices_DevicesChanged;
        _telemetryTimer.Stop();
        _syncPulse.Dispose();
        _engine.Dispose();
        _devices.Dispose();
    }
}

public sealed class CodecOption
{
    public AudioCodec Value { get; }
    public string DisplayLabel { get; }

    public CodecOption(AudioCodec value)
    {
        Value = value;
        DisplayLabel = value.ToString();
    }
}
