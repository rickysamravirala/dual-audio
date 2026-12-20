using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using DualAudio.Windows.AudioEngine.Buffers;
using DualAudio.Windows.AudioEngine.Dsp;
using DualAudio.Windows.AudioEngine.Sync;
using DualAudio.Windows.Core;
using DualAudio.Windows.Interop;

namespace DualAudio.Windows.AudioEngine.Capture;

public sealed class CaptureFormat
{
    public CaptureFormat(int sampleRate, int channels, bool isFloat32)
    {
        SampleRate = sampleRate;
        Channels = channels;
        IsFloat32 = isFloat32;
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public bool IsFloat32 { get; }
}

public sealed class CaptureCallbacks
{
    // Delegates are set at startup; invoked on capture thread. Must not allocate/log.
    public Action<int>? OnFramesCaptured; // frames written to canonical buffer
    public Action? OnDiscontinuity;
    public Action<int>? OnBufferOverflow; // frames dropped
}

/// <summary>
/// Event-driven shared-mode WASAPI loopback capture.
/// Captures system mix, converts to canonical 48kHz stereo float32, timestamps with QPC + sample index,
/// and writes into a lock-free ring buffer.
/// </summary>
public sealed class WasapiLoopbackCapture : IDisposable
{
    private readonly EndpointRef _captureEndpoint;
    private readonly EndpointRef[] _renderEndpoints;
    private readonly LockFreeFloatRingBuffer _outputBuffer;
    private readonly CaptureCallbacks _callbacks;
    private readonly AudioFormat _canonical = AudioFormat.Canonical48kStereo;

    private IMMDevice? _mmDevice;
    private IAudioClient? _audioClient;
    private IAudioCaptureClient? _captureClient;
    private SafeWaitHandle? _eventHandle;
    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _disposed;

    private CaptureFormat? _deviceFormat;
    private WAVEFORMATEX _deviceWaveFormat;

    // Preallocated conversion scratch (sized at init). Only touched by capture thread.
    private float[] _convertScratch = Array.Empty<float>();
    private float[] _channelScratch = Array.Empty<float>();
    private float[] _rateInputScratch = Array.Empty<float>(); // carryover + current packet
    private float[] _rateOutputScratch = Array.Empty<float>();
    private int _rateCarryoverFrames;
    private LinearResampler? _rateResampler;
    private double _resamplePosition;

    private long _captureSampleIndex; // canonical frames produced

    public WasapiLoopbackCapture(
        EndpointRef captureEndpoint,
        IEnumerable<EndpointRef> renderEndpoints,
        LockFreeFloatRingBuffer outputBuffer,
        CaptureCallbacks callbacks)
    {
        _captureEndpoint = captureEndpoint;
        _renderEndpoints = renderEndpoints.ToArray();
        _outputBuffer = outputBuffer;
        _callbacks = callbacks;

        ValidateLoopbackSafety();
    }

    public long CaptureSampleIndex => Volatile.Read(ref _captureSampleIndex);
    public CaptureFormat? DeviceFormat => _deviceFormat;

    private void ValidateLoopbackSafety()
    {
        // Guard: a selected render endpoint cannot feed back into itself.
        // For loopback capture, the capture endpoint is the render endpoint being tapped.
        // If that same endpoint is also selected as an output, reject.
        foreach (var render in _renderEndpoints)
        {
            if (string.Equals(render.Id.Value, _captureEndpoint.Id.Value, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Loopback guard: capture endpoint '{_captureEndpoint.Name}' ({_captureEndpoint.Id}) " +
                    "is also selected as a render endpoint. This would create feedback.");
            }
        }
    }

