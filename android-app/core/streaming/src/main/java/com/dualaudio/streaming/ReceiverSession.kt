package com.dualaudio.streaming

import com.dualaudio.audio.NativeAudioEngineBridge
import com.dualaudio.model.Codec
import com.dualaudio.model.ReceiverTelemetry
import com.dualaudio.model.StreamConfig
import com.dualaudio.protocol.v1.AudioCodec
import com.dualaudio.protocol.v1.AudioPacket
import com.dualaudio.protocol.v1.CapabilityExchange
import com.dualaudio.protocol.v1.CapabilitySet
import com.dualaudio.protocol.v1.ClockPing
import com.dualaudio.protocol.v1.ClockSyncEnvelope
import com.dualaudio.protocol.v1.ControlEnvelope
import com.dualaudio.protocol.v1.DeviceRole
import com.dualaudio.protocol.v1.FeatureFlag
import com.dualaudio.protocol.v1.Heartbeat
import com.dualaudio.protocol.v1.PairingInfo
import com.dualaudio.protocol.v1.PairingRequest
import com.dualaudio.protocol.v1.ProtocolVersion
import com.dualaudio.protocol.v1.StartStream
import com.dualaudio.protocol.v1.StopReason
import com.dualaudio.protocol.v1.StopStream
import com.dualaudio.protocol.v1.StreamParameters
import com.google.protobuf.ByteString
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.Socket
import java.net.SocketTimeoutException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.UUID
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicLong
import kotlin.math.max

