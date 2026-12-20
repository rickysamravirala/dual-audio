namespace DualAudio.Protocol.V1;

// Contract models for the shared-protocol schemas (discovery.proto, control.proto,
// clock_sync.proto, audio.proto). These are hand-rolled C# representations of the
// protobuf messages so the Windows streaming bridge can use them without a protoc
// code-generation step in the build environment. Field names and numeric values
// follow the proto definitions in shared-protocol/schemas.

public enum AudioCodec { UNSPECIFIED = 0, OPUS = 1, PCM16 = 2, PCM_FLOAT32 = 3 }
public enum AudioPayloadFormat { UNSPECIFIED = 0, AUDIO_PAYLOAD_FORMAT_OPUS_PACKET = 1, AUDIO_PAYLOAD_FORMAT_PCM16_INTERLEAVED_LE = 2, AUDIO_PAYLOAD_FORMAT_FLOAT32_INTERLEAVED_LE = 3 }
public enum AudioPacketFlag { AUDIO_PACKET_FLAG_NONE = 0, AUDIO_PACKET_FLAG_DISCONTINUITY = 1, AUDIO_PACKET_FLAG_SILENCE = 2, AUDIO_PACKET_FLAG_END_OF_STREAM = 4 }
public enum DeviceRole { DEVICE_ROLE_UNSPECIFIED = 0, DEVICE_ROLE_WINDOWS_SOURCE = 1, DEVICE_ROLE_ANDROID_RECEIVER = 2 }
public enum StopReason { STOP_REASON_UNSPECIFIED = 0, STOP_REASON_USER_STOP = 1, STOP_REASON_DEVICE_CHANGED = 2, STOP_REASON_ERROR = 3, STOP_REASON_SESSION_TIMEOUT = 4 }

public sealed class ProtocolVersion
{
    public uint Major { get; set; } = 1;
    public uint Minor { get; set; } = 2;
    public uint Patch { get; set; } = 3;
}

public sealed class CapabilitySet
{
    public ProtocolVersion Version { get; set; } = new();
    public uint FeatureFlags { get; set; }
    public System.Collections.Generic.List<AudioCodec> SupportedCodecs { get; set; } = new();
    public System.Collections.Generic.List<uint> SupportedSampleRates { get; set; } = new();
    public System.Collections.Generic.List<uint> SupportedChannelCounts { get; set; } = new();
    public uint MaxFrameSamples { get; set; }
    public uint PreferredBufferMs { get; set; }
    public bool SupportsLatencyCalibration { get; set; }
}

public sealed class PairingInfo
{
    public string PairingId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string DeviceModel { get; set; } = string.Empty;
    public DeviceRole Role { get; set; }
    public string QrPayload { get; set; } = string.Empty;
    public string KeyFingerprint { get; set; } = string.Empty;
    public ulong ExpiresUnixMs { get; set; }
}

public sealed class PairingRequest
{
    public PairingInfo Client { get; set; } = new();
    public string PinCode { get; set; } = string.Empty;
    public string Nonce { get; set; } = string.Empty;
}

public sealed class CapabilityExchange
{
    public CapabilitySet Local { get; set; } = new();
    public CapabilitySet RemoteRequested { get; set; } = new();
}

public sealed class StreamParameters
{
    public string StreamId { get; set; } = string.Empty;
    public AudioCodec Codec { get; set; }
    public uint SampleRate { get; set; } = 48000;
    public uint Channels { get; set; } = 2;
    public uint FrameSamples { get; set; } = 960;
    public uint BitrateBps { get; set; }
    public uint TargetLatencyMs { get; set; }
    public uint MaxLatencyMs { get; set; }
}

public sealed class StartStream
{
    public StreamParameters Parameters { get; set; } = new();
    public ulong StartAtUnixMs { get; set; }
    public bool EnableClockSync { get; set; }
}

public sealed class StopStream
{
    public string StreamId { get; set; } = string.Empty;
    public StopReason Reason { get; set; }
}

public sealed class Heartbeat
{
    public ulong SenderUnixMs { get; set; }
    public uint Seq { get; set; }
}

public sealed class ControlPayload
{
    public PairingRequest? PairingRequest { get; set; }
    public PairingResponse? PairingResponse { get; set; }
    public CapabilityExchange? CapabilityExchange { get; set; }
    public StartStream? StartStream { get; set; }
    public StopStream? StopStream { get; set; }
    public LatencyCalibrationRequest? LatencyCalibrationRequest { get; set; }
    public LatencyCalibrationResponse? LatencyCalibrationResponse { get; set; }
    public Heartbeat? Heartbeat { get; set; }
    public StatsReport? StatsReport { get; set; }
    public ErrorNotice? ErrorNotice { get; set; }
}

