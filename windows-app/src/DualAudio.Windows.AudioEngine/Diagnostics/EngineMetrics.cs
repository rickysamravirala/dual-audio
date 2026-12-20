namespace DualAudio.Windows.AudioEngine.Diagnostics;

/// <summary>
/// Per-endpoint atomic counters for in-process telemetry polling (UI/diagnostics).
/// Updates use Interlocked/Volatile; no allocations. RT threads only write counters;
/// ETW emission is performed by a separate low-rate sampler thread to avoid RT allocations/logging.
/// </summary>
public sealed class EndpointMetrics
{
    public long Xruns;
    public long Underruns;
    public long Overruns;
    public long QueueDepthFrames;
    public long QueueDepthMsBits;
    public long DriftPpmBits;
    public long RatioBits;
    public long RenderJitterMsBits;
    public long DeviceInvalidated;

    public double GetDriftPpm() => BitConverter.Int64BitsToDouble(Interlocked.Read(ref DriftPpmBits));
    public void SetDriftPpm(double value) => Interlocked.Exchange(ref DriftPpmBits, BitConverter.DoubleToInt64Bits(value));

    public double GetRatio() => BitConverter.Int64BitsToDouble(Interlocked.Read(ref RatioBits));
    public void SetRatio(double value) => Interlocked.Exchange(ref RatioBits, BitConverter.DoubleToInt64Bits(value));

    public double GetQueueDepthMs() => BitConverter.Int64BitsToDouble(Interlocked.Read(ref QueueDepthMsBits));
    public void SetQueueDepthMs(double value) => Interlocked.Exchange(ref QueueDepthMsBits, BitConverter.DoubleToInt64Bits(value));

    public double GetRenderJitterMs() => BitConverter.Int64BitsToDouble(Interlocked.Read(ref RenderJitterMsBits));
    public void SetRenderJitterMs(double value) => Interlocked.Exchange(ref RenderJitterMsBits, BitConverter.DoubleToInt64Bits(value));
}

public sealed class EngineMetrics
{
    // Registration only (not RT path). RT path uses already-registered EndpointMetrics references.
    private readonly object _gate = new();
    private readonly Dictionary<string, EndpointMetrics> _endpoints = new(StringComparer.OrdinalIgnoreCase);

    public EndpointMetrics GetOrAdd(string endpointId)
    {
        lock (_gate)
        {
            if (!_endpoints.TryGetValue(endpointId, out var m))
            {
                m = new EndpointMetrics();
                _endpoints[endpointId] = m;
            }
            return m;
        }
    }

    public (string EndpointId, EndpointMetrics Metrics)[] Snapshot()
    {
        lock (_gate)
        {
            return _endpoints.Select(kv => (kv.Key, kv.Value)).ToArray();
        }
    }

    // RT-safe: counters only, no ETW, no allocations.
    public void IncrementXruns(string endpointId)
    {
        var m = GetOrAdd(endpointId);
        Interlocked.Increment(ref m.Xruns);
    }

    public void IncrementUnderruns(string endpointId)
    {
        var m = GetOrAdd(endpointId);
        Interlocked.Increment(ref m.Underruns);
    }

    public void IncrementOverruns(string endpointId)
    {
        var m = GetOrAdd(endpointId);
        Interlocked.Increment(ref m.Overruns);
    }

    public void MarkDeviceInvalidated(string endpointId)
    {
        var m = GetOrAdd(endpointId);
        Interlocked.Exchange(ref m.DeviceInvalidated, 1);
    }

    public void UpdateDrift(string endpointId, double ppm, double ratio, double fillMs, long queueFrames)
    {
        var m = GetOrAdd(endpointId);
        m.SetDriftPpm(ppm);
        m.SetRatio(ratio);
        m.SetQueueDepthMs(fillMs);
        Interlocked.Exchange(ref m.QueueDepthFrames, queueFrames);
    }

    public void RecordRender(string endpointId, double jitterMs, double queueDepthMs)
    {
        var m = GetOrAdd(endpointId);
        m.SetRenderJitterMs(jitterMs);
        m.SetQueueDepthMs(queueDepthMs);
    }
}
