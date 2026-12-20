using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using DualAudio.Windows.AudioEngine.Buffers;
using DualAudio.Windows.AudioEngine.Clock;
using DualAudio.Windows.AudioEngine.Diagnostics;
using DualAudio.Windows.AudioEngine.Dsp;
using DualAudio.Windows.AudioEngine.Sync;
using DualAudio.Windows.Core;
using DualAudio.Windows.Interop;

namespace DualAudio.Windows.AudioEngine.Render;

public sealed class RenderEndpointConfig
{
    public required EndpointRef Endpoint { get; init; }
    public int TargetLatencyMs { get; init; } = 120;
    public int MinLatencyMs { get; init; } = 60;
    public int MaxLatencyMs { get; init; } = 240;
    public int DeviceBufferMs { get; init; } = 20;
    public int InitialDelayMs { get; init; } = 0;
    public float InitialGain { get; init; } = 1.0f;
    public bool StartMuted { get; init; } = false;
}

/// <summary>
/// Event-driven WASAPI shared-mode renderer for one endpoint.
/// Runs on its own thread, reads from its own per-endpoint queue, applies delay/gain/resampling,
/// and writes to the endpoint. No allocations/locks/logging on the hot path.
/// </summary>
public sealed class WasapiRenderEndpoint : IDisposable
{
    private readonly RenderEndpointConfig _config;
    private readonly LockFreeFloatRingBuffer _sourceQueue;
    private readonly AudioFormat _canonical = AudioFormat.Canonical48kStereo;
    private readonly DriftPiController _driftController;
    private readonly EndpointClockTracker _clockTracker;
    private readonly EndpointGain _gain;
    private DelayLine _delayLine; // swappable for lifecycle offset changes (RT reads volatile reference)
    private readonly IStreamingResampler _resampler;
    private readonly EngineMetrics _metrics;
    private readonly EndpointMetrics _endpointMetrics;

    private IMMDevice? _mmDevice;
    private IAudioClient? _audioClient;
    private IAudioRenderClient? _renderClient;
    private IAudioClock? _audioClock;
    private SafeWaitHandle? _eventHandle;
    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _disposed;

    // RT-only state
    private double _resamplePosition;
    private long _renderedFrames;
    private long _underruns;
    private long _overruns;
    private long _xruns;
    private int _consecutiveUnderruns;
    private bool _needsResync = true;
    private double _lastRatio = 1.0;

    // Preallocated scratch (RT thread only)
    private float[] _readScratch = Array.Empty<float>();

    public WasapiRenderEndpoint(
        RenderEndpointConfig config,
        LockFreeFloatRingBuffer sourceQueue,
        EngineMetrics metrics,
        IStreamingResampler? resampler = null)
    {
        _config = config;
        _sourceQueue = sourceQueue;
        _metrics = metrics;
        _endpointMetrics = metrics.GetOrAdd(config.Endpoint.Id.Value);
        _driftController = new DriftPiController(new DriftControllerConfig
        {
            TargetFillMs = config.TargetLatencyMs,
            MinFillMs = config.MinLatencyMs,
            MaxFillMs = config.MaxLatencyMs,
        });
        _clockTracker = new EndpointClockTracker(_canonical.SampleRate);
        _gain = new EndpointGain(config.InitialGain, config.StartMuted);
        _delayLine = new DelayLine(AudioMath.MsToFrames(config.InitialDelayMs, _canonical.SampleRate) * _canonical.Channels);
        _resampler = resampler ?? new LinearResampler(_canonical.Channels);
    }

    public EndpointRef Endpoint => _config.Endpoint;
    public EndpointGain Gain => _gain;
    public void SetDelayMs(int delayMs)
    {
        delayMs = Math.Clamp(delayMs, 0, 5000);
        var newLine = new DelayLine(AudioMath.MsToFrames(delayMs, _canonical.SampleRate) * _canonical.Channels);
        Volatile.Write(ref _delayLine, newLine);
    }
    public long RenderedFrames => Interlocked.Read(ref _renderedFrames);
    public long Underruns => Interlocked.Read(ref _underruns);
    public long Overruns => Interlocked.Read(ref _overruns);
    public long Xruns => Interlocked.Read(ref _xruns);
    public double LastRatio => Volatile.Read(ref _lastRatio);

