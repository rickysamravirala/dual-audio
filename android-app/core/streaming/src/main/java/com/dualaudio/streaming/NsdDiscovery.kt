package com.dualaudio.streaming

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import com.dualaudio.model.StreamConfig
import kotlinx.coroutines.channels.awaitClose
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.callbackFlow
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlin.coroutines.resume

data class DiscoveredHost(
    val name: String,
    val host: String,
    val controlPort: Int,
    val dataPort: Int,
    val txt: Map<String, String> = emptyMap(),
)

class NsdDiscovery(private val context: Context) {
    private val nsdManager = context.getSystemService(Context.NSD_SERVICE) as NsdManager
    private val serviceType = "_dualaudio._udp."

    fun discover(): Flow<DiscoveredHost> = callbackFlow {
        val listener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(regType: String) {}
            override fun onServiceFound(serviceInfo: NsdServiceInfo) {
                nsdManager.resolveService(serviceInfo, object : NsdManager.ResolveListener {
                    override fun onServiceResolved(info: NsdServiceInfo) {
                        val host = info.host?.hostAddress ?: return
                        val attrs = info.attributes?.mapValues { it.value?.toString(Charsets.UTF_8).orEmpty() } ?: emptyMap()
                        val dataPort = attrs["data_port"]?.toIntOrNull() ?: info.port
                        trySend(DiscoveredHost(info.serviceName, host, info.port, dataPort, attrs))
                    }
                    override fun onResolveFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {}
                })
            }
            override fun onServiceLost(serviceInfo: NsdServiceInfo) {}
            override fun onDiscoveryStopped(serviceType: String) {}
            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) { close(); }
            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {}
        }
        nsdManager.discoverServices(serviceType, NsdManager.PROTOCOL_DNS_SD, listener)
        awaitClose { runCatching { nsdManager.stopServiceDiscovery(listener) } }
    }

    suspend fun resolveOnce(name: String): DiscoveredHost? = suspendCancellableCoroutine { cont ->
        val listener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(regType: String) {}
            override fun onServiceFound(serviceInfo: NsdServiceInfo) {
                if (serviceInfo.serviceName != name) return
                nsdManager.resolveService(serviceInfo, object : NsdManager.ResolveListener {
                    override fun onServiceResolved(info: NsdServiceInfo) {
                        val host = info.host?.hostAddress ?: return
                        val attrs = info.attributes?.mapValues { it.value?.toString(Charsets.UTF_8).orEmpty() } ?: emptyMap()
                        val dataPort = attrs["data_port"]?.toIntOrNull() ?: info.port
                        if (cont.isActive) cont.resume(DiscoveredHost(info.serviceName, host, info.port, dataPort, attrs))
                        runCatching { nsdManager.stopServiceDiscovery(this@apply as? NsdManager.DiscoveryListener ?: listener) }
                    }
                    override fun onResolveFailed(serviceInfo: NsdServiceInfo, errorCode: Int) {}
                })
            }
            override fun onServiceLost(serviceInfo: NsdServiceInfo) {}
            override fun onDiscoveryStopped(serviceType: String) {}
            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) { if (cont.isActive) cont.resume(null) }
            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {}
        }
        nsdManager.discoverServices(serviceType, NsdManager.PROTOCOL_DNS_SD, listener)
        cont.invokeOnCancellation { runCatching { nsdManager.stopServiceDiscovery(listener) } }
    }
}

fun DiscoveredHost.toStreamConfig(): StreamConfig = StreamConfig(
    host = host,
    controlPort = controlPort,
    dataPort = dataPort,
)
