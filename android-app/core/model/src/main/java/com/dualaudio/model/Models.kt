package com.dualaudio.model

data class AudioEndpoint(
    val id: String,
    val name: String,
    val type: EndpointType,
    val isActive: Boolean,
    val isDefault: Boolean = false,
    val supportsLowLatency: Boolean = false,
    val note: String? = null,
)

enum class EndpointType(val label: String) {
    BLUETOOTH_A2DP("Bluetooth (A2DP)"),
    BLUETOOTH_LE_AUDIO("LE Audio / Auracast"),
    WIRED_HEADSET("Wired headset"),
    USB_AUDIO("USB audio"),
    SPEAKER("Phone speaker"),
    UNKNOWN("Unknown");
}

data class RoutingSnapshot(
    val outputs: List<AudioEndpoint>,
    val activeOutput: AudioEndpoint?,
    val dualAudioStatus: DualAudioStatus,
    val recommendation: String,
)

data class DualAudioStatus(
    val supportedBySystem: Boolean,
    val reason: String,
    val settingsAction: String? = null,
)

data class StreamConfig(
    val host: String,
    val controlPort: Int,
    val dataPort: Int,
    val streamId: String = "stream-main-01",
    val sessionId: String = "",
    val sampleRate: Int = 48000,
    val channels: Int = 2,
    val frameSamples: Int = 960,
    val codec: Codec = Codec.OPUS,
    val targetLatencyMs: Int = 120,
)

enum class Codec { OPUS, PCM16, PCM_FLOAT32 }

data class ReceiverTelemetry(
    val queueDepthMs: Double = 0.0,
    val driftPpm: Double = 0.0,
    val underruns: Long = 0,
    val jitterMs: Double = 0.0,
    val packetsReceived: Long = 0,
    val packetsLost: Long = 0,
    val clockOffsetMs: Double = 0.0,
    val playbackRatio: Double = 1.0,
    val bufferTargetMs: Int = 120,
)
