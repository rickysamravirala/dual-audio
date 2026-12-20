using DualAudio.Windows.AudioEngine.Buffers;
using DualAudio.Windows.AudioEngine.Capture;
using DualAudio.Windows.AudioEngine.Diagnostics;
using DualAudio.Windows.AudioEngine.Render;
using DualAudio.Windows.Core;
using DualAudio.Windows.Interop;
using System.Runtime.InteropServices;

namespace DualAudio.Windows.AudioEngine.Pipeline;

public sealed class DualAudioEngineConfig
{
    public required EndpointRef CaptureEndpoint { get; init; } // loopback source (a render endpoint being tapped)
    public required EndpointRef RenderEndpointA { get; init; }
    public required EndpointRef RenderEndpointB { get; init; }

    public int TargetBufferMs { get; init; } = 120;
    public int MinBufferMs { get; init; } = 60;
    public int MaxBufferMs { get; init; } = 240;
    public int DeviceBufferMs { get; init; } = 20;
    public int InitialDelayMsA { get; init; } = 0;
    public int InitialDelayMsB { get; init; } = 0;
}

public sealed class DualAudioEngine : IDisposable
{
    private readonly DualAudioEngineConfig _config;
    private readonly AudioFormat _canonical = AudioFormat.Canonical48kStereo;
    private readonly EngineMetrics _metrics = new();
    private readonly object _gate = new();

    private WasapiLoopbackCapture? _capture;
    private WasapiRenderEndpoint? _renderA;
    private WasapiRenderEndpoint? _renderB;
    private LockFreeFloatRingBuffer? _queueA;
    private LockFreeFloatRingBuffer? _queueB;
    private Thread? _fanoutThread;
    private Thread? _telemetryThread;
    private volatile bool _stop;
    private bool _disposed;

    // Fan-out source queue receives canonical frames from capture; fan-out copies to per-endpoint queues.
    private LockFreeFloatRingBuffer? _captureQueue;
    // Pulse injection queue (UI/timer producer -> fanout consumer). SPSC.
    private LockFreeFloatRingBuffer? _pulseQueue;

    // Bridge sink (LAN bridge) - optional ring buffer fed by the fanout loop.
    private volatile LockFreeFloatRingBuffer? _bridgeSink;

    // Preallocated fan-out scratch (fanout thread only).
    private float[] _fanoutScratch = Array.Empty<float>();
    private float[] _pulseScratch = Array.Empty<float>();

    // Capture timestamp (written by capture callback context / fanout read context via atomic ops).
    private long _lastCaptureQpcTicks;
    private long _lastCaptureSampleIndex;

    public DualAudioEngine(DualAudioEngineConfig config)
    {
        _config = config;
        ValidateConfig(config);
    }

    public EngineMetrics Metrics => _metrics;
    public WasapiRenderEndpoint? RenderA => _renderA;
    public WasapiRenderEndpoint? RenderB => _renderB;

    public (long qpcTicks, long sampleIndex) LastCaptureTimestamp()
        => (Interlocked.Read(ref _lastCaptureQpcTicks), Interlocked.Read(ref _lastCaptureSampleIndex));

    /// <summary>
    /// Injects canonical 48kHz stereo float32 frames into the engine (lifecycle/test wiring).
    /// Used by Sync Test Pulse so injected clicks pass through per-endpoint delay/gain/resampling.
    /// No-op if engine is not running.
    /// </summary>
    public void InjectCanonicalFrames(ReadOnlySpan<float> interleavedStereo48k)
    {
        var q = _pulseQueue;
        if (q is null || _stop) return;
        // Best-effort write; drop oldest on overflow to keep pulse audible.
        int written = q.Write(interleavedStereo48k);
        if (written < interleavedStereo48k.Length)
        {
            q.Drop(interleavedStereo48k.Length - written);
            q.Write(interleavedStereo48k.Slice(written));
        }
    }

    /// <summary>
    /// Sets a bridge sink ring buffer. Canonical frames are copied to it in addition
    /// to the per-endpoint queues. Used by the LAN bridge (Windows -> Android receiver)
    /// without altering the core WASAPI/PI-drift DSP math.
    /// </summary>
    public void SetBridgeSink(LockFreeFloatRingBuffer? sink)
    {
        _bridgeSink = sink;
    }

