using DualAudio.Windows.AudioEngine.Buffers;
using DualAudio.Windows.AudioEngine.Diagnostics;
using DualAudio.Windows.AudioEngine.Pipeline;
using DualAudio.Windows.Core;
using DualAudio.Windows.DeviceManager;

namespace DualAudio.Windows.App.Services;

public sealed class AudioEngineService : IDisposable
{
    private readonly object _gate = new();
    private DualAudioEngine? _engine;
    private string? _endpointAId;
    private string? _endpointBId;

    public bool IsRunning
    {
        get { lock (_gate) return _engine is not null; }
    }

    public void Start(AudioEndpointInfo capture, AudioEndpointInfo outputA, AudioEndpointInfo outputB, int offsetMsA, int offsetMsB, float gainA, float gainB, bool muteA, bool muteB)
    {
        lock (_gate)
        {
            if (_engine is not null) throw new InvalidOperationException("Engine is already running.");

            if (!AudioEndpointSelectionRules.IsLoopbackSafe(capture.Id, outputA.Id))
                throw new InvalidOperationException("Output A cannot be the same as the capture endpoint (loopback feedback risk).");
            if (!AudioEndpointSelectionRules.IsLoopbackSafe(capture.Id, outputB.Id))
                throw new InvalidOperationException("Output B cannot be the same as the capture endpoint (loopback feedback risk).");

            var (delayA, delayB) = AudioEndpointSelectionRules.ComputeDelayMilliseconds(offsetMsA, offsetMsB);

            var config = new DualAudioEngineConfig
            {
                CaptureEndpoint = new EndpointRef(new EndpointId(capture.Id), capture.FriendlyName, IsRender: true),
                RenderEndpointA = new EndpointRef(new EndpointId(outputA.Id), outputA.FriendlyName, IsRender: true),
                RenderEndpointB = new EndpointRef(new EndpointId(outputB.Id), outputB.FriendlyName, IsRender: true),
                InitialDelayMsA = delayA,
                InitialDelayMsB = delayB,
            };

            var engine = new DualAudioEngine(config);
            engine.Start();
            engine.RenderA!.Gain.Gain = Math.Clamp(gainA, 0f, 1f);
            engine.RenderA.Gain.Muted = muteA;
            engine.RenderB!.Gain.Gain = Math.Clamp(gainB, 0f, 1f);
            engine.RenderB.Gain.Muted = muteB;

            _engine = engine;
            _endpointAId = outputA.Id;
            _endpointBId = outputB.Id;
        }
    }

    public void Stop()
    {
        DualAudioEngine? engine;
        lock (_gate)
        {
            engine = _engine;
            _engine = null;
            _endpointAId = null;
            _endpointBId = null;
        }
        engine?.Dispose();
    }

    public void ApplyGain(string endpointId, float gain)
    {
        lock (_gate)
        {
            if (_engine is null) return;
            if (string.Equals(endpointId, _endpointAId, StringComparison.OrdinalIgnoreCase)) _engine.RenderA!.Gain.Gain = Math.Clamp(gain, 0f, 1f);
            else if (string.Equals(endpointId, _endpointBId, StringComparison.OrdinalIgnoreCase)) _engine.RenderB!.Gain.Gain = Math.Clamp(gain, 0f, 1f);
        }
    }

    public void ApplyMute(string endpointId, bool muted)
    {
        lock (_gate)
        {
            if (_engine is null) return;
            if (string.Equals(endpointId, _endpointAId, StringComparison.OrdinalIgnoreCase)) _engine.RenderA!.Gain.Muted = muted;
            else if (string.Equals(endpointId, _endpointBId, StringComparison.OrdinalIgnoreCase)) _engine.RenderB!.Gain.Muted = muted;
        }
    }

    public void ApplyOffsets(int offsetMsA, int offsetMsB)
    {
        lock (_gate)
        {
            if (_engine is null) return;
            var (delayA, delayB) = AudioEndpointSelectionRules.ComputeDelayMilliseconds(offsetMsA, offsetMsB);
            _engine.RenderA?.SetDelayMs(delayA);
            _engine.RenderB?.SetDelayMs(delayB);
        }
    }

    public void InjectSyncPulse(ReadOnlySpan<float> interleavedStereo48k)
    {
        lock (_gate)
        {
            _engine?.InjectCanonicalFrames(interleavedStereo48k);
        }
    }

    public void SetBridgeSink(LockFreeFloatRingBuffer? sink)
    {
        lock (_gate)
        {
            _engine?.SetBridgeSink(sink);
        }
    }

    public EngineMetricsSnapshot GetMetricsSnapshot()
    {
        lock (_gate)
        {
            if (_engine is null) return EngineMetricsSnapshot.Empty;
            var a = _engine.RenderA;
            var b = _engine.RenderB;
            var snapshot = _engine.Metrics.Snapshot();
            EndpointMetrics? ma = null;
            EndpointMetrics? mb = null;
            foreach (var (id, m) in snapshot)
            {
                if (string.Equals(id, _endpointAId, StringComparison.OrdinalIgnoreCase)) ma = m;
                else if (string.Equals(id, _endpointBId, StringComparison.OrdinalIgnoreCase)) mb = m;
            }
            return new EngineMetricsSnapshot(
                Endpoint: Read(ma, a?.RenderedFrames ?? 0),
                EndpointB: Read(mb, b?.RenderedFrames ?? 0));
        }
    }

    private static EndpointMetricsView Read(EndpointMetrics? m, long renderedFrames)
    {
        if (m is null) return EndpointMetricsView.Empty;
        return new EndpointMetricsView(
            QueueDepthMs: m.GetQueueDepthMs(),
            DriftPpm: m.GetDriftPpm(),
            Ratio: m.GetRatio(),
            Underruns: Interlocked.Read(ref m.Underruns),
            Overruns: Interlocked.Read(ref m.Overruns),
            DeviceInvalidated: Interlocked.Read(ref m.DeviceInvalidated),
            RenderedFrames: renderedFrames);
    }

    public void Dispose() => Stop();
}

public readonly record struct EndpointMetricsView(
    double QueueDepthMs,
    double DriftPpm,
    double Ratio,
    long Underruns,
    long Overruns,
    long DeviceInvalidated,
    long RenderedFrames)
{
    public static EndpointMetricsView Empty => default;
}

public readonly record struct EngineMetricsSnapshot(EndpointMetricsView Endpoint, EndpointMetricsView EndpointB)
{
    public static EngineMetricsSnapshot Empty => default;
}
