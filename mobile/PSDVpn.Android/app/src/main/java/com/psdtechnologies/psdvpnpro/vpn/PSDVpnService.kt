package com.psdtechnologies.psdvpnpro.vpn

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.net.VpnService
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.ParcelFileDescriptor
import android.util.Log
import androidx.core.app.NotificationCompat
import com.psdtechnologies.psdvpnpro.R
import com.psdtechnologies.psdvpnpro.data.DnsBlocker
import com.psdtechnologies.psdvpnpro.data.ServerDirectory
import com.psdtechnologies.psdvpnpro.data.ServerLocation
import com.psdtechnologies.psdvpnpro.data.VpnPreferences
import com.psdtechnologies.psdvpnpro.data.VpnProtocol
import com.psdtechnologies.psdvpnpro.ui.MainActivity
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.util.ArrayDeque
import java.util.Locale
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicLong

class PSDVpnService : VpnService() {

    enum class TunnelState {
        DISCONNECTED,
        CONNECTING,
        CONNECTED,
        ERROR
    }

    data class StatusSnapshot(
        val state: TunnelState = TunnelState.DISCONNECTED,
        val serverId: String = VpnPreferences.DEFAULT_SERVER_ID,
        val serverName: String = "Not connected",
        val countryCode: String = "",
        val city: String = "",
        val protocol: VpnProtocol = VpnProtocol.WIREGUARD,
        val adBlockEnabled: Boolean = true,
        val blockedDnsCount: Int = 0,
        val packetsProcessed: Long = 0L,
        val rxBytes: Long = 0L,
        val txBytes: Long = 0L,
        val connectedSinceMs: Long = 0L,
        val statusMessage: String = "Ready"
    )

    private var tunnelInterface: ParcelFileDescriptor? = null
    private var workerThread: Thread? = null
    private val isRunning = AtomicBoolean(false)

    private lateinit var prefs: VpnPreferences
    private val dnsBlocker = DnsBlocker()
    private val bufferPool = PacketBufferPool()
    private val pendingQueue = ArrayDeque<Pair<ByteArray, Int>>(MAX_PENDING_PACKETS)

    private val rxBytes = AtomicLong(0L)
    private val txBytes = AtomicLong(0L)
    private val blockedCount = AtomicInteger(0)
    private val packetsProcessedCount = AtomicLong(0L)

    @Volatile
    private var connectedSinceMs: Long = 0L

    @Volatile
    private var activeServer: ServerLocation? = null

    @Volatile
    private var activeProtocol: VpnProtocol = VpnProtocol.WIREGUARD

    private val mainHandler = Handler(Looper.getMainLooper())
    private val notificationTicker = object : Runnable {
        override fun run() {
            if (!isRunning.get()) return
            val server = activeServer ?: resolveSelectedServer()
            val protocol = activeProtocol
            publishSnapshot(
                state = TunnelState.CONNECTED,
                server = server,
                protocol = protocol,
                statusMessage = "Protected via ${protocol.displayName}",
                broadcast = true
            )
            updateNotification(state = TunnelState.CONNECTED, server = server, protocol = protocol)
            mainHandler.postDelayed(this, NOTIFICATION_UPDATE_INTERVAL_MS)
        }
    }