class ReceiverSession(
    private val engine: NativeAudioEngineBridge,
    private val config: StreamConfig,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _state = MutableStateFlow("Idle")
    val state: StateFlow<String> = _state

    private val _telemetry = MutableStateFlow(ReceiverTelemetry())
    val telemetry: StateFlow<ReceiverTelemetry> = _telemetry

    private var controlSocket: Socket? = null
    private var controlOut: DataOutputStream? = null
    private var controlIn: DataInputStream? = null
    private var udpSocket: DatagramSocket? = null
    private var audioJob: Job? = null
    private var heartbeatJob: Job? = null
    private var clockJob: Job? = null
    private val running = AtomicBoolean(false)
    private val sessionId = config.sessionId.ifBlank { "sess-${UUID.randomUUID()}" }
    private val packetsReceived = AtomicLong(0)
    private val packetsLost = AtomicLong(0)
    private var lastSequence: Long = -1
    private val clockSync = ClockSyncManager()

    suspend fun start() = withContext(Dispatchers.IO) {
        if (!running.compareAndSet(false, true)) return@withContext
        _state.value = "Connecting to ${config.host}:${config.controlPort}..."
        val socket = Socket()
        socket.connect(InetSocketAddress(config.host, config.controlPort), 5000)
        socket.tcpNoDelay = true
        socket.soTimeout = 2000
        controlSocket = socket
        controlOut = DataOutputStream(socket.getOutputStream())
        controlIn = DataInputStream(socket.getInputStream())

        sendPairingAndCapabilities()
        sendStartStream()

        engine.start(config.sampleRate, config.channels, config.targetLatencyMs)

        val udp = DatagramSocket()
        udp.connect(InetSocketAddress(config.host, config.dataPort))
        udp.soTimeout = 1000
        udpSocket = udp

        _state.value = "Streaming from ${config.host}"
        audioJob = scope.launch { receiveAudioLoop() }
        heartbeatJob = scope.launch { heartbeatLoop() }
        clockJob = scope.launch { clockSyncLoop() }
    }

    suspend fun stop() = withContext(Dispatchers.IO) {
        if (!running.compareAndSet(true, false)) return@withContext
        _state.value = "Stopping..."
        runCatching { sendStopStream() }
        audioJob?.cancelAndJoin()
        heartbeatJob?.cancelAndJoin()
        clockJob?.cancelAndJoin()
        runCatching { udpSocket?.close() }
        runCatching { controlSocket?.close() }
        udpSocket = null
        controlSocket = null
        controlOut = null
        controlIn = null
        engine.stop()
        _state.value = "Stopped"
    }

    fun setManualOffsetMs(offsetMs: Int) {
        engine.setManualOffsetMs(offsetMs)
    }

    fun updateTelemetry() {
        val native = engine.getTelemetry()
        _telemetry.value = ReceiverTelemetry(
            queueDepthMs = native.queueDepthMs,
            driftPpm = native.driftPpm,
            underruns = native.underruns,
            jitterMs = native.jitterMs,
            packetsReceived = packetsReceived.get(),
            packetsLost = packetsLost.get(),
            clockOffsetMs = clockSync.offsetMs,
            playbackRatio = native.playbackRatio,
            bufferTargetMs = config.targetLatencyMs,
        )
    }

    private fun sendPairingAndCapabilities() {
        val request = ControlEnvelope.newBuilder()
            .setVersion(version())
            .setSessionId(sessionId)
            .setSentUnixMs(System.currentTimeMillis())
            .setPairingRequest(
                PairingRequest.newBuilder()
                    .setClient(
                        PairingInfo.newBuilder()
                            .setPairingId("android-${android.os.Build.MODEL}")
                            .setDeviceName(android.os.Build.MODEL ?: "Android")
                            .setDeviceModel(android.os.Build.MANUFACTURER ?: "Android")
                            .setRole(DeviceRole.DEVICE_ROLE_ANDROID_RECEIVER)
                    )
                    .setNonce(UUID.randomUUID().toString())
            )
            .build()
        writeEnvelope(request)

        val caps = ControlEnvelope.newBuilder()
            .setVersion(version())
            .setSessionId(sessionId)
            .setSentUnixMs(System.currentTimeMillis())
            .setCapabilityExchange(
                CapabilityExchange.newBuilder().setLocal(
                    CapabilitySet.newBuilder()
                        .setVersion(version())
                        .setFeatureFlags(
                            FeatureFlag.FEATURE_FLAG_OPUS_VALUE or
                                FeatureFlag.FEATURE_FLAG_PCM16_VALUE or
                                FeatureFlag.FEATURE_FLAG_PCM_FLOAT32_VALUE or
                                FeatureFlag.FEATURE_FLAG_CLOCK_SYNC_VALUE or
                                FeatureFlag.FEATURE_FLAG_DRIFT_SLEW_VALUE or
                                FeatureFlag.FEATURE_FLAG_LATENCY_CAL_VALUE
                        )
                        .addSupportedCodecs(AudioCodec.AUDIO_CODEC_OPUS)
                        .addSupportedCodecs(AudioCodec.AUDIO_CODEC_PCM16)
                        .addSupportedCodecs(AudioCodec.AUDIO_CODEC_PCM_FLOAT32)
                        .addSupportedSampleRates(48000)
                        .addSupportedChannelCounts(2)
                        .setMaxFrameSamples(2880)
                        .setPreferredBufferMs(config.targetLatencyMs)
                        .setSupportsLatencyCalibration(true)
                )
            )
            .build()
        writeEnvelope(caps)
    }

    private fun sendStartStream() {
        val codec = when (config.codec) {
            Codec.OPUS -> AudioCodec.AUDIO_CODEC_OPUS
            Codec.PCM16 -> AudioCodec.AUDIO_CODEC_PCM16
            Codec.PCM_FLOAT32 -> AudioCodec.AUDIO_CODEC_PCM_FLOAT32
        }
        val msg = ControlEnvelope.newBuilder()
            .setVersion(version())
            .setSessionId(sessionId)
            .setSentUnixMs(System.currentTimeMillis())
            .setStartStream(
                StartStream.newBuilder()
                    .setParameters(
                        StreamParameters.newBuilder()
                            .setStreamId(config.streamId)
                            .setCodec(codec)
                            .setSampleRate(config.sampleRate)
                            .setChannels(config.channels)
                            .setFrameSamples(config.frameSamples)
                            .setBitrateBps(96000)
                            .setTargetLatencyMs(config.targetLatencyMs)
                            .setMaxLatencyMs(max(240, config.targetLatencyMs * 2))
                    )
                    .setEnableClockSync(true)
            )
            .build()
        writeEnvelope(msg)
    }

    private fun sendStopStream() {
        val msg = ControlEnvelope.newBuilder()
            .setVersion(version())
            .setSessionId(sessionId)
            .setSentUnixMs(System.currentTimeMillis())
            .setStopStream(
                StopStream.newBuilder().setStreamId(config.streamId).setReason(StopReason.STOP_REASON_USER_STOP)
            )
            .build()
        writeEnvelope(msg)
    }

    private suspend fun heartbeatLoop() {
        var seq = 0u
        while (scope.isActive && running.get()) {
            val hb = ControlEnvelope.newBuilder()
                .setVersion(version())
                .setSessionId(sessionId)
                .setSentUnixMs(System.currentTimeMillis())
                .setHeartbeat(Heartbeat.newBuilder().setSenderUnixMs(System.currentTimeMillis()).setSeq(seq++.toInt()))
                .build()
            runCatching { writeEnvelope(hb) }
            delay(2000)
        }
    }

    private suspend fun clockSyncLoop() {
        // Clock sync is handled by the sender's control plane in a full implementation.
        // Keep local offset at 0 and rely on manual latency trim + native drift slew.
        while (scope.isActive && running.get()) {
            engine.setClockOffsetMs(clockSync.offsetMs)
            delay(1000)
        }
    }

    private suspend fun receiveAudioLoop() {
        val socket = udpSocket ?: return
        val buf = ByteArray(64 * 1024)
        val packet = DatagramPacket(buf, buf.size)
        val decoder = OpusPcmDecoder(config.sampleRate, config.channels)
        val pcmScratch = FloatArray(config.frameSamples * config.channels)
        while (scope.isActive && running.get()) {
            try {
                socket.receive(packet)
                val bytes = packet.data.copyOf(packet.length)
                val audio = AudioPacket.parseFrom(bytes)
                val hdr = audio.header
                if (hdr.streamId.isNotEmpty() && hdr.streamId != config.streamId) continue

                val seq = hdr.sequence
                if (lastSequence >= 0 && seq > lastSequence + 1) {
                    packetsLost.addAndGet(seq - lastSequence - 1)
                }
                lastSequence = seq
                packetsReceived.incrementAndGet()

                val frameSamples = hdr.frameSamples.toInt().takeIf { it > 0 } ?: config.frameSamples
                val channels = hdr.channels.toInt().takeIf { it > 0 } ?: config.channels
                val decoded = when (hdr.codec) {
                    AudioCodec.AUDIO_CODEC_OPUS -> decoder.decode(audio.payload.toByteArray(), frameSamples, channels, pcmScratch)
                    AudioCodec.AUDIO_CODEC_PCM16 -> decodePcm16(audio.payload, channels)
                    AudioCodec.AUDIO_CODEC_PCM_FLOAT32 -> decodePcmFloat32(audio.payload)
                    else -> decodePcm16(audio.payload, channels)
                }
                if (decoded.isNotEmpty()) {
                    engine.pushPcm(decoded, decoded.size / max(1, channels), channels, hdr.senderTimestampUs)
                }
            } catch (_: SocketTimeoutException) {
                // keep looping
            } catch (e: Exception) {
                _state.value = "Receive error: ${e.message}"
                delay(10)
            }
        }
    }

    private fun decodePcm16(payload: ByteString, channels: Int): FloatArray {
        val bb = ByteBuffer.wrap(payload.toByteArray()).order(ByteOrder.LITTLE_ENDIAN)
        val samples = bb.remaining() / 2
        val out = FloatArray(samples)
        for (i in 0 until samples) out[i] = bb.short / 32768f
        return out
    }

    private fun decodePcmFloat32(payload: ByteString): FloatArray {
        val bb = ByteBuffer.wrap(payload.toByteArray()).order(ByteOrder.LITTLE_ENDIAN)
        val samples = bb.remaining() / 4
        val out = FloatArray(samples)
        for (i in 0 until samples) out[i] = bb.float
        return out
    }

    @Synchronized
    private fun writeEnvelope(envelope: ControlEnvelope) {
        val out = controlOut ?: return
        val bytes = envelope.toByteArray()
        out.writeInt(bytes.size)
        out.write(bytes)
        out.flush()
    }

    @Synchronized
    private fun writeClockEnvelope(envelope: ClockSyncEnvelope) {
        val out = controlOut ?: return
        val bytes = envelope.toByteArray()
        out.writeInt(bytes.size)
        out.write(bytes)
        out.flush()
    }

    private fun version(): ProtocolVersion = ProtocolVersion.newBuilder().setMajor(1).setMinor(2).setPatch(3).build()
}