    public void Initialize(IMMDevice mmDevice)
    {
        _mmDevice = mmDevice ?? throw new ArgumentNullException(nameof(mmDevice));
        var iid = WasapiGuids.IID_IAudioClient;
        HResult.ThrowOnFailure(mmDevice.Activate(ref iid, ComClsctx.ALL, IntPtr.Zero, out object? clientObj), "IMMDevice.Activate(IAudioClient/render)");
        _audioClient = (IAudioClient?)clientObj ?? throw new InvalidOperationException("IAudioClient activation returned null.");

        IntPtr mixPtr = IntPtr.Zero;
        try
        {
            // Prefer canonical format; allow shared-mode SRC/AUTOCONVERT when needed.
            var fmt = WAVEFORMATEXTENSIBLE.IeeeFloat32Stereo(_canonical.SampleRate);
            mixPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WAVEFORMATEXTENSIBLE>());
            Marshal.StructureToPtr(fmt, mixPtr, false);

            long duration = _config.DeviceBufferMs * 10_000L;
            var flags = AudioClientStreamFlags.AUDCLNT_STREAMFLAGS_EVENTCALLBACK
                        | AudioClientStreamFlags.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                        | AudioClientStreamFlags.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;

            int hr = _audioClient.Initialize(AudioClientShareMode.Shared, flags, duration, 0, mixPtr, Guid.Empty);
            if (hr < 0)
            {
                // Fallback: try device mix format directly.
                HResult.ThrowOnFailure(_audioClient.GetMixFormat(out IntPtr deviceMix), "IAudioClient.GetMixFormat(render)");
                try
                {
                    HResult.ThrowOnFailure(_audioClient.Initialize(AudioClientShareMode.Shared, flags, duration, 0, deviceMix, Guid.Empty),
                        "IAudioClient.Initialize(render fallback)");
                }
                finally
                {
                    Marshal.FreeCoTaskMem(deviceMix);
                }
            }

            _eventHandle = NativeMethods.CreateEventW(IntPtr.Zero, false, false, null);
            if (_eventHandle.IsInvalid) throw new InvalidOperationException("Failed to create render event handle.");
            HResult.ThrowOnFailure(_audioClient.SetEventHandle(_eventHandle.DangerousGetHandle()), "IAudioClient.SetEventHandle(render)");

            _renderClient = AudioClientHelpers.GetService<IAudioRenderClient>(_audioClient);
            _audioClock = AudioClientHelpers.GetService<IAudioClock>(_audioClient);

            HResult.ThrowOnFailure(_audioClient.GetBufferSize(out uint bufferFrames), "IAudioClient.GetBufferSize(render)");
            int maxFrames = (int)bufferFrames;
            // Scratch: enough for device buffer + resampler lookahead margin.
            int maxSamples = (maxFrames + 128) * _canonical.Channels;
            _readScratch = new float[maxSamples * 4];
        }
        finally
        {
            if (mixPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixPtr);
        }
    }

    public void Start()
    {
        if (_audioClient is null || _renderClient is null || _eventHandle is null)
            throw new InvalidOperationException("Render endpoint not initialized.");
        _stop = false;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = $"DualAudio.Render.{SanitizeName(_config.Endpoint.Name)}",
        };
        try { _thread.Priority = ThreadPriority.AboveNormal; } catch { }
        _thread.Start();
        HResult.ThrowOnFailure(_audioClient.Start(), "IAudioClient.Start(render)");
    }

    public void Stop()
    {
        _stop = true;
        try { if (_eventHandle is not null && !_eventHandle.IsInvalid) NativeMethods.SetEvent(_eventHandle); } catch { }
        if (_thread is not null && Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }
        try { _audioClient?.Stop(); } catch { }
    }

    private void ThreadMain()
    {
        using var mmcss = MmcssThreadRegistration.TryEnable("Pro Audio");
        mmcss?.SetPriority(AvrtPriority.Critical);

        var handle = _eventHandle!;
        var client = _audioClient!;
        var renderClient = _renderClient!;
        var clock = _audioClock!;
        var source = _sourceQueue;
        var metrics = _endpointMetrics;
        int channels = _canonical.Channels;
        int sampleRate = _canonical.SampleRate;
        long lastStatsQpc = QpcClock.NowTicks();
        double ratio = 1.0;
        Volatile.Write(ref _lastRatio, 1.0);

        while (!_stop)
        {
            uint wait = NativeMethods.WaitForSingleObject(handle, 200);
            if (_stop) break;
            if (wait != NativeMethods.WAIT_OBJECT_0)
            {
                continue;
            }

            int hrPadding = client.GetCurrentPadding(out uint paddingFrames);
            if (hrPadding < 0)
            {
                if (HResult.IsDeviceInvalidated(hrPadding))
                {
                    Interlocked.Exchange(ref metrics.DeviceInvalidated, 1);
                    _stop = true;
                }
                else
                {
                    Interlocked.Increment(ref _xruns);
                    Interlocked.Increment(ref metrics.Xruns);
                }
                continue;
            }

            hrPadding = client.GetBufferSize(out uint bufferFrames);
            if (hrPadding < 0)
            {
                Interlocked.Increment(ref _xruns);
                Interlocked.Increment(ref metrics.Xruns);
                continue;
            }

            uint availableFrames = bufferFrames - paddingFrames;
            if (availableFrames == 0) continue;

            // Periodic drift/controller update (~50ms).
            long nowQpc = QpcClock.NowTicks();
            double dtSeconds = QpcClock.TicksToSeconds(nowQpc - lastStatsQpc);
            if (dtSeconds >= 0.05)
            {
                lastStatsQpc = nowQpc;
                var sample = _clockTracker.Read(clock);
                double ppm = _clockTracker.Update(sample);
                int queuedSamples = source.AvailableToRead;
                double fillMs = AudioMath.FramesToMs(AudioMath.SamplesToFrames(queuedSamples, channels), sampleRate);
                ratio = _driftController.Update(fillMs, dtSeconds);
                Volatile.Write(ref _lastRatio, ratio);
                metrics.SetDriftPpm(ppm);
                metrics.SetRatio(ratio);
                metrics.SetQueueDepthMs(fillMs);
                Interlocked.Exchange(ref metrics.QueueDepthFrames, AudioMath.SamplesToFrames(queuedSamples, channels));
            }

            RenderAvailableFrames(renderClient, source, availableFrames, ratio, channels);
        }
    }

    private void RenderAvailableFrames(
        IAudioRenderClient renderClient,
        LockFreeFloatRingBuffer source,
        uint framesRequested,
        double ratio,
        int channels)
    {
        int hr = renderClient.GetBuffer(framesRequested, out IntPtr dataPtr);
        if (hr < 0)
        {
            Interlocked.Increment(ref _xruns);
            Interlocked.Increment(ref _endpointMetrics.Xruns);
            if (HResult.IsDeviceInvalidated(hr))
            {
                _stop = true;
                Interlocked.Exchange(ref _endpointMetrics.DeviceInvalidated, 1);
            }
            return;
        }

        int frames = (int)framesRequested;
        int samplesNeeded = frames * channels;
        Span<float> dest;
        unsafe { dest = new Span<float>((void*)dataPtr, samplesNeeded); }

        // Source frames needed to produce `frames` output frames at `ratio`.
        int sourceFramesNeeded = (int)Math.Ceiling(frames * ratio) + 4;
        int sourceSamplesNeeded = sourceFramesNeeded * channels;
        if (sourceSamplesNeeded > _readScratch.Length)
        {
            sourceSamplesNeeded = _readScratch.Length;
            sourceFramesNeeded = sourceSamplesNeeded / channels;
        }

        int availableSamples = source.AvailableToRead;
        int availableFrames = availableSamples / channels;

        if (_needsResync)
        {
            // Soft resync: wait until buffer reaches half target, then center to target.
            double fillMs = AudioMath.FramesToMs(availableFrames, _canonical.SampleRate);
            if (fillMs < _driftController.TargetFillMs / 2.0)
            {
                dest.Clear();
                renderClient.ReleaseBuffer(framesRequested, 0);
                return;
            }

            int targetFrames = AudioMath.MsToFrames(_driftController.TargetFillMs, _canonical.SampleRate);
            if (availableFrames > targetFrames + AudioMath.MsToFrames(20, _canonical.SampleRate))
            {
                source.Drop((availableFrames - targetFrames) * channels);
            }
            _resamplePosition = 0;
            _resampler.Reset();
            _driftController.Reset(1.0);
            _needsResync = false;
            // Re-read availability after drop.
            availableSamples = source.AvailableToRead;
            availableFrames = availableSamples / channels;
        }

        // Underrun: not enough source frames.
        if (availableFrames < sourceFramesNeeded)
        {
            Interlocked.Increment(ref _underruns);
            Interlocked.Increment(ref _endpointMetrics.Underruns);
            _consecutiveUnderruns++;

            int framesToRead = availableFrames;
            int readSamples = framesToRead * channels;
            if (readSamples > 0)
            {
                source.Read(_readScratch.AsSpan(0, readSamples));
            }

            int copySamples = Math.Min(readSamples, samplesNeeded);
            if (copySamples > 0)
            {
                _readScratch.AsSpan(0, copySamples).CopyTo(dest.Slice(0, copySamples));
            }
            if (copySamples < samplesNeeded)
            {
                dest.Slice(copySamples).Clear();
            }

            // Short fade-out at discontinuity edge.
            if (copySamples > 0)
            {
                int fadeFrames = Math.Min(copySamples / channels, AudioMath.MsToFrames(10, _canonical.SampleRate));
                if (fadeFrames > 1)
                {
                    int fadeStart = ((copySamples / channels) - fadeFrames) * channels;
                    AudioMath.ApplyFadeOut(dest.Slice(fadeStart, fadeFrames * channels), channels);
                }
            }

            Volatile.Read(ref _delayLine).ProcessInPlace(dest);
            _gain.Apply(dest);
            renderClient.ReleaseBuffer(framesRequested, 0);
            Interlocked.Add(ref _renderedFrames, frames);

            if (_consecutiveUnderruns > 3)
            {
                _needsResync = true;
                _consecutiveUnderruns = 0;
                _resamplePosition = 0;
            }
            return;
        }

        _consecutiveUnderruns = 0;

        // Peek source samples (do not consume yet).
        int peekSamples = sourceFramesNeeded * channels;
        int actualPeek = source.Peek(_readScratch.AsSpan(0, peekSamples));
        int actualFramesPeeked = actualPeek / channels;

        _resampler.Process(
            _readScratch.AsSpan(0, actualFramesPeeked * channels),
            dest,
            ratio,
            ref _resamplePosition,
            out int consumedFrames,
            out int producedFrames);

        // Drop only consumed frames.
        if (consumedFrames > 0)
        {
            source.Drop(consumedFrames * channels);
        }

        // Zero-fill remainder (should be rare).
        int producedSamples = producedFrames * channels;
        if (producedSamples < samplesNeeded)
        {
            dest.Slice(producedSamples).Clear();
        }

        _delayLine.ProcessInPlace(dest);
        _gain.Apply(dest);

        hr = renderClient.ReleaseBuffer(framesRequested, 0);
        if (hr < 0)
        {
            Interlocked.Increment(ref _xruns);
            Interlocked.Increment(ref _endpointMetrics.Xruns);
            if (HResult.IsDeviceInvalidated(hr))
            {
                _stop = true;
                Interlocked.Exchange(ref _endpointMetrics.DeviceInvalidated, 1);
            }
            return;
        }

        Interlocked.Add(ref _renderedFrames, frames);
    }

    private static string SanitizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "endpoint";
        Span<char> buffer = stackalloc char[Math.Min(name.Length, 32)];
        int j = 0;
        for (int i = 0; i < name.Length && j < buffer.Length; i++)
        {
            char c = name[i];
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
                buffer[j++] = c;
        }
        return j == 0 ? "endpoint" : new string(buffer.Slice(0, j));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        if (_renderClient is not null) Marshal.ReleaseComObject(_renderClient);
        if (_audioClock is not null) Marshal.ReleaseComObject(_audioClock);
        if (_audioClient is not null) Marshal.ReleaseComObject(_audioClient);
        _eventHandle?.Dispose();
        _renderClient = null;
        _audioClock = null;
        _audioClient = null;
        _eventHandle = null;
    }
}