    public void Initialize(IMMDevice mmDevice)
    {
        _mmDevice = mmDevice ?? throw new ArgumentNullException(nameof(mmDevice));

        var iid = WasapiGuids.IID_IAudioClient;
        HResult.ThrowOnFailure(mmDevice.Activate(ref iid, ComClsctx.ALL, IntPtr.Zero, out object? clientObj), "IMMDevice.Activate(IAudioClient)");
        _audioClient = (IAudioClient?)clientObj ?? throw new InvalidOperationException("IAudioClient activation returned null.");

        HResult.ThrowOnFailure(_audioClient.GetMixFormat(out IntPtr mixPtr), "IAudioClient.GetMixFormat");
        try
        {
            _deviceWaveFormat = Marshal.PtrToStructure<WAVEFORMATEX>(mixPtr);
            bool isFloat = _deviceWaveFormat.wFormatTag == 3 ||
                           (_deviceWaveFormat.wFormatTag == 0xFFFE && _deviceWaveFormat.wBitsPerSample == 32);
            // For extensible, read SubFormat; for simplicity treat 32-bit as float in shared mix format.
            _deviceFormat = new CaptureFormat((int)_deviceWaveFormat.nSamplesPerSec, _deviceWaveFormat.nChannels, isFloat);

            // 20ms buffer, event-driven, shared-mode loopback.
            const int bufferMs = 20;
            long duration = bufferMs * 10_000; // 100ns units
            var flags = AudioClientStreamFlags.AUDCLNT_STREAMFLAGS_LOOPBACK | AudioClientStreamFlags.AUDCLNT_STREAMFLAGS_EVENTCALLBACK;

            int hr = _audioClient.Initialize(AudioClientShareMode.Shared, flags, duration, 0, mixPtr, Guid.Empty);
            HResult.ThrowOnFailure(hr, "IAudioClient.Initialize(loopback,event)");

            _eventHandle = NativeMethods.CreateEventW(IntPtr.Zero, false, false, null);
            if (_eventHandle.IsInvalid)
                throw new InvalidOperationException("Failed to create capture event handle.");

            HResult.ThrowOnFailure(_audioClient.SetEventHandle(_eventHandle.DangerousGetHandle()), "IAudioClient.SetEventHandle");

            _captureClient = AudioClientHelpers.GetService<IAudioCaptureClient>(_audioClient);

            HResult.ThrowOnFailure(_audioClient.GetBufferSize(out uint bufferFrames), "IAudioClient.GetBufferSize");
            int maxFrames = (int)bufferFrames;

            // Scratch buffers sized for max device frames.
            int maxDeviceSamples = maxFrames * _deviceFormat.Channels;
            _convertScratch = new float[maxDeviceSamples];
            _channelScratch = new float[maxFrames * _canonical.Channels];
            // Resample output can be larger/smaller depending on rate; allocate generous margin.
            int maxCanonicalFrames = (int)Math.Ceiling(maxFrames * ((double)_canonical.SampleRate / Math.Max(1, _deviceFormat.SampleRate))) + 32;
            _rateOutputScratch = new float[maxCanonicalFrames * _canonical.Channels];
            // Carryover buffer for rate conversion (previous leftover + one packet).
            _rateInputScratch = new float[(maxFrames + 64) * _canonical.Channels];
            _rateCarryoverFrames = 0;
            _rateResampler = new LinearResampler(_canonical.Channels);
            _resamplePosition = 0;
        }
        finally
        {
            if (mixPtr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(mixPtr);
        }
    }

    public void Start()
    {
        if (_audioClient is null || _captureClient is null || _eventHandle is null)
            throw new InvalidOperationException("Capture not initialized.");
        _stop = false;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "DualAudio.Capture",
        };
        // Use above-normal priority; MMCSS will be applied on the thread itself.
        try { _thread.Priority = ThreadPriority.AboveNormal; } catch { /* best effort */ }
        _thread.Start();
        HResult.ThrowOnFailure(_audioClient.Start(), "IAudioClient.Start(capture)");
    }

    public void Stop()
    {
        _stop = true;
        try { if (_eventHandle is not null && !_eventHandle.IsInvalid) NativeMethods.SetEvent(_eventHandle); } catch { /* wake thread */ }
        if (_thread is not null && Thread.CurrentThread != _thread)
        {
            _thread.Join(TimeSpan.FromSeconds(2));
        }
        try { _audioClient?.Stop(); } catch { /* device may be gone */ }
    }