class ClockSyncManager {
    @Volatile var offsetMs: Double = 0.0
        private set
    @Volatile var rttMs: Double = 0.0
        private set

    fun onPong(t1: Long, t2: Long, t3: Long, t4: Long) {
        val rttUs = (t4 - t1) - (t3 - t2)
        val offsetUs = ((t2 - t1) + (t3 - t4)) / 2.0
        rttMs = rttUs / 1000.0
        // Smooth offset to avoid jumps.
        offsetMs = if (offsetMs == 0.0) offsetUs / 1000.0 else (offsetMs * 0.8 + (offsetUs / 1000.0) * 0.2)
    }
}

/** Decodes Opus packets to float PCM using Concentus. */
class OpusPcmDecoder(private val sampleRate: Int, private val channels: Int) {
    private val decoder = io.github.jaredmdobson.concentus.OpusDecoder(sampleRate, channels)

    fun decode(packet: ByteArray, frameSamples: Int, channels: Int, out: FloatArray): FloatArray {
        if (packet.isEmpty()) return FloatArray(0)
        val pcm = ShortArray(frameSamples * channels)
        val decoded = try {
            decoder.decode(packet, 0, packet.size, pcm, 0, frameSamples, false)
        } catch (_: Exception) {
            return FloatArray(0)
        }
        val count = decoded * channels
        val result = if (out.size >= count) out else FloatArray(count)
        for (i in 0 until count) result[i] = pcm[i] / 32768f
        return if (result === out) result.copyOf(count) else result
    }
}


