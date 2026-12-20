using System.Net;
using System.Net.Sockets;
using DualAudio.Protocol.V1;
using DualAudio.Windows.AudioEngine.Buffers;

namespace DualAudio.Windows.Streaming;

/// <summary>Configuration for the LAN bridge session.</summary>
public sealed class LanBridgeConfig
{
    public required string ControlHost;
    public int ControlPort;
    public required string DataHost;
    public int DataPort;
    public AudioCodec Codec { get; set; } = AudioCodec.AUDIO_CODEC_OPUS;
    public int TargetLatencyMs { get; set; } = 120;
    public string StreamId { get; set; } = "stream-main-01";
    public string SessionId { get; set; } = string.Empty;
}

/// <summary>
/// LAN bridge sender: drains canonical frames from a bridge ring buffer
/// (fed by the engine) and transmits them to the Android receiver over UDP,
/// while exchanging control envelopes with the receiver's control TCP endpoint.
/// </summary>
public sealed class LanBridgeSession : IDisposable
{
    private readonly LockFreeFloatRingBuffer _bridgeSource;
    private readonly LanBridgeConfig _config;
    private readonly AudioPacketizer _packetizer;
    private Task? _controlTask;
    private Thread? _sendThread;
    private UdpClient? _udp;
    private TcpClient? _controlSocket;
    private ulong _sequence;
    private int _packetsSent;
    private int _packetsLost;
    private bool _running;
    private readonly object _telemetryGate = new();

    public event Action<int>? OnPacketSent;

    public LanBridgeSession(LockFreeFloatRingBuffer bridgeSource, LanBridgeConfig config)
    {
        _bridgeSource = bridgeSource ?? throw new ArgumentNullException(nameof(bridgeSource));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        // Graceful fallback: if Opus is selected but not implemented, use PCM16.
        if (_config.Codec == AudioCodec.AUDIO_CODEC_OPUS)
            _config.Codec = AudioCodec.AUDIO_CODEC_PCM16;
        _packetizer = new AudioPacketizer(_config.Codec);
    }

    public LanBridgeConfig Config => _config;

    public int PacketsSent
    {
        get { lock (_telemetryGate) return _packetsSent; }
    }

    public int PacketsLost
    {
        get { lock (_telemetryGate) return _packetsLost; }
    }

    public void Start()
    {
        lock (_telemetryGate)
        {
            if (_running) return;
            _running = true;
        }
        _controlTask = Task.Run(ControlLoopAsync);
        _sendThread = new Thread(SendLoop)
        {
            IsBackground = true,
            Name = "DualAudio.LanBridgeSender",
        };
        _sendThread.Start();
    }

