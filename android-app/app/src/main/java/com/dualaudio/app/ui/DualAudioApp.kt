package com.dualaudio.app.ui

import android.Manifest
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.content.pm.PackageManager
import android.os.Build
import android.os.IBinder
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import com.dualaudio.app.service.ReceiverForegroundService
import com.dualaudio.model.ReceiverTelemetry
import com.dualaudio.model.RoutingSnapshot
import com.dualaudio.routing.AudioDeviceManager
import com.dualaudio.streaming.DiscoveredHost
import com.dualaudio.streaming.NsdDiscovery
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun DualAudioApp() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val deviceManager = remember { AudioDeviceManager(context) }
    val discovery = remember { NsdDiscovery(context) }

    var routing by remember { mutableStateOf<RoutingSnapshot?>(null) }
    var hosts by remember { mutableStateOf(listOf<DiscoveredHost>()) }
    var hostText by remember { mutableStateOf("") }
    var controlPortText by remember { mutableStateOf("59110") }
    var dataPortText by remember { mutableStateOf("59111") }
    var manualOffsetMs by remember { mutableStateOf(0f) }
    var status by remember { mutableStateOf("Idle") }
    var telemetry by remember { mutableStateOf(ReceiverTelemetry()) }
    var service by remember { mutableStateOf<ReceiverForegroundService?>(null) }

    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { }

    fun requiredPermissions(): Array<String> = buildList {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) add(Manifest.permission.BLUETOOTH_CONNECT)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) add(Manifest.permission.POST_NOTIFICATIONS)
    }.toTypedArray()

    LaunchedEffect(Unit) {
        val missing = requiredPermissions().filter { ContextCompat.checkSelfPermission(context, it) != PackageManager.PERMISSION_GRANTED }
        if (missing.isNotEmpty()) permissionLauncher.launch(missing.toTypedArray())
    }

    DisposableEffect(Unit) {
        val conn = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName?, binder: IBinder?) {
                val b = binder as ReceiverForegroundService.LocalBinder
                service = b.service
            }
            override fun onServiceDisconnected(name: ComponentName?) { service = null }
        }
        context.bindService(Intent(context, ReceiverForegroundService::class.java), conn, Context.BIND_AUTO_CREATE)
        onDispose { context.unbindService(conn) }
    }

    LaunchedEffect(service) {
        val s = service ?: return@LaunchedEffect
        launch { s.state.collect { status = it } }
        launch { s.telemetry.collect { telemetry = it } }
    }

    LaunchedEffect(Unit) {
        deviceManager.observe().collect { routing = it }
    }

    fun refreshRouting() { routing = deviceManager.snapshot() }

    fun startDiscovery() {
        hosts = emptyList()
        scope.launch {
            discovery.discover().collect { found ->
                hosts = (hosts + found).distinctBy { "${it.host}:${it.controlPort}" }
                if (hostText.isBlank()) {
                    hostText = found.host
                    controlPortText = found.controlPort.toString()
                    dataPortText = found.dataPort.toString()
                }
            }
        }
    }

    fun startReceiver() {
        val host = hostText.trim()
        val controlPort = controlPortText.toIntOrNull() ?: 59110
        val dataPort = dataPortText.toIntOrNull() ?: 59111
        val intent = ReceiverForegroundService.startIntent(context, host, controlPort, dataPort, 120)
        ContextCompat.startForegroundService(context, intent)
        context.bindService(Intent(context, ReceiverForegroundService::class.java), object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName?, binder: IBinder?) {
                val s = (binder as ReceiverForegroundService.LocalBinder).service
                service = s
            }
            override fun onServiceDisconnected(name: ComponentName?) {}
        }, Context.BIND_AUTO_CREATE)
    }

    fun stopReceiver() {
        context.startService(ReceiverForegroundService.stopIntent(context))
        service?.stopReceiver()
    }

    Scaffold(topBar = { TopAppBar(title = { Text("DualAudio Receiver") }) }) { padding ->
        Column(
            modifier = Modifier.fillMaxSize().padding(padding).padding(16.dp).verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Card(modifier = Modifier.fillMaxWidth()) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Pairing / Discovery", style = MaterialTheme.typography.titleMedium)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Button(onClick = { startDiscovery() }) { Text("Discover Windows host") }
                        OutlinedButton(onClick = { refreshRouting() }) { Text("Refresh outputs") }
                    }
                    OutlinedTextField(value = hostText, onValueChange = { hostText = it }, label = { Text("Host (Windows IP)") }, modifier = Modifier.fillMaxWidth())
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedTextField(value = controlPortText, onValueChange = { controlPortText = it }, label = { Text("Control port") }, modifier = Modifier.weight(1f))
                        OutlinedTextField(value = dataPortText, onValueChange = { dataPortText = it }, label = { Text("Data port") }, modifier = Modifier.weight(1f))
                    }
                    if (hosts.isNotEmpty()) {
                        Text("Discovered:", style = MaterialTheme.typography.labelLarge)
                        hosts.forEach { h ->
                            OutlinedButton(onClick = {
                                hostText = h.host; controlPortText = h.controlPort.toString(); dataPortText = h.dataPort.toString()
                            }, modifier = Modifier.fillMaxWidth()) {
                                Text("${h.name} — ${h.host}:${h.controlPort}")
                            }
                        }
                    }
                }
            }

            Card(modifier = Modifier.fillMaxWidth()) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Active output / routing", style = MaterialTheme.typography.titleMedium)
                    val snap = routing
                    if (snap == null) {
                        Text("Loading outputs...")
                    } else {
                        Text("Active: ${snap.activeOutput?.name ?: "None"} (${snap.activeOutput?.type?.label ?: "unknown"})")
                        Text(snap.recommendation, style = MaterialTheme.typography.bodySmall)
                        Text("Dual-audio: ${snap.dualAudioStatus.reason}", style = MaterialTheme.typography.bodySmall)
                        OutlinedButton(onClick = {
                            runCatching { context.startActivity(deviceManager.buildMediaOutputSettingsIntent()) }
                        }) { Text("Open media output / Bluetooth settings") }
                        Spacer(Modifier.height(4.dp))
                        snap.outputs.forEach { o ->
                            Text("• ${o.name} [${o.type.label}]${if (o.isActive) " (active)" else ""}")
                        }
                    }
                }
            }

            Card(modifier = Modifier.fillMaxWidth()) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("Receiver", style = MaterialTheme.typography.titleMedium)
                    Text("Status: $status")
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Button(onClick = { startReceiver() }) { Text("Start receiver") }
                        OutlinedButton(onClick = { stopReceiver() }) { Text("Stop") }
                    }
                    Text("Manual latency/sync offset: ${manualOffsetMs.toInt()} ms (positive = more buffer / later playback)")
                    Slider(value = manualOffsetMs, onValueChange = {
                        manualOffsetMs = it
                        service?.setManualOffsetMs(it.toInt())
                    }, valueRange = -500f..500f)
                }
            }

            Card(modifier = Modifier.fillMaxWidth()) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text("Live telemetry", style = MaterialTheme.typography.titleMedium)
                    Text("Queue depth: ${"%.1f".format(telemetry.queueDepthMs)} ms (target ${telemetry.bufferTargetMs} ms)")
                    Text("Drift: ${"%+.2f".format(telemetry.driftPpm)} ppm  |  Playback ratio: ${"%.6f".format(telemetry.playbackRatio)}x")
                    Text("Clock offset: ${"%+.2f".format(telemetry.clockOffsetMs)} ms  |  Jitter: ${"%.2f".format(telemetry.jitterMs)} ms")
                    Text("Underruns: ${telemetry.underruns}  |  Packets: ${telemetry.packetsReceived} rx / ${telemetry.packetsLost} lost")
                }
            }
        }
    }
}