    private void ThreadMain()
    {
        using var mmcss = MmcssThreadRegistration.TryEnable("Pro Audio");
        mmcss?.SetPriority(AvrtPriority.Critical);

        // Pre-cached locals for hot path.
        var handle = _eventHandle!;
        var captureClient = _captureClient!;
        var output = _outputBuffer;
        var format = _deviceFormat!;
        int channels = format.Channels;
        bool isFloat = format.IsFloat32;
        int deviceRate = format.SampleRate;
        int canonicalRate = _canonical.SampleRate;
        int canonicalChannels = _canonical.Channels;
        bool needsRateConvert = deviceRate != canonicalRate;
        bool needsChannelConvert = channels != canonicalChannels;
        float[] convertScratch = _convertScratch;
        float[] channelScratch = _channelScratch;
        float[] rateInputScratch = _rateInputScratch;
        float[] rateOutputScratch = _rateOutputScratch;
        LinearResampler? rateResampler = _rateResampler;
        double ratio = (double)deviceRate / canonicalRate; // input frames per output frame

        while (!_stop)
        {
            uint wait = NativeMethods.WaitForSingleObject(handle, 200);
            if (_stop) break;
            if (wait != NativeMethods.WAIT_OBJECT_0)
            {
                // Timeout: loop to check stop flag / device health.
                continue;
            }

            DrainPackets(captureClient, output, convertScratch, channelScratch, rateInputScratch, rateOutputScratch, rateResampler,
                channels, isFloat, needsRateConvert, needsChannelConvert, ratio, deviceRate, canonicalRate, canonicalChannels);
        }
    }

    private void DrainPackets(
        IAudioCaptureClient captureClient,
        LockFreeFloatRingBuffer output,
        float[] convertScratch,
        float[] channelScratch,
        float[] rateInputScratch,
        float[] rateOutputScratch,
        LinearResampler? rateResampler,
        int deviceChannels,
        bool deviceIsFloat,
        bool needsRateConvert,
        bool needsChannelConvert,
        double ratio,
        int deviceRate,
        int canonicalRate,
        int canonicalChannels)
    {
        while (!_stop)
        {
            int hr = captureClient.GetNextPacketSize(out uint packetFrames);
            if (hr < 0)
            {
                if (HResult.IsDeviceInvalidated(hr))
                {
                    _callbacks.OnDiscontinuity?.Invoke();
                    _stop = true;
                }
                return;
            }
            if (packetFrames == 0) return;

            hr = captureClient.GetBuffer(out IntPtr dataPtr, out uint framesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            if (hr < 0)
            {
                if (HResult.IsDeviceInvalidated(hr))
                {
                    _callbacks.OnDiscontinuity?.Invoke();
                    _stop = true;
                }
                return;
            }

            try
            {
                int frameCount = (int)framesToRead;
                int sampleCount = frameCount * deviceChannels;
                if (sampleCount > convertScratch.Length)
                {
                    // Should not happen (we sized to buffer max). Drop packet.
                    continue;
                }

                // Convert source to float32 interleaved.
                ReadSamplesToFloat(dataPtr, convertScratch.AsSpan(0, sampleCount), frameCount, deviceChannels, deviceIsFloat, flags);

                // Channel normalization to stereo.
                ReadOnlySpan<float> stereo;
                int stereoFrameCount = frameCount;
                if (needsChannelConvert)
                {
                    ConvertChannels(convertScratch.AsSpan(0, sampleCount), channelScratch.AsSpan(0, frameCount * canonicalChannels), frameCount, deviceChannels, canonicalChannels);
                    stereo = channelScratch.AsSpan(0, frameCount * canonicalChannels);
                }
                else
                {
                    stereo = convertScratch.AsSpan(0, sampleCount);
                }

                // Sample-rate normalization to 48k.
                if (needsRateConvert && rateResampler is not null)
                {
                    int carryFrames = _rateCarryoverFrames;
                    int totalFrames = carryFrames + stereoFrameCount;
                    int totalSamples = totalFrames * canonicalChannels;
                    if (totalSamples > rateInputScratch.Length)
                    {
                        // Defensive: drop carryover if packet is unexpectedly large.
                        carryFrames = 0;
                        _rateCarryoverFrames = 0;
                        _resamplePosition = 0;
                        totalFrames = stereoFrameCount;
                        totalSamples = totalFrames * canonicalChannels;
                    }

                    // Append current packet after carryover.
                    stereo.CopyTo(rateInputScratch.AsSpan(carryFrames * canonicalChannels));

                    // Resample from carryover+packet into output scratch.
                    rateResampler.Process(
                        rateInputScratch.AsSpan(0, totalSamples),
                        rateOutputScratch.AsSpan(0, rateOutputScratch.Length),
                        ratio,
                        ref _resamplePosition,
                        out int consumedFrames,
                        out int producedFrames);

                    if (producedFrames > 0)
                    {
                        WriteCanonicalFrames(output, rateOutputScratch.AsSpan(0, producedFrames * canonicalChannels), producedFrames);
                    }

                    // Keep unconsumed tail as carryover for next packet.
                    int remainingFrames = totalFrames - consumedFrames;
                    if (remainingFrames < 0) remainingFrames = 0;
                    // Bound carryover to avoid growth (should be tiny, <= a few frames).
                    int maxCarry = (rateInputScratch.Length / canonicalChannels) - stereoFrameCount;
                    if (maxCarry < 8) maxCarry = 8;
                    if (remainingFrames > maxCarry)
                    {
                        // Drop excess old frames (rare defensive path).
                        int drop = remainingFrames - maxCarry;
                        consumedFrames += drop;
                        remainingFrames = maxCarry;
                        _resamplePosition -= drop;
                        if (_resamplePosition < -1) _resamplePosition = -1;
                    }

                    if (remainingFrames > 0)
                    {
                        int srcOffset = consumedFrames * canonicalChannels;
                        int copySamples = remainingFrames * canonicalChannels;
                        rateInputScratch.AsSpan(srcOffset, copySamples).CopyTo(rateInputScratch.AsSpan(0, copySamples));
                    }
                    _rateCarryoverFrames = remainingFrames;
                }
                else
                {
                    // Same rate. stereo may be in channelScratch (if channel-converted) or convertScratch.
                    WriteCanonicalFrames(output, stereo, stereoFrameCount);
                }
            }
            finally
            {
                captureClient.ReleaseBuffer(framesToRead);
            }
        }
    }

    private void WriteCanonicalFrames(LockFreeFloatRingBuffer output, ReadOnlySpan<float> samples, int frames)
    {
        if (frames <= 0) return;
        int toWrite = frames * _canonical.Channels;
        int written = output.Write(samples.Slice(0, toWrite));
        if (written < toWrite)
        {
            // Overflow: drop oldest to make room, then write remainder (keeps newest audio).
            int droppedSamples = toWrite - written;
            output.Drop(droppedSamples);
            output.Write(samples.Slice(written, droppedSamples));
            _callbacks.OnBufferOverflow?.Invoke(droppedSamples / _canonical.Channels);
        }
        Volatile.Write(ref _captureSampleIndex, Volatile.Read(ref _captureSampleIndex) + frames);
        _callbacks.OnFramesCaptured?.Invoke(frames);
    }

    private static unsafe void ReadSamplesToFloat(IntPtr dataPtr, Span<float> dest, int frames, int channels, bool isFloat, uint flags)
    {
        int samples = frames * channels;
        const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0)
        {
            dest.Slice(0, samples).Clear();
            return;
        }

        if (isFloat)
        {
            new ReadOnlySpan<float>((void*)dataPtr, samples).CopyTo(dest);
            return;
        }

        // Assume 16-bit PCM.
        var src = new ReadOnlySpan<short>((void*)dataPtr, samples);
        for (int i = 0; i < samples; i++)
        {
            dest[i] = src[i] / 32768f;
        }
    }