    private static void ValidateConfig(DualAudioEngineConfig config)
    {
        if (string.Equals(config.CaptureEndpoint.Id.Value, config.RenderEndpointA.Id.Value, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Loopback guard: capture endpoint must not be the same as render endpoint A.");
        if (string.Equals(config.CaptureEndpoint.Id.Value, config.RenderEndpointB.Id.Value, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Loopback guard: capture endpoint must not be the same as render endpoint B.");
        if (config.MinBufferMs <= 0 || config.MinBufferMs >= config.TargetBufferMs || config.TargetBufferMs >= config.MaxBufferMs)
            throw new ArgumentException("Buffer bounds must satisfy 0 < min < target < max.");
    }

    public void Start()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_capture is not null) throw new InvalidOperationException("Engine already started.");
            _stop = false;

            int channels = _canonical.Channels;
            int queueFrames = AudioMath.MsToFrames(_config.MaxBufferMs * 4, _canonical.SampleRate);
            int queueSamples = queueFrames * channels;

            _captureQueue = new LockFreeFloatRingBuffer(queueSamples);
            _pulseQueue = new LockFreeFloatRingBuffer(AudioMath.MsToFrames(2000, _canonical.SampleRate) * channels);
            _queueA = new LockFreeFloatRingBuffer(queueSamples);
            _queueB = new LockFreeFloatRingBuffer(queueSamples);
            _fanoutScratch = new float[AudioMath.MsToFrames(20, _canonical.SampleRate) * channels * 4];
            _pulseScratch = new float[AudioMath.MsToFrames(20, _canonical.SampleRate) * channels * 4];

            _renderA = new WasapiRenderEndpoint(new RenderEndpointConfig
            {
                Endpoint = _config.RenderEndpointA,
                TargetLatencyMs = _config.TargetBufferMs,
                MinLatencyMs = _config.MinBufferMs,
                MaxLatencyMs = _config.MaxBufferMs,
                DeviceBufferMs = _config.DeviceBufferMs,
                InitialDelayMs = _config.InitialDelayMsA,
            }, _queueA, _metrics);

            _renderB = new WasapiRenderEndpoint(new RenderEndpointConfig
            {
                Endpoint = _config.RenderEndpointB,
                TargetLatencyMs = _config.TargetBufferMs,
                MinLatencyMs = _config.MinBufferMs,
                MaxLatencyMs = _config.MaxBufferMs,
                DeviceBufferMs = _config.DeviceBufferMs,
                InitialDelayMs = _config.InitialDelayMsB,
            }, _queueB, _metrics);

            var callbacks = new CaptureCallbacks
            {
                OnFramesCaptured = frames =>
                {
                    // RT-safe: atomics only.
                    Interlocked.Exchange(ref _lastCaptureQpcTicks, QpcClock.NowTicks());
                    Interlocked.Add(ref _lastCaptureSampleIndex, frames);
                },
                OnBufferOverflow = frames =>
                {
                    // Capture-side overflow metric (attributed to capture queue/source).
                    _metrics.IncrementOverruns("capture");
                },
                OnDiscontinuity = () =>
                {
                    _metrics.IncrementXruns("capture");
                }
            };

            _capture = new WasapiLoopbackCapture(_config.CaptureEndpoint, new[] { _config.RenderEndpointA, _config.RenderEndpointB }, _captureQueue, callbacks);

            // Resolve devices.
            IMMDevice captureDevice = WasapiDeviceActivator.GetDeviceById(_config.CaptureEndpoint.Id.Value);
            IMMDevice renderDeviceA = WasapiDeviceActivator.GetDeviceById(_config.RenderEndpointA.Id.Value);
            IMMDevice renderDeviceB = WasapiDeviceActivator.GetDeviceById(_config.RenderEndpointB.Id.Value);
            try
            {
                _capture.Initialize(captureDevice);
                _renderA.Initialize(renderDeviceA);
                _renderB.Initialize(renderDeviceB);
            }
            finally
            {
                // COM device objects can be released after activation/initialization.
                Marshal.ReleaseComObject(captureDevice);
                Marshal.ReleaseComObject(renderDeviceA);
                Marshal.ReleaseComObject(renderDeviceB);
            }

            // Start fan-out thread (copies canonical capture frames to per-endpoint queues).
            _fanoutThread = new Thread(FanoutLoop)
            {
                IsBackground = true,
                Name = "DualAudio.Fanout",
                Priority = ThreadPriority.AboveNormal,
            };
            _fanoutThread.Start();

            // Start telemetry sampler (off RT path) to emit ETW/counters periodically.
            _telemetryThread = new Thread(TelemetryLoop)
            {
                IsBackground = true,
                Name = "DualAudio.Telemetry",
                Priority = ThreadPriority.BelowNormal,
            };
            _telemetryThread.Start();

            _renderA.Start();
            _renderB.Start();
            _capture.Start();
        }
    }

    private void FanoutLoop()
    {
        using var mmcss = MmcssThreadRegistration.TryEnable("Pro Audio");
        var captureQueue = _captureQueue!;
        var pulseQueue = _pulseQueue!;
        var queueA = _queueA!;
        var queueB = _queueB!;
        var scratch = _fanoutScratch;
        var pulseScratch = _pulseScratch;
        var metricsA = _metrics.GetOrAdd(_config.RenderEndpointA.Id.Value);
        var metricsB = _metrics.GetOrAdd(_config.RenderEndpointB.Id.Value);

        while (!_stop)
        {
            bool didWork = false;

            int available = captureQueue.AvailableToRead;
            if (available > 0)
            {
                didWork = true;
                int toRead = Math.Min(available, scratch.Length);
                toRead -= toRead % _canonical.Channels;
                if (toRead > 0)
                {
                    int read = captureQueue.Read(scratch.AsSpan(0, toRead));
                    read -= read % _canonical.Channels;
                    if (read > 0)
                    {
                        var chunk = scratch.AsSpan(0, read);
                        // Write to endpoint A queue (independent). On overflow, drop oldest to keep newest.
                        int writtenA = queueA.Write(chunk);
                        if (writtenA < read)
                        {
                            queueA.Drop(read - writtenA);
                            queueA.Write(chunk.Slice(writtenA));
                            Interlocked.Increment(ref metricsA.Overruns);
                        }

                        // Write to endpoint B queue (independent).
                        int writtenB = queueB.Write(chunk);
                        if (writtenB < read)
                        {
                            queueB.Drop(read - writtenB);
                            queueB.Write(chunk.Slice(writtenB));
                            Interlocked.Increment(ref metricsB.Overruns);
                        }

                        // Also copy to the bridge sink (LAN bridge) if set.
                        var bridgeSink = _bridgeSink;
                        if (bridgeSink is not null)
                        {
                            int bridgeWritten = bridgeSink.Write(chunk);
                            if (bridgeWritten < read)
                            {
                                bridgeSink.Drop(read - bridgeWritten);
                                bridgeSink.Write(chunk.Slice(bridgeWritten));
                            }
                        }
                    }
                }
            }

            // Drain injected pulse frames (SPSC: UI/timer producer). Mix by writing into same per-endpoint queues.
            int pulseAvailable = pulseQueue.AvailableToRead;
            if (pulseAvailable > 0)
            {
                didWork = true;
                int toRead = Math.Min(pulseAvailable, pulseScratch.Length);
                toRead -= toRead % _canonical.Channels;
                if (toRead > 0)
                {
                    int read = pulseQueue.Read(pulseScratch.AsSpan(0, toRead));
                    read -= read % _canonical.Channels;
                    if (read > 0)
                    {
                        var chunk = pulseScratch.AsSpan(0, read);
                        int writtenA = queueA.Write(chunk);
                        if (writtenA < read) { queueA.Drop(read - writtenA); queueA.Write(chunk.Slice(writtenA)); Interlocked.Increment(ref metricsA.Overruns); }
                        int writtenB = queueB.Write(chunk);
                        if (writtenB < read) { queueB.Drop(read - writtenB); queueB.Write(chunk.Slice(writtenB)); Interlocked.Increment(ref metricsB.Overruns); }
                    }
                }
            }

            if (!didWork)
            {
                // Sleep briefly; capture is event-driven so this is low-rate.
                Thread.Sleep(1);
            }
        }
    }

    private void TelemetryLoop()
    {
        while (!_stop)
        {
            try
            {
                var snapshots = _metrics.Snapshot();
                foreach (var (endpointId, m) in snapshots)
                {
                    EngineEventSource.Log.Drift(
                        endpointId,
                        m.GetDriftPpm(),
                        m.GetRatio(),
                        m.GetQueueDepthMs(),
                        Interlocked.Read(ref m.QueueDepthFrames));

                    long xruns = Interlocked.Read(ref m.Xruns);
                    long underruns = Interlocked.Read(ref m.Underruns);
                    long overruns = Interlocked.Read(ref m.Overruns);
                    if (xruns > 0) EngineEventSource.Log.Xrun(endpointId, xruns);
                    if (underruns > 0) EngineEventSource.Log.Underrun(endpointId, underruns);
                    if (overruns > 0) EngineEventSource.Log.Overrun(endpointId, overruns);
                    if (Interlocked.Read(ref m.DeviceInvalidated) != 0) EngineEventSource.Log.DeviceInvalidated(endpointId);

                    EngineEventSource.Log.RenderStats(endpointId, m.GetRenderJitterMs(), m.GetQueueDepthMs());
                }
            }
            catch
            {
                // Telemetry must never crash the engine.
            }

            Thread.Sleep(500);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_capture is null) return;
            _stop = true;
            try { _capture.Stop(); } catch { }
            try { _renderA?.Stop(); } catch { }
            try { _renderB?.Stop(); } catch { }

            _fanoutThread?.Join(TimeSpan.FromSeconds(2));
            _telemetryThread?.Join(TimeSpan.FromSeconds(2));

            _capture.Dispose();
            _renderA?.Dispose();
            _renderB?.Dispose();

            _capture = null;
            _renderA = null;
            _renderB = null;
            _captureQueue = null;
            _queueA = null;
            _queueB = null;
            _fanoutThread = null;
            _telemetryThread = null;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DualAudioEngine));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}