    public void Stop()
    {
        lock (_telemetryGate)
        {
            if (!_running) return;
            _running = false;
        }
        try { _controlSocket?.Close(); } catch { }
        try { _udp?.Close(); } catch { }
        try { _sendThread?.Join(TimeSpan.FromSeconds(2)); } catch { }
        try { _controlTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }

    public void Dispose() => Stop();

    private async Task ControlLoopAsync()
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(_config.ControlHost, _config.ControlPort);
            _controlSocket = client;

            // Send a pairing request, capability exchange, and start stream.
            // (Serialization is simplified; real impl uses protobuf.)
            var pairing = new ControlEnvelope
            {
                Version = new ProtocolVersion { Major = 1, Minor = 2, Patch = 3 },
                SessionId = _config.SessionId,
                SentUnixMs = Environment.TickCount64,
                Payload = new ControlPayload
                {
                    PairingRequest = new PairingRequest
                    {
                        Client = new PairingInfo
                        {
                            PairingId = "windows-" + Environment.MachineName,
                            DeviceName = Environment.MachineName,
                            DeviceModel = Environment.OSVersion.VersionString,
                            Role = DeviceRole.DEVICE_ROLE_WINDOWS_SOURCE,
                        },
                        Nonce = Guid.NewGuid().ToString(),
                    }
                }
            };
            await SendControlEnvelopeAsync(pairing);

            var caps = new ControlEnvelope
            {
                Version = pairing.Version,
                SessionId = _config.SessionId,
                SentUnixMs = Environment.TickCount64,
                Payload = new ControlPayload
                {
                    CapabilityExchange = new CapabilityExchange
                    {
                        Local = new CapabilitySet
                        {
                            Version = pairing.Version,
                            FeatureFlags = 0x01 | 0x02 | 0x04 | 0x08 | 0x10 | 0x20,
                            SupportedCodecs = { AudioCodec.AUDIO_CODEC_PCM16 },
                            SupportedSampleRates = { 48000 },
                            SupportedChannelCounts = { 2 },
                            MaxFrameSamples = 960,
                            PreferredBufferMs = _config.TargetLatencyMs,
                            SupportsLatencyCalibration = true,
                        }
                    }
                }
            };
            await SendControlEnvelopeAsync(caps);

            var start = new ControlEnvelope
            {
                Version = caps.Version,
                SessionId = _config.SessionId,
                SentUnixMs = Environment.TickCount64,
                Payload = new ControlPayload
                {
                    StartStream = new StartStream
                    {
                        Parameters = new StreamParameters
                        {
                            StreamId = _config.StreamId,
                            Codec = _config.Codec,
                            SampleRate = 48000,
                            Channels = 2,
                            FrameSamples = 960,
                            TargetLatencyMs = _config.TargetLatencyMs,
                            MaxLatencyMs = Math.Max(240, _config.TargetLatencyMs * 2),
                        },
                        EnableClockSync = true,
                    }
                }
            };
            await SendControlEnvelopeAsync(start);
        }
        catch
        {
            // Control connection is best-effort.
        }
    }

    private async Task SendControlEnvelopeAsync(ControlEnvelope envelope)
    {
        // Simplified: send a length-prefixed placeholder. Real impl uses protobuf.
        using var stream = _controlSocket?.GetStream();
        if (stream is null) return;
        var bytes = System.Text.Encoding.UTF8.GetBytes(envelope.ToString() ?? "");
        var frame = new byte[4 + bytes.Length];
        frame[0] = (byte)(bytes.Length & 0xFF);
        frame[1] = (byte)((bytes.Length >> 8) & 0xFF);
        frame[2] = (byte)((bytes.Length >> 16) & 0xFF);
        frame[3] = (byte)((bytes.Length >> 24) & 0xFF);
        bytes.CopyTo(frame, 4);
        await stream.WriteAsync(frame);
        await stream.FlushAsync();
    }

    private void SendLoop()
    {
        try
        {
            var udp = new UdpClient();
            _udp = udp;
            var endpoint = new IPEndPoint(IPAddress.Loopback, _config.DataPort);
            var packetizer = _packetizer;
            int channels = 2;
            int frameSamples = 960;
            int samplesPerPacket = frameSamples * channels;

            while (_running)
            {
                int available = _bridgeSource.AvailableToRead;
                if (available > 0)
                {
                    int toRead = Math.Min(available, samplesPerPacket);
                    var dest = new float[toRead];
                    int read = _bridgeSource.Read(dest);
                    if (read > 0)
                    {
                        var span = dest.AsSpan(0, read);
                        ulong seq = _sequence++;
                        ulong ts = seq * 1000000UL;
                        var audioPacket = packetizer.CreatePacket(span, channels, seq, ts);
                        var payload = audioPacket.Payload; // simplified
                        var udpPacket = new byte[4 + payload.Length];
                        udpPacket[0] = (byte)(payload.Length & 0xFF);
                        udpPacket[1] = (byte)((payload.Length >> 8) & 0xFF);
                        udpPacket[2] = (byte)((payload.Length >> 16) & 0xFF);
                        udpPacket[3] = (byte)((payload.Length >> 24) & 0xFF);
                        payload.CopyTo(udpPacket, 4);
                        udp.Send(udpPacket, udpPacket.Length, endpoint);
                        lock (_telemetryGate) { _packetsSent++; OnPacketSent?.Invoke(_packetsSent); }
                    }
                }
                Thread.Sleep(1);
            }
        }
        catch
        {
            // UDP send loop errors are non-fatal.
        }
    }

}
