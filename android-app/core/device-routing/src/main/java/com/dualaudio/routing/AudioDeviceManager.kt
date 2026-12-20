package com.dualaudio.routing

import android.content.Context
import android.content.Intent
import android.media.AudioDeviceCallback
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import com.dualaudio.model.AudioEndpoint
import com.dualaudio.model.DualAudioStatus
import com.dualaudio.model.EndpointType
import com.dualaudio.model.RoutingSnapshot
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow

/**
 * Enumerates active outputs and reports system routing state.
 *
 * Honest limitation: Android apps cannot force a single media stream to two arbitrary A2DP sinks.
 * Dual output is OEM/system-controlled (Samsung Dual Audio) or system-level (LE Audio/Auracast).
 */
class AudioDeviceManager(private val context: Context) {
    private val audioManager = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager

    fun snapshot(): RoutingSnapshot {
        val devices = audioManager.getDevices(AudioManager.GET_DEVICES_OUTPUTS)
            .filter { it.isSink && isRelevantOutput(it) }
            .map { it.toEndpoint() }
            .sortedWith(compareByDescending<AudioEndpoint> { it.isActive }.thenBy { it.name })

        val active = devices.firstOrNull { it.isActive } ?: devices.firstOrDefault()
        val btDevices = devices.filter { it.type == EndpointType.BLUETOOTH_A2DP || it.type == EndpointType.BLUETOOTH_LE_AUDIO }
        val status = detectDualAudioStatus(btDevices)
        val recommendation = buildRecommendation(devices, status)
        return RoutingSnapshot(outputs = devices, activeOutput = active, dualAudioStatus = status, recommendation = recommendation)
    }

    fun observe(): Flow<RoutingSnapshot> = callbackFlow {
        val handler = Handler(Looper.getMainLooper())
        val callback = object : AudioDeviceCallback() {
            override fun onAudioDevicesAdded(addedDevices: Array<out AudioDeviceInfo>) { trySend(snapshot()) }
            override fun onAudioDevicesRemoved(removedDevices: Array<out AudioDeviceInfo>) { trySend(snapshot()) }
        }
        audioManager.registerAudioDeviceCallback(callback, handler)
        trySend(snapshot())
        awaitClose { audioManager.unregisterAudioDeviceCallback(callback) }
    }

    fun buildMediaOutputSettingsIntent(): Intent {
        // Best-effort deep link to media output switcher / Bluetooth settings.
        val intents = listOf(
            Intent("android.settings.MEDIA_OUTPUT"),
            Intent(Settings.ACTION_BLUETOOTH_SETTINGS),
            Intent(Settings.ACTION_SOUND_SETTINGS),
            Intent(Settings.ACTION_SETTINGS),
        )
        return intents.firstOrNull { it.resolveActivity(context.packageManager) != null }
            ?: Intent(Settings.ACTION_SETTINGS)
    }

    private fun detectDualAudioStatus(btDevices: List<AudioEndpoint>): DualAudioStatus {
        val isSamsung = Build.MANUFACTURER.equals("samsung", ignoreCase = true)
        val hasLeAudio = btDevices.any { it.type == EndpointType.BLUETOOTH_LE_AUDIO }
        val hasMultipleBt = btDevices.count { it.type == EndpointType.BLUETOOTH_A2DP } >= 2

        return when {
            hasLeAudio -> DualAudioStatus(
                supportedBySystem = true,
                reason = "LE Audio output detected. Multi-output/Auracast may be available, but control is system/OEM-managed.",
                settingsAction = "Open media output settings to select LE Audio/Auracast options."
            )
            isSamsung -> DualAudioStatus(
                supportedBySystem = true,
                reason = "Samsung device detected. 'Dual Audio' may be available in system Bluetooth settings, but it is not controllable by third-party apps.",
                settingsAction = "Open Bluetooth/media output settings and enable Dual Audio if your device supports it."
            )
            hasMultipleBt -> DualAudioStatus(
                supportedBySystem = false,
                reason = "Multiple Bluetooth outputs detected, but Android does not expose a standard app API to duplicate one media stream to two A2DP devices.",
                settingsAction = "Use system media output settings if your OEM provides dual-audio; otherwise use this app as a Windows-to-phone receiver."
            )
            else -> DualAudioStatus(
                supportedBySystem = false,
                reason = "A third-party app cannot reliably duplicate one media stream to two Bluetooth A2DP outputs on stock Android. Use this app as a receiver for Windows audio.",
                settingsAction = "Open media output settings to choose the active output."
            )
        }
    }

