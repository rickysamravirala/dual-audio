package com.dualaudio.audio

data class NativeTelemetry(
    val queueDepthMs: Double,
    val driftPpm: Double,
    val underruns: Long,
    val jitterMs: Double,
    val playbackRatio: Double,
)

/** JNI bridge to native Oboe engine. */
class NativeAudioEngineBridge {
    companion object {
        init { System.loadLibrary("dualaudio_oboe") }
    }

    external fun nativeStart(sampleRate: Int, channels: Int, targetBufferMs: Int): Boolean
    external fun nativeStop()
    external fun nativePushPcm(samples: FloatArray, frameCount: Int, channels: Int, timestampUs: Long)
    external fun nativeSetManualOffsetMs(offsetMs: Int)
    external fun nativeSetClockOffsetMs(offsetMs: Double)
    external fun nativeGetTelemetry(): FloatArray

    fun start(sampleRate: Int, channels: Int, targetBufferMs: Int) = nativeStart(sampleRate, channels, targetBufferMs)
    fun stop() = nativeStop()
    fun pushPcm(samples: FloatArray, frameCount: Int, channels: Int, timestampUs: Long) = nativePushPcm(samples, frameCount, channels, timestampUs)
    fun setManualOffsetMs(offsetMs: Int) = nativeSetManualOffsetMs(offsetMs)
    fun setClockOffsetMs(offsetMs: Double) = nativeSetClockOffsetMs(offsetMs)
    fun getTelemetry(): NativeTelemetry {
        val a = runCatching { nativeGetTelemetry() }.getOrNull() ?: return NativeTelemetry(0.0, 0.0, 0, 0.0, 1.0)
        return NativeTelemetry(
            queueDepthMs = a.getOrElse(0) { 0f }.toDouble(),
            driftPpm = a.getOrElse(1) { 0f }.toDouble(),
            underruns = a.getOrElse(2) { 0f }.toLong(),
            jitterMs = a.getOrElse(3) { 0f }.toDouble(),
            playbackRatio = a.getOrElse(4) { 1f }.toDouble(),
        )
    }
}