public sealed class PairingResponse
{
    public bool Accepted { get; set; }
    public string Reason { get; set; } = string.Empty;
    public PairingInfo Server { get; set; } = new();
    public string SessionToken { get; set; } = string.Empty;
}

public sealed class LatencyCalibrationRequest
{
    public string StreamId { get; set; } = string.Empty;
    public CalibrationMode Mode { get; set; }
    public uint PulseIntervalMs { get; set; }
    public uint PulseCount { get; set; }
}

public enum CalibrationMode { CALIBRATION_MODE_UNSPECIFIED = 0, CALIBRATION_MODE_MANUAL_CLAP = 1, CALIBRATION_MODE_TONE_PULSE = 2, CALIBRATION_MODE_NETWORK_RTT = 3 }

public sealed class LatencyCalibrationResponse
{
    public string StreamId { get; set; } = string.Empty;
    public bool Accepted { get; set; }
    public string Reason { get; set; } = string.Empty;
    public int SuggestedOffsetMs { get; set; }
    public uint MeasuredRttMs { get; set; }
}

public sealed class StatsReport
{
    public string StreamId { get; set; } = string.Empty;
    public ulong SenderUnixMs { get; set; }
    public ulong PacketsSent { get; set; }
    public ulong PacketsReceived { get; set; }
    public ulong PacketsLost { get; set; }
    public double JitterMs { get; set; }
    public double BufferDepthMs { get; set; }
    public double ClockOffsetMs { get; set; }
    public double DriftPpm { get; set; }
    public double RenderUnderruns { get; set; }
    public double RenderOverruns { get; set; }
}

public sealed class ErrorNotice
{
    public string Code { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool Fatal { get; set; }
}

public sealed class ControlEnvelope
{
    public ProtocolVersion Version { get; set; } = new();
    public string SessionId { get; set; } = string.Empty;
    public ulong SentUnixMs { get; set; }
    public ControlPayload Payload { get; set; } = new();
}

public sealed class ClockPing
{
    public uint Seq { get; set; }
    public ulong T1SenderUnixMs { get; set; }
    public ulong T1SenderMonoUs { get; set; }
}

public sealed class ClockPong
{
    public uint Seq { get; set; }
    public ulong T1SenderUnixMs { get; set; }
    public ulong T1SenderMonoUs { get; set; }
    public ulong T2ReceiverUnixMs { get; set; }
    public ulong T2ReceiverMonoUs { get; set; }
    public ulong T3ReceiverUnixMs { get; set; }
    public ulong T3ReceiverMonoUs { get; set; }
}

public sealed class ClockDriftSample
{
    public string StreamId { get; set; } = string.Empty;
    public ulong MeasuredAtUnixMs { get; set; }
    public double RttMs { get; set; }
    public double OffsetMs { get; set; }
    public double DriftPpm { get; set; }
    public double JitterBufferMs { get; set; }
    public double SuggestedPlaybackRatio { get; set; }
}

public sealed class ClockSyncPayload
{
    public ClockPing? Ping { get; set; }
    public ClockPong? Pong { get; set; }
    public ClockDriftSample? DriftSample { get; set; }
}

public sealed class ClockSyncEnvelope
{
    public ProtocolVersion Version { get; set; } = new();
    public string SessionId { get; set; } = string.Empty;
    public ClockSyncPayload Payload { get; set; } = new();
}

public sealed class AudioPacketHeader
{
    public ProtocolVersion Version { get; set; } = new();
    public string StreamId { get; set; } = string.Empty;
    public ulong Sequence { get; set; }
    public ulong SenderTimestampUs { get; set; }
    public uint SampleRate { get; set; } = 48000;
    public uint Channels { get; set; } = 2;
    public uint FrameSamples { get; set; } = 960;
    public AudioCodec Codec { get; set; }
    public AudioPayloadFormat PayloadFormat { get; set; }
    public uint PayloadBytes { get; set; }
    public uint Flags { get; set; }
}

public sealed class AudioPacket
{
    public AudioPacketHeader Header { get; set; } = new();
    public byte[] Payload { get; set; } = new byte[0];
}