    private fun buildRecommendation(devices: List<AudioEndpoint>, status: DualAudioStatus): String {
        val active = devices.firstOrNull { it.isActive }
        val activeLabel = active?.let { "${it.name} (${it.type.label})" } ?: "No active output detected"
        return "Active output: $activeLabel. ${status.reason}"
    }

    private fun AudioDeviceInfo.toEndpoint(): AudioEndpoint {
        val type = classifyType(this)
        val name = productName?.toString()?.ifBlank { type.label } ?: type.label
        val active = isActiveOutput(this)
        val note = when (type) {
            EndpointType.BLUETOOTH_A2DP -> "Classic A2DP media sink. App cannot duplicate to a second A2DP sink."
            EndpointType.BLUETOOTH_LE_AUDIO -> "LE Audio device. System may support Auracast/multi-output depending on OEM."
            EndpointType.WIRED_HEADSET, EndpointType.USB_AUDIO -> "Wired output; typically lowest latency."
            EndpointType.SPEAKER -> "Built-in speaker."
            EndpointType.UNKNOWN -> "Output type not fully classified."
        }
        return AudioEndpoint(
            id = "type:$type:addr:${address ?: id}",
            name = name,
            type = type,
            isActive = active,
            isDefault = active,
            supportsLowLatency = type == EndpointType.WIRED_HEADSET || type == EndpointType.USB_AUDIO,
            note = note,
        )
    }

    private fun classifyType(device: AudioDeviceInfo): EndpointType = when (device.type) {
        AudioDeviceInfo.TYPE_BLUETOOTH_A2DP -> EndpointType.BLUETOOTH_A2DP
        AudioDeviceInfo.TYPE_BLE_HEADSET, AudioDeviceInfo.TYPE_BLE_SPEAKER, AudioDeviceInfo.TYPE_BLE_BROADCAST -> EndpointType.BLUETOOTH_LE_AUDIO
        AudioDeviceInfo.TYPE_WIRED_HEADPHONES, AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_LINE_ANALOG, AudioDeviceInfo.TYPE_LINE_DIGITAL -> EndpointType.WIRED_HEADSET
        AudioDeviceInfo.TYPE_USB_DEVICE, AudioDeviceInfo.TYPE_USB_HEADSET, AudioDeviceInfo.TYPE_USB_ACCESSORY -> EndpointType.USB_AUDIO
        AudioDeviceInfo.TYPE_BUILTIN_SPEAKER, AudioDeviceInfo.TYPE_BUILTIN_SPEAKER_SAFE -> EndpointType.SPEAKER
        else -> EndpointType.UNKNOWN
    }

    private fun isRelevantOutput(device: AudioDeviceInfo): Boolean = when (classifyType(device)) {
        EndpointType.BLUETOOTH_A2DP, EndpointType.BLUETOOTH_LE_AUDIO, EndpointType.WIRED_HEADSET,
        EndpointType.USB_AUDIO, EndpointType.SPEAKER -> true
        EndpointType.UNKNOWN -> device.type != AudioDeviceInfo.TYPE_TELEPHONY && device.type != AudioDeviceInfo.TYPE_REMOTE_SUBMIX
    }

    private fun isActiveOutput(device: AudioDeviceInfo): Boolean {
        // AudioDeviceInfo has no universal "isActive" before API 31; use route heuristics.
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            // On S+ we can compare against communication/media device sets indirectly via getDevices; mark sink as active best-effort.
            // Use AudioManager.getCommunicationDevice/getMedia output not directly exposed; fall back to default selection.
            device.id == audioManager.getDevices(AudioManager.GET_DEVICES_OUTPUTS).firstOrNull { isPreferredRoute(it) }?.id
        } else {
            isPreferredRoute(device)
        }
    }

    private fun isPreferredRoute(device: AudioDeviceInfo): Boolean {
        // Best-effort: Bluetooth/wired are preferred over speaker when present.
        return when (device.type) {
            AudioDeviceInfo.TYPE_BLUETOOTH_A2DP,
            AudioDeviceInfo.TYPE_BLE_HEADSET, AudioDeviceInfo.TYPE_BLE_SPEAKER, AudioDeviceInfo.TYPE_BLE_BROADCAST,
            AudioDeviceInfo.TYPE_USB_HEADSET, AudioDeviceInfo.TYPE_USB_DEVICE,
            AudioDeviceInfo.TYPE_WIRED_HEADSET, AudioDeviceInfo.TYPE_WIRED_HEADPHONES -> true
            else -> false
        }
    }

    private fun List<AudioEndpoint>.firstOrDefault(): AudioEndpoint? =
        firstOrNull { it.type != EndpointType.SPEAKER } ?: firstOrNull()
}