    private static void ConvertChannels(ReadOnlySpan<float> src, Span<float> dst, int frames, int srcChannels, int dstChannels)
    {
        if (srcChannels == dstChannels)
        {
            src.Slice(0, frames * srcChannels).CopyTo(dst);
            return;
        }
        for (int f = 0; f < frames; f++)
        {
            int srcOff = f * srcChannels;
            int dstOff = f * dstChannels;
            if (dstChannels == 2 && srcChannels == 1)
            {
                float v = src[srcOff];
                dst[dstOff] = v;
                dst[dstOff + 1] = v;
            }
            else if (dstChannels == 2 && srcChannels >= 2)
            {
                dst[dstOff] = src[srcOff];
                dst[dstOff + 1] = src[srcOff + 1];
            }
            else if (dstChannels == 1 && srcChannels >= 1)
            {
                float sum = 0;
                for (int c = 0; c < srcChannels; c++) sum += src[srcOff + c];
                dst[dstOff] = sum / srcChannels;
            }
            else
            {
                // Generic: copy min channels, zero rest.
                int copy = Math.Min(srcChannels, dstChannels);
                for (int c = 0; c < copy; c++) dst[dstOff + c] = src[srcOff + c];
                for (int c = copy; c < dstChannels; c++) dst[dstOff + c] = 0;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        if (_captureClient is not null) Marshal.ReleaseComObject(_captureClient);
        if (_audioClient is not null) Marshal.ReleaseComObject(_audioClient);
        _eventHandle?.Dispose();
        _captureClient = null;
        _audioClient = null;
        _eventHandle = null;
    }
}
