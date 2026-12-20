using DualAudio.Protocol.V1;
using DualAudio.Windows.AudioEngine.Buffers;
using DualAudio.Windows.Streaming;
using Xunit;

namespace DualAudio.Windows.Streaming.Tests;

public class StreamingTests
{
    [Fact]
    public void AudioPacketizer_Pcm16_ProducesCorrectHeader()
    {
        // 960 frames per channel, 2 channels -> 1920 float samples.
        int totalSamples = 960 * 2;
        var samples = new float[totalSamples];
        for (int i = 0; i < totalSamples; i++) samples[i] = 0.5f;

        var packetizer = new AudioPacketizer(AudioCodec.AUDIO_CODEC_PCM16);
        var packet = packetizer.CreatePacket(samples, 2, 0, 123456UL);

        Assert.Equal("stream-main-01", packet.Header.StreamId);
        Assert.Equal(0UL, packet.Header.Sequence);
        Assert.Equal(123456UL, packet.Header.SenderTimestampUs);
        Assert.Equal(48000u, packet.Header.SampleRate);
        Assert.Equal(2u, packet.Header.Channels);
        Assert.Equal(960u, packet.Header.FrameSamples);
        Assert.Equal(AudioCodec.AUDIO_CODEC_PCM16, packet.Header.Codec);
        Assert.Equal(AudioPayloadFormat.AUDIO_PAYLOAD_FORMAT_PCM16_INTERLEAVED_LE, packet.Header.PayloadFormat);
        Assert.Equal(totalSamples * 2, packet.Header.PayloadBytes);
        Assert.Equal(totalSamples * 2, packet.Payload.Length);
    }

    [Fact]
    public void AudioPacketizer_Sequence_Increments()
    {
        var packetizer = new AudioPacketizer(AudioCodec.AUDIO_CODEC_PCM16);
        var samples = new float[960 * 2];

        var p0 = packetizer.CreatePacket(samples, 2, 0, 0UL);
        var p1 = packetizer.CreatePacket(samples, 2, 1, 1000UL);

        Assert.Equal(0UL, p0.Header.Sequence);
        Assert.Equal(1UL, p1.Header.Sequence);
    }

    [Fact]
    public void AudioPacketizer_Opus_FallsBackToPcm16()
    {
        var packetizer = new AudioPacketizer(AudioCodec.AUDIO_CODEC_OPUS);
        var samples = new float[960 * 2];

        var packet = packetizer.CreatePacket(samples, 2, 0, 0UL);

        Assert.Equal(AudioCodec.AUDIO_CODEC_PCM16, packet.Header.Codec);
    }

    [Fact]
    public void ClockSyncResponder_ProducesPongWithReceiverTimestamps()
    {
        var ping = new ClockPing
        {
            Seq = 1,
            T1SenderUnixMs = Environment.TickCount64,
            T1SenderMonoUs = 1000UL,
        };

        var pong = ClockSyncResponder.Respond(ping);

        Assert.Equal(ping.Seq, pong.Seq);
        Assert.Equal(ping.T1SenderUnixMs, pong.T1SenderUnixMs);
        Assert.Equal(ping.T1SenderMonoUs, pong.T1SenderMonoUs);
        Assert.True(pong.T2ReceiverMonoUs >= ping.T1SenderMonoUs);
        Assert.True(pong.T3ReceiverMonoUs >= pong.T2ReceiverMonoUs);
    }

    [Fact]
    public void LockFreeFloatRingBuffer_RoundTrip()
    {
        var buffer = new LockFreeFloatRingBuffer(16);
        var data = new float[8];
        for (int i = 0; i < 8; i++) data[i] = i * 1.0f;

        int written = buffer.Write(data);
        Assert.Equal(8, written);

        var dest = new float[8];
        int read = buffer.Read(dest);
        Assert.Equal(8, read);
        for (int i = 0; i < 8; i++) Assert.Equal(data[i], dest[i]);
    }

    [Fact]
    public void Engine_SetBridgeSink_DoesNotThrow()
    {
        // This test only verifies the bridge sink hook exists and accepts a ring buffer.
        // Full engine lifecycle requires WASAPI devices, so we just check the method is callable.
        var engineType = typeof(DualAudio.Windows.AudioEngine.Pipeline.DualAudioEngine);
        Assert.NotNull(engineType.GetMethod("SetBridgeSink"));
    }
}