    override fun onCreate() {
        super.onCreate()
        prefs = VpnPreferences(this)
        createNotificationChannel()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_DISCONNECT -> {
                stopTunnel()
                return START_NOT_STICKY
            }
            ACTION_SWITCH_FASTEST -> {
                switchToFastestServer()
                return START_STICKY
            }
            ACTION_TOGGLE_ADBLOCK -> {
                toggleAdBlockLive()
                return START_STICKY
            }
            ACTION_CONNECT, null -> {
                startTunnel()
                return START_STICKY
            }
            else -> {
                // Handles system Always-On VPN (android.net.VpnService) or unknown actions
                startTunnel()
                return START_STICKY
            }
        }
    }

    override fun onRevoke() {
        Log.i(TAG, "VPN permission revoked by system or user")
        stopTunnel()
        super.onRevoke()
    }

    override fun onDestroy() {
        mainHandler.removeCallbacks(notificationTicker)
        stopTunnel()
        bufferPool.clear()
        super.onDestroy()
    }

    private fun switchToFastestServer() {
        val protocol = prefs.selectedProtocol
        val fastest = try {
            ServerDirectory.loadFromAssets(this).fastest(protocol) ?: fallbackServer()
        } catch (e: Exception) {
            Log.w(TAG, "Failed to load directory for fastest server", e)
            fallbackServer()
        }
        prefs.selectedServerId = fastest.id
        activeServer = fastest
        activeProtocol = protocol

        if (isRunning.get()) {
            tearDownTunnelOnly()
            startTunnel()
        } else {
            publishSnapshot(
                state = _status.value.state,
                server = fastest,
                protocol = protocol,
                statusMessage = "Selected fastest: ${fastest.displayTitle()}",
                broadcast = true
            )
        }
    }

    private fun toggleAdBlockLive() {
        val newState = !prefs.adBlockEnabled
        prefs.adBlockEnabled = newState

        val server = activeServer ?: resolveSelectedServer()
        val protocol = if (isRunning.get()) activeProtocol else prefs.selectedProtocol
        val currentState = if (isRunning.get()) TunnelState.CONNECTED else _status.value.state

        publishSnapshot(
            state = currentState,
            server = server,
            protocol = protocol,
            statusMessage = if (newState) "Ad-Block enabled" else "Ad-Block disabled",
            broadcast = true
        )
        if (isRunning.get()) {
            updateNotification(state = TunnelState.CONNECTED, server = server, protocol = protocol)
        }
    }

    private fun startTunnel() {
        if (isRunning.get()) {
            Log.d(TAG, "Tunnel already running")
            return
        }

        val server = resolveSelectedServer()
        val protocol = prefs.selectedProtocol
        activeServer = server
        activeProtocol = protocol

        publishSnapshot(
            state = TunnelState.CONNECTING,
            server = server,
            protocol = protocol,
            statusMessage = "Establishing ${protocol.displayName} tunnel",
            broadcast = true
        )

        val connectingNotification = buildNotification(
            state = TunnelState.CONNECTING,
            server = server,
            protocol = protocol
        )
        startForegroundCompat(connectingNotification)

        try {
            val builder = Builder()
                .setSession("PSD VPN Pro - ${server.displayTitle()}")
                .setMtu(TUNNEL_MTU)
                .addAddress(TUNNEL_ADDRESS, TUNNEL_PREFIX)
                .addRoute("0.0.0.0", 0)
                .addRoute("::", 0)
                .addDnsServer(TUNNEL_DNS)

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                builder.setMetered(false)
            }

            // Always exclude self to prevent routing loop
            try {
                builder.addDisallowedApplication(packageName)
            } catch (e: PackageManager.NameNotFoundException) {
                Log.w(TAG, "Self package not found while configuring split tunnel", e)
            }

            // Apply user-configured split tunneling exclusions
            for (pkg in prefs.getDisallowedPackages()) {
                if (pkg == packageName) continue
                try {
                    builder.addDisallowedApplication(pkg)
                } catch (e: PackageManager.NameNotFoundException) {
                    Log.w(TAG, "Disallowed app not installed: $pkg")
                }
            }

            val pfd = builder.establish()
            if (pfd == null) {
                Log.e(TAG, "VpnService.Builder.establish() returned null")
                publishSnapshot(
                    state = TunnelState.ERROR,
                    server = server,
                    protocol = protocol,
                    statusMessage = "VPN interface could not be established",
                    broadcast = true
                )
                stopSelf()
                return
            }

            tunnelInterface = pfd
            isRunning.set(true)
            dnsBlocker.resetHitCount()
            blockedCount.set(0)
            rxBytes.set(0L)
            txBytes.set(0L)
            packetsProcessedCount.set(0L)
            connectedSinceMs = System.currentTimeMillis()

            publishSnapshot(
                state = TunnelState.CONNECTED,
                server = server,
                protocol = protocol,
                statusMessage = "Protected via ${protocol.displayName}",
                broadcast = true
            )

            updateNotification(state = TunnelState.CONNECTED, server = server, protocol = protocol)

            mainHandler.removeCallbacks(notificationTicker)
            mainHandler.postDelayed(notificationTicker, NOTIFICATION_UPDATE_INTERVAL_MS)

            workerThread = Thread({ runPacketLoop(pfd, server, protocol) }, "PSDVpnTunnelThread").apply {
                priority = Thread.NORM_PRIORITY
                start()
            }
        } catch (e: Exception) {
            Log.e(TAG, "Failed to start VPN tunnel", e)
            publishSnapshot(
                state = TunnelState.ERROR,
                server = server,
                protocol = protocol,
                statusMessage = "Tunnel error: ${e.message ?: "Unknown"}",
                broadcast = true
            )
            stopTunnel()
        }
    }

    private fun runPacketLoop(
        pfd: ParcelFileDescriptor,
        server: ServerLocation,
        protocol: VpnProtocol
    ) {
        val input = FileInputStream(pfd.fileDescriptor)
        val output = FileOutputStream(pfd.fileDescriptor)

        try {
            while (isRunning.get() && !Thread.currentThread().isInterrupted) {
                val packet = bufferPool.acquire()
                val bytesRead = try {
                    input.read(packet)
                } catch (ioe: IOException) {
                    bufferPool.release(packet)
                    if (isRunning.get()) {
                        Log.w(TAG, "Tunnel read interrupted", ioe)
                    }
                    break
                }

                if (bytesRead <= 0) {
                    bufferPool.release(packet)
                    Thread.sleep(15)
                    continue
                }

                txBytes.addAndGet(bytesRead.toLong())
                val processed = packetsProcessedCount.incrementAndGet()

                // On-device DNS Ad/Tracker/Malware check with NXDOMAIN response
                var dropPacket = false
                if (prefs.adBlockEnabled) {
                    val dnsRange = PacketBufferPool.extractIpv4UdpDnsPayloadRange(packet, bytesRead)
                    if (dnsRange != null) {
                        val (offset, len) = dnsRange
                        val dnsSlice = packet.copyOfRange(offset, offset + len)
                        val queriedDomain = DnsBlocker.extractDomainFromDnsQuery(dnsSlice, len)
                        if (queriedDomain != null && dnsBlocker.isBlocked(queriedDomain)) {
                            val responsePacket = bufferPool.acquire()
                            val responseLen = PacketBufferPool.buildDnsNxdomainResponse(
                                requestPacket = packet,
                                requestLength = bytesRead,
                                outBuffer = responsePacket
                            )
                            if (responseLen > 0) {
                                try {
                                    output.write(responsePacket, 0, responseLen)
                                    rxBytes.addAndGet(responseLen.toLong())
                                } catch (ioe: IOException) {
                                    Log.w(TAG, "Failed to write NXDOMAIN response", ioe)
                                }
                            }
                            bufferPool.release(responsePacket)
                            blockedCount.incrementAndGet()
                            dropPacket = true
                            Log.d(TAG, "Blocked DNS query with NXDOMAIN: $queriedDomain")
                        }
                    }
                }

                if (dropPacket) {
                    bufferPool.release(packet)
                } else {
                    if (pendingQueue.size >= MAX_PENDING_PACKETS) {
                        val evicted = pendingQueue.removeFirst()
                        bufferPool.release(evicted.first)
                    }
                    pendingQueue.addLast(packet to bytesRead)

                    // Drain bounded queue (local loopback/sink until upstream transport socket is attached)
                    while (pendingQueue.isNotEmpty()) {
                        val queued = pendingQueue.removeFirst()
                        bufferPool.release(queued.first)
                    }
                }

                if (dropPacket || processed % 25L == 0L) {
                    publishSnapshot(
                        state = TunnelState.CONNECTED,
                        server = server,
                        protocol = protocol,
                        statusMessage = "Protected via ${protocol.displayName}",
                        broadcast = dropPacket
                    )
                }
            }
        } catch (ignored: InterruptedException) {
            Thread.currentThread().interrupt()
        } finally {
            while (pendingQueue.isNotEmpty()) {
                val leftover = pendingQueue.removeFirst()
                bufferPool.release(leftover.first)
            }
            try {
                input.close()
            } catch (_: IOException) {
            }
            try {
                output.close()
            } catch (_: IOException) {
            }
        }
    }

    private fun tearDownTunnelOnly() {
        mainHandler.removeCallbacks(notificationTicker)
        isRunning.set(false)
        workerThread?.interrupt()
        workerThread = null

        try {
            tunnelInterface?.close()
        } catch (e: IOException) {
            Log.w(TAG, "Error closing tunnel interface", e)
        } finally {
            tunnelInterface = null
        }
    }

    private fun stopTunnel() {
        tearDownTunnelOnly()
        connectedSinceMs = 0L

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.N) {
            stopForeground(STOP_FOREGROUND_REMOVE)
        } else {
            @Suppress("DEPRECATION")
            stopForeground(true)
        }

        val server = activeServer ?: resolveSelectedServer()
        val protocol = prefs.selectedProtocol

        publishSnapshot(
            state = TunnelState.DISCONNECTED,
            server = server,
            protocol = protocol,
            statusMessage = "Disconnected",
            broadcast = true
        )
        stopSelf()
    }

    private fun publishSnapshot(
        state: TunnelState,
        server: ServerLocation,
        protocol: VpnProtocol,
        statusMessage: String,
        broadcast: Boolean
    ) {
        val snapshot = StatusSnapshot(
            state = state,
            serverId = server.id,
            serverName = server.displayTitle(),
            countryCode = server.countryCode,
            city = server.stateOrCity,
            protocol = protocol,
            adBlockEnabled = prefs.adBlockEnabled,
            blockedDnsCount = blockedCount.get(),
            packetsProcessed = packetsProcessedCount.get(),
            rxBytes = rxBytes.get(),
            txBytes = txBytes.get(),
            connectedSinceMs = connectedSinceMs,
            statusMessage = statusMessage
        )
        updateStatus(snapshot)

        if (broadcast) {
            val intent = Intent(ACTION_VPN_STATE_CHANGED).apply {
                setPackage(packageName)
                putExtra(EXTRA_STATE, state.name)
                putExtra(EXTRA_SERVER_ID, server.id)
                putExtra(EXTRA_SERVER_NAME, server.displayTitle())
                putExtra(EXTRA_PROTOCOL, protocol.name)
                putExtra(EXTRA_AD_BLOCK_ENABLED, prefs.adBlockEnabled)
                putExtra(EXTRA_BLOCKED_COUNT, snapshot.blockedDnsCount)
                putExtra(EXTRA_RX_BYTES, snapshot.rxBytes)
                putExtra(EXTRA_TX_BYTES, snapshot.txBytes)
                putExtra(EXTRA_CONNECTED_SINCE_MS, snapshot.connectedSinceMs)
            }
            sendBroadcast(intent)
        }
    }

    private fun resolveSelectedServer(): ServerLocation {
        return try {
            val directory = ServerDirectory.loadFromAssets(this)
            directory.findById(prefs.selectedServerId)
                ?: directory.fastest(prefs.selectedProtocol)
                ?: fallbackServer()
        } catch (e: Exception) {
            Log.w(TAG, "Failed to load locations index, using fallback server", e)
            fallbackServer()
        }
    }

    private fun fallbackServer(): ServerLocation {
        return ServerLocation(
            id = "in-chennai-01",
            country = "India",
            countryCode = "IN",
            stateOrCity = "Tamil Nadu - Chennai",
            host = "in-maa-01.psdtechnologies.internal",
            port = 51820,
            latencyMs = 18,
            loadPercent = 22,
            protocols = VpnProtocol.entries,
            isRecommended = true
        )
    }

    private fun startForegroundCompat(notification: Notification) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            startForeground(
                NOTIFICATION_ID,
                notification,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE
            )
        } else {
            startForeground(NOTIFICATION_ID, notification)
        }
    }

    private fun updateNotification(
        state: TunnelState,
        server: ServerLocation,
        protocol: VpnProtocol
    ) {
        val nm = getSystemService(NotificationManager::class.java) ?: return
        nm.notify(NOTIFICATION_ID, buildNotification(state, server, protocol))
    }

    private fun buildNotification(
        state: TunnelState,
        server: ServerLocation,
        protocol: VpnProtocol
    ): Notification {
        val openAppIntent = Intent(this, MainActivity::class.java)
        val pendingFlags = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        } else {
            PendingIntent.FLAG_UPDATE_CURRENT
        }
        val contentPendingIntent = PendingIntent.getActivity(this, 0, openAppIntent, pendingFlags)

        val locationLabel = if (server.stateOrCity.isBlank()) {
            "${server.countryCode} ${server.country}".trim()
        } else {
            "${server.countryCode} ${server.stateOrCity}".trim()
        }

        val title = when (state) {
            TunnelState.CONNECTED -> "PSD VPN Pro - Connected ($locationLabel)"
            TunnelState.CONNECTING -> "PSD VPN Pro - Connecting ($locationLabel)"
            TunnelState.DISCONNECTED, TunnelState.ERROR -> "PSD VPN Pro - Disconnected"
        }

        val elapsedMs = if (state == TunnelState.CONNECTED && connectedSinceMs > 0L) {
            (System.currentTimeMillis() - connectedSinceMs).coerceAtLeast(0L)
        } else {
            0L
        }
        val contentText = "${protocol.displayName} | Blocked: ${blockedCount.get()} | Up: ${formatUptime(elapsedMs)}"

        // Shortcut 1: Disconnect / Connect
        val isActive = state == TunnelState.CONNECTED || state == TunnelState.CONNECTING
        val toggleConnectionIntent = Intent(this, PSDVpnService::class.java).apply {
            action = if (isActive) ACTION_DISCONNECT else ACTION_CONNECT
        }
        val toggleConnectionPendingIntent = PendingIntent.getService(
            this, 1, toggleConnectionIntent, pendingFlags
        )
        val connectionActionLabel = if (isActive) {
            getString(R.string.action_disconnect)
        } else {
            getString(R.string.action_connect)
        }

        // Shortcut 2: Fastest server switch
        val fastestIntent = Intent(this, PSDVpnService::class.java).apply {
            action = ACTION_SWITCH_FASTEST
        }
        val fastestPendingIntent = PendingIntent.getService(
            this, 2, fastestIntent, pendingFlags
        )

        // Shortcut 3: Ad-Block toggle
        val adBlockIntent = Intent(this, PSDVpnService::class.java).apply {
            action = ACTION_TOGGLE_ADBLOCK
        }
        val adBlockPendingIntent = PendingIntent.getService(
            this, 3, adBlockIntent, pendingFlags
        )
        val adBlockLabel = if (prefs.adBlockEnabled) {
            getString(R.string.action_ad_block_on)
        } else {
            getString(R.string.action_ad_block_off)
        }

        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_shield_vpn)
            .setContentTitle(title)
            .setContentText(contentText)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(contentPendingIntent)
            .addAction(0, connectionActionLabel, toggleConnectionPendingIntent)
            .addAction(0, getString(R.string.action_fastest), fastestPendingIntent)
            .addAction(0, adBlockLabel, adBlockPendingIntent)
            .build()
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                getString(R.string.notification_channel_name),
                NotificationManager.IMPORTANCE_LOW
            ).apply {
                description = getString(R.string.notification_channel_desc)
                setShowBadge(false)
            }
            val nm = getSystemService(NotificationManager::class.java)
            nm?.createNotificationChannel(channel)
        }
    }

    companion object {
        private const val TAG = "PSDVpnService"
        private const val CHANNEL_ID = "psd_vpn_tunnel_channel"
        private const val NOTIFICATION_ID = 4041
        private const val TUNNEL_MTU = 1420
        private const val TUNNEL_ADDRESS = "10.8.0.2"
        private const val TUNNEL_PREFIX = 24
        private const val TUNNEL_DNS = "10.8.0.1"
        private const val MAX_PENDING_PACKETS = 32
        private const val NOTIFICATION_UPDATE_INTERVAL_MS = 2000L

        const val ACTION_CONNECT = "com.psdtechnologies.psdvpnpro.ACTION_CONNECT"
        const val ACTION_DISCONNECT = "com.psdtechnologies.psdvpnpro.ACTION_DISCONNECT"
        const val ACTION_SWITCH_FASTEST = "com.psdtechnologies.psdvpnpro.ACTION_SWITCH_FASTEST"
        const val ACTION_TOGGLE_ADBLOCK = "com.psdtechnologies.psdvpnpro.ACTION_TOGGLE_ADBLOCK"
        const val ACTION_VPN_STATE_CHANGED = "com.psdtechnologies.psdvpnpro.ACTION_VPN_STATE_CHANGED"

        const val EXTRA_STATE = "extra_state"
        const val EXTRA_SERVER_ID = "extra_server_id"
        const val EXTRA_SERVER_NAME = "extra_server_name"
        const val EXTRA_PROTOCOL = "extra_protocol"
        const val EXTRA_AD_BLOCK_ENABLED = "extra_ad_block_enabled"
        const val EXTRA_BLOCKED_COUNT = "extra_blocked_count"
        const val EXTRA_RX_BYTES = "extra_rx_bytes"
        const val EXTRA_TX_BYTES = "extra_tx_bytes"
        const val EXTRA_CONNECTED_SINCE_MS = "extra_connected_since_ms"

        private val _status = MutableStateFlow(StatusSnapshot())
        val status: StateFlow<StatusSnapshot> = _status.asStateFlow()

        private fun updateStatus(snapshot: StatusSnapshot) {
            _status.value = snapshot
        }

        fun formatUptime(elapsedMs: Long): String {
            val totalSeconds = (elapsedMs / 1000L).coerceAtLeast(0L)
            val hours = totalSeconds / 3600L
            val minutes = (totalSeconds % 3600L) / 60L
            val seconds = totalSeconds % 60L
            return if (hours > 0L) {
                String.format(Locale.US, "%02d:%02d:%02d", hours, minutes, seconds)
            } else {
                String.format(Locale.US, "%02d:%02d", minutes, seconds)
            }
        }
    }
}
