using System.Buffers;

namespace DualAudio.Windows.Streaming;

/// <summary>
/// Converts interleaved 48 kHz stereo float frames into protocol AudioPackets.
/// Supports PCM16 and Float32 payloads; Opus is not implemented in this bridge
/// (graceful fallback to PCM16 is used when Opus is selected).
/// </summary>
public sealed class AudioPacketizer
{
    private readonly AudioCodec _codec;

    public AudioPacketizer(AudioCodec codec)
    {
        _codec = codec == AudioCodec.AUDIO_CODEC_OPUS ? AudioCodec.AUDIO_CODEC_PCM16 : codec;
    }

    public AudioPacket CreatePacket(ReadOnlySpan<float> interleaved, int channels, ulong sequence, ulong senderTimestampUs)
    {
        if (channels <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        if (interleaved.Length % channels != 0)
            throw new ArgumentException("Interleaved span must contain whole frames.", nameof(interleaved));

        int totalSamples = interleaved.Length;
        var header = new DualAudio.Protocol.V1.AudioPacketHeader
        {
            Version = new DualAudio.Protocol.V1.ProtocolVersion { Major = 1, Minor = 2, Patch = 3 },
            StreamId = "stream-main-01",
            Sequence = sequence,
            SenderTimestampUs = senderTimestampUs,
            SampleRate = 48000,
            Channels = channels,
            FrameSamples = totalSamples / channels,
            Codec = MapCodec(),
            PayloadFormat = MapPayloadFormat(),
            Flags = 0,
        };

        byte[] payload;
        if (_codec == AudioCodec.AUDIO_CODEC_PCM16)
        {
            payload = new byte[totalSamples * 2];
            for (int i = 0; i < totalSamples; i++)
            {
                float v = Math.Clamp(interleaved[i], -1f, 1f);
                short s = (short)(v * 32767f);
                payload[i * 2] = (byte)(s & 0xFF);
                payload[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            header.PayloadFormat = DualAudio.Protocol.V1.AudioPayloadFormat.AUDIO_PAYLOAD_FORMAT_PCM16_INTERLEAVED_LE;
            header.PayloadBytes = (uint)(payload.Length);
        }
        else
        {
            payload = new byte[totalSamples * sizeof(float)];
            for (int i = 0; i < totalSamples; i++)
            {
                payload[i * sizeof(float)] = (byte)(interleaved[i] & 0xFF);
                payload[i * sizeof(float) + 1] = (byte)((interleaved[i] >> 8) & 0xFF);
                payload[i * sizeof(float) + 2] = (byte)((interleaved[i] >> 16) & 0xFF);
                payload[i * sizeof(float) + 3] = (byte)((interleaved[i] >> 24) & 0xFF);
            }
            header.PayloadFormat = DualAudio.Protocol.V1.AudioPayloadFormat.AUDIO_PAYLOAD_FORMAT_FLOAT32_INTERLEAVED_LE;
            header.PayloadBytes = (uint)(payload.Length);
        }

        var packet = new DualAudio.Protocol.V1.AudioPacket { Header = header, Payload = payload };
        return packet;
    }

    private DualAudio.Protocol.V1.AudioCodec MapCodec() => _codec;
    private DualAudio.Protocol.V1.AudioPayloadFormat MapPayloadFormat() => _codec == AudioCodec.AUDIO_CODEC_PCM16
        ? DualAudio.Protocol.V1.AudioPayloadFormat.AUDIO_PAYLOAD_FORMAT_PCM16_INTERLEAVED_LE
        : DualAudio.Protocol.V1.AudioPayloadFormat.AUDIO_PAYLOAD_FORMAT_FLOAT32_INTERLEAVED_LE;
}
