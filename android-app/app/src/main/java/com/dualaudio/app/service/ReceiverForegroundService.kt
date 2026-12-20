package com.dualaudio.app.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.os.Binder
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import com.dualaudio.app.MainActivity
import com.dualaudio.audio.NativeAudioEngineBridge
import com.dualaudio.model.ReceiverTelemetry
import com.dualaudio.model.StreamConfig
import com.dualaudio.streaming.ReceiverSession
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

class ReceiverForegroundService : Service() {
    inner class LocalBinder : Binder() { val service: ReceiverForegroundService get() = this@ReceiverForegroundService }

    private val binder = LocalBinder()
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val engine = NativeAudioEngineBridge()
    private var session: ReceiverSession? = null
    private var telemetryJob: Job? = null

    private val _state = MutableStateFlow("Idle")
    val state: StateFlow<String> = _state

    private val _telemetry = MutableStateFlow(ReceiverTelemetry())
    val telemetry: StateFlow<ReceiverTelemetry> = _telemetry

    override fun onBind(intent: Intent?): IBinder = binder

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        ensureChannel()
        startForeground(NOTIF_ID, buildNotification("DualAudio receiver ready"))
        when (intent?.action) {
            ACTION_START -> {
                val config = StreamConfig(
                    host = intent.getStringExtra(EXTRA_HOST).orEmpty(),
                    controlPort = intent.getIntExtra(EXTRA_CONTROL_PORT, 59110),
                    dataPort = intent.getIntExtra(EXTRA_DATA_PORT, 59111),
                    targetLatencyMs = intent.getIntExtra(EXTRA_TARGET_LATENCY_MS, 120),
                )
                startReceiver(config)
            }
            ACTION_STOP -> stopReceiver()
        }
        return START_STICKY
    }

    fun startReceiver(config: StreamConfig) {
        if (config.host.isBlank()) {
            _state.value = "Host is required"
            return
        }
        serviceScope.launch {
            stopReceiverInternal()
            val s = ReceiverSession(engine, config)
            session = s
            launch { s.state.collect { _state.value = it; updateNotification(it) } }
            launch { s.telemetry.collect { _telemetry.value = it } }
            telemetryJob = launch {
                while (isActive) {
                    s.updateTelemetry()
                    delay(500)
                }
            }
            runCatching { s.start() }.onFailure { _state.value = "Start failed: ${it.message}" }
        }
    }

    fun stopReceiver() {
        serviceScope.launch { stopReceiverInternal() }
    }

    fun setManualOffsetMs(ms: Int) {
        session?.setManualOffsetMs(ms)
    }

    private suspend fun stopReceiverInternal() {
        telemetryJob?.cancel()
        telemetryJob = null
        session?.stop()
        session = null
        _state.value = "Stopped"
        updateNotification("Stopped")
    }

    private fun ensureChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val mgr = getSystemService(NotificationManager::class.java)
            val channel = NotificationChannel(CHANNEL_ID, "DualAudio Receiver", NotificationManager.IMPORTANCE_LOW)
            channel.description = "LAN audio receiver playback"
            mgr.createNotificationChannel(channel)
        }
    }

    private fun buildNotification(text: String): Notification {
        val openIntent = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val stopIntent = PendingIntent.getService(this, 1, Intent(this, ReceiverForegroundService::class.java).setAction(ACTION_STOP), PendingIntent.FLAG_IMMUTABLE)
        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setContentTitle("DualAudio Receiver")
            .setContentText(text)
            .setSmallIcon(android.R.drawable.ic_media_play)
            .setContentIntent(openIntent)
            .addAction(android.R.drawable.ic_media_pause, "Stop", stopIntent)
            .setOngoing(true)
            .build()
    }

    private fun updateNotification(text: String) {
        val mgr = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        mgr.notify(NOTIF_ID, buildNotification(text))
    }

    override fun onDestroy() {
        serviceScope.launch { stopReceiverInternal() }
        serviceScope.cancel()
        super.onDestroy()
    }

    companion object {
        const val CHANNEL_ID = "dualaudio_receiver"
        const val NOTIF_ID = 1001
        const val ACTION_START = "com.dualaudio.app.action.START"
        const val ACTION_STOP = "com.dualaudio.app.action.STOP"
        const val EXTRA_HOST = "host"
        const val EXTRA_CONTROL_PORT = "control_port"
        const val EXTRA_DATA_PORT = "data_port"
        const val EXTRA_TARGET_LATENCY_MS = "target_latency_ms"

        fun startIntent(context: Context, host: String, controlPort: Int, dataPort: Int, targetLatencyMs: Int): Intent =
            Intent(context, ReceiverForegroundService::class.java).apply {
                action = ACTION_START
                putExtra(EXTRA_HOST, host)
                putExtra(EXTRA_CONTROL_PORT, controlPort)
                putExtra(EXTRA_DATA_PORT, dataPort)
                putExtra(EXTRA_TARGET_LATENCY_MS, targetLatencyMs)
            }

        fun stopIntent(context: Context): Intent = Intent(context, ReceiverForegroundService::class.java).apply { action = ACTION_STOP }
    }
}
