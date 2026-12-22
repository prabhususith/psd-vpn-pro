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
import hev.htproxy.TProxyService
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.io.BufferedReader
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStreamReader
import java.net.InetSocketAddress
import java.net.Socket
import java.util.Locale
import java.util.concurrent.Executors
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
        val peakRxBps: Long = 0L,
        val peakTxBps: Long = 0L,
        val connectedSinceMs: Long = 0L,
        val statusMessage: String = "Ready"
    )

    private var tunnelInterface: ParcelFileDescriptor? = null
    private var torProcess: Process? = null
    private var torLogThread: Thread? = null
    private val tunnelExecutor = Executors.newSingleThreadExecutor()
    private val isRunning = AtomicBoolean(false)
    private val isStarting = AtomicBoolean(false)

    private lateinit var prefs: VpnPreferences
    private val dnsBlocker = DnsBlocker()

    private val rxBytes = AtomicLong(0L)
    private val txBytes = AtomicLong(0L)
    private val peakRxBps = AtomicLong(0L)
    private val peakTxBps = AtomicLong(0L)
    private val lastPollRxBytes = AtomicLong(0L)
    private val lastPollTxBytes = AtomicLong(0L)
    private val blockedCount = AtomicInteger(0)
    private val packetsProcessedCount = AtomicLong(0L)

    @Volatile
    private var connectedSinceMs: Long = 0L

    @Volatile
    private var lastRotationAtMs: Long = 0L

    @Volatile
    private var activeServer: ServerLocation? = null

    @Volatile
    private var activeProtocol: VpnProtocol = VpnProtocol.WIREGUARD

    private val mainHandler = Handler(Looper.getMainLooper())
    private val statsTicker = object : Runnable {
        override fun run() {
            if (!isRunning.get()) return
            if (!isTorAlive()) {
                Log.w(TAG, "Watchdog detected unexpected Tor exit; recovering tunnel")
                tearDownTunnelOnly()
                startTunnel()
                return
            }
            pollTProxyStats()
            val nowMs = System.currentTimeMillis()
            val rotateMins = prefs.autoRotateMinutes
            if (rotateMins > 0 && lastRotationAtMs > 0L && (nowMs - lastRotationAtMs) >= rotateMins * 60_000L) {
                lastRotationAtMs = nowMs
                rotateTorIdentity()
            }
            val autoOffMins = prefs.autoDisconnectMinutes
            if (autoOffMins > 0 && connectedSinceMs > 0L && (nowMs - connectedSinceMs) >= autoOffMins * 60_000L) {
                stopTunnel()
                return
            }
            val server = activeServer ?: resolveSelectedServer()
            val protocol = activeProtocol
            publishSnapshot(
                state = TunnelState.CONNECTED,
                server = server,
                protocol = protocol,
                statusMessage = "Protected via ${protocol.displayName} (Tor)",
                broadcast = true
            )
            updateNotification(
                state = TunnelState.CONNECTED,
                server = server,
                protocol = protocol,
                overrideText = null
            )
            mainHandler.postDelayed(this, STATS_POLL_INTERVAL_MS)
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
            ACTION_SWITCH_SERVER -> {
                switchToSelectedServer()
                return START_STICKY
            }
            ACTION_NEW_IDENTITY -> {
                rotateTorIdentity()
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
        mainHandler.removeCallbacks(statsTicker)
        stopTunnel()
        tunnelExecutor.shutdownNow()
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
        switchToServer(fastest, protocol, prefix = "Selected fastest")
    }

    private fun switchToSelectedServer() {
        val protocol = prefs.selectedProtocol
        val target = resolveSelectedServer()
        switchToServer(target, protocol, prefix = "Selected")
    }

    private fun switchToServer(target: ServerLocation, protocol: VpnProtocol, prefix: String) {
        prefs.selectedServerId = target.id
        activeServer = target
        activeProtocol = protocol

        if (isRunning.get() && isTorAlive()) {
            tunnelExecutor.execute {
                val exitNodes = resolveTorExitNodes(target)
                val hotSwitched = sendTorControlCommand(formatTorExitNodesCommand(exitNodes))
                if (hotSwitched) {
                    publishSnapshot(
                        state = TunnelState.CONNECTED,
                        server = target,
                        protocol = protocol,
                        statusMessage = "Hot-switched to ${target.displayTitle()}",
                        broadcast = true
                    )
                    updateNotification(
                        state = TunnelState.CONNECTED,
                        server = target,
                        protocol = protocol,
                        overrideText = null
                    )
                } else {
                    tearDownTunnelOnly()
                    startTunnel()
                }
            }
        } else if (isRunning.get() || isStarting.get()) {
            tearDownTunnelOnly()
            startTunnel()
        } else {
            publishSnapshot(
                state = _status.value.state,
                server = target,
                protocol = protocol,
                statusMessage = "$prefix: ${target.displayTitle()}",
                broadcast = true
            )
        }
    }

    private fun rotateTorIdentity() {
        val server = activeServer ?: resolveSelectedServer()
        val protocol = if (isRunning.get()) activeProtocol else prefs.selectedProtocol

        if (!isRunning.get() || !isTorAlive()) {
            publishSnapshot(
                state = _status.value.state,
                server = server,
                protocol = protocol,
                statusMessage = "Connect tunnel first to rotate identity",
                broadcast = true
            )
            return
        }

        tunnelExecutor.execute {
            val rotated = sendTorControlCommand(formatTorNewNymCommand())
            val msg = if (rotated) {
                "Rotated Tor identity (NEWNYM)"
            } else {
                "Identity rotation failed"
            }
            publishSnapshot(
                state = TunnelState.CONNECTED,
                server = server,
                protocol = protocol,
                statusMessage = msg,
                broadcast = true
            )
            updateNotification(
                state = TunnelState.CONNECTED,
                server = server,
                protocol = protocol,
                overrideText = if (rotated) "New Tor identity active" else null
            )
        }
    }

    private fun isTorAlive(): Boolean {
        val proc = torProcess ?: return false
        return try {
            proc.exitValue()
            false
        } catch (_: IllegalThreadStateException) {
            true
        }
    }

    private fun sendTorControlCommand(command: String): Boolean {
        return try {
            Socket().use { socket ->
                socket.connect(InetSocketAddress("127.0.0.1", TOR_CONTROL_PORT), TOR_CONTROL_TIMEOUT_MS)
                socket.soTimeout = TOR_CONTROL_TIMEOUT_MS
                val out = socket.getOutputStream()
                out.write(command.toByteArray(Charsets.US_ASCII))
                out.flush()

                val reader = BufferedReader(InputStreamReader(socket.getInputStream(), Charsets.US_ASCII))
                var allOk = false
                while (true) {
                    val line = reader.readLine() ?: break
                    if (line.startsWith("250")) {
                        allOk = true
                    } else if (line.startsWith("4") || line.startsWith("5")) {
                        allOk = false
                        break
                    }
                    if (line.startsWith("250 closing connection", ignoreCase = true)) {
                        break
                    }
                }
                allOk
            }
        } catch (e: Exception) {
            Log.w(TAG, "Tor ControlPort command failed", e)
            false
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
            updateNotification(state = TunnelState.CONNECTED, server = server, protocol = protocol, overrideText = null)
        }
    }

    private fun startTunnel() {
        if (isRunning.get() || !isStarting.compareAndSet(false, true)) {
            Log.d(TAG, "Tunnel already running or starting")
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
            statusMessage = "Bootstrapping Tor...",
            broadcast = true
        )

        val connectingNotification = buildNotification(
            state = TunnelState.CONNECTING,
            server = server,
            protocol = protocol,
            overrideText = "Bootstrapping Tor..."
        )
        startForegroundCompat(connectingNotification)

        tunnelExecutor.execute {
            try {
                // 1. Copy tor-data/geoip and geoip6 from assets to filesDir/tor-data/ if missing
                val torDataDir = File(filesDir, "tor-data").apply { mkdirs() }
                copyAssetIfMissing("tor-data/geoip", File(torDataDir, "geoip"))
                copyAssetIfMissing("tor-data/geoip6", File(torDataDir, "geoip6"))

                val torCacheDir = File(filesDir, "tor-cache").apply { mkdirs() }

                // 2. Write torrc
                val exitNodes = resolveTorExitNodes(server)

                val torrcFile = File(filesDir, "torrc")
                val torrcContent = buildString {
                    appendLine("SocksPort 127.0.0.1:$TOR_SOCKS_PORT")
                    appendLine("DNSPort 127.0.0.1:$TOR_DNS_PORT")
                    appendLine("ControlPort 127.0.0.1:$TOR_CONTROL_PORT")
                    appendLine("CookieAuthentication 0")
                    appendLine("UseMicrodescriptors 1")
                    if (prefs.ephemeralRamOnly) {
                        appendLine("AvoidDiskWrites 1")
                    }
                    appendLine("DataDirectory ${torCacheDir.absolutePath}")
                    appendLine("CircuitBuildTimeout 15")
                    appendLine("LearnCircuitBuildTimeout 0")
                    appendLine("UseEntryGuards 1")
                    appendLine("ExitNodes $exitNodes")
                    appendLine("StrictNodes 0")
                    appendLine("GeoIPFile ${File(torDataDir, "geoip").absolutePath}")
                    appendLine("GeoIPv6File ${File(torDataDir, "geoip6").absolutePath}")
                }
                torrcFile.writeText(torrcContent, Charsets.UTF_8)

                // 3. Start libTor.so and wait for Bootstrapped 100% (up to 60s)
                val torBinary = File(applicationInfo.nativeLibraryDir, "libTor.so")
                if (!torBinary.exists()) {
                    throw IOException("Tor binary not found at ${torBinary.absolutePath}")
                }
                if (!torBinary.canExecute()) {
                    torBinary.setExecutable(true)
                }

                val process = ProcessBuilder(torBinary.absolutePath, "-f", torrcFile.absolutePath)
                    .redirectErrorStream(true)
                    .start()
                torProcess = process

                val bootstrapped = waitForTorBootstrap(process, server, protocol)
                if (!bootstrapped || !isStarting.get()) {
                    throw IOException("Tor bootstrap timed out or was cancelled")
                }

                // 4. Establish VpnService.Builder
                val builder = Builder()
                    .setSession("PSD VPN Pro - ${server.displayTitle()}")
                    .setMtu(TUNNEL_MTU)
                    .addAddress(TUNNEL_ADDRESS, TUNNEL_PREFIX)
                    .addRoute("0.0.0.0", 0)
                    .addDnsServer(TUNNEL_DNS)

                if (prefs.ipv6GuardEnabled) {
                    builder.addRoute("::", 0)
                }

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
                    ?: throw IOException("VpnService.Builder.establish() returned null")
                tunnelInterface = pfd

                // 5. Write tproxy.yml and start hev-socks5-tunnel
                val tproxyFile = File(filesDir, "tproxy.yml")
                val tproxyConfig = """
                    tunnel:
                      name: tun0
                      mtu: $TUNNEL_MTU
                      multi-queue: false

                    socks5:
                      port: $TOR_SOCKS_PORT
                      address: 127.0.0.1
                      udp: 'udp'

                    misc:
                      task-stack-size: 16384
                      log-level: warn
                """.trimIndent()
                tproxyFile.writeText(tproxyConfig, Charsets.UTF_8)

                val started = TProxyService.TProxyStartService(tproxyFile.absolutePath, pfd.fd)
                if (!started) {
                    throw IOException("TProxyStartService failed")
                }

                isRunning.set(true)
                isStarting.set(false)
                dnsBlocker.resetHitCount()
                blockedCount.set(0)
                rxBytes.set(0L)
                txBytes.set(0L)
                packetsProcessedCount.set(0L)
                connectedSinceMs = System.currentTimeMillis()
            lastRotationAtMs = connectedSinceMs

                publishSnapshot(
                    state = TunnelState.CONNECTED,
                    server = server,
                    protocol = protocol,
                    statusMessage = "Protected via ${protocol.displayName} (Tor)",
                    broadcast = true
                )

                updateNotification(
                    state = TunnelState.CONNECTED,
                    server = server,
                    protocol = protocol,
                    overrideText = null
                )

                mainHandler.removeCallbacks(statsTicker)
                mainHandler.postDelayed(statsTicker, STATS_POLL_INTERVAL_MS)
            } catch (e: Exception) {
                Log.e(TAG, "Failed to start Tor VPN tunnel", e)
                isStarting.set(false)
                tearDownTunnelOnly()
                publishSnapshot(
                    state = TunnelState.ERROR,
                    server = server,
                    protocol = protocol,
                    statusMessage = "Tunnel error: ${e.message ?: "Unknown"}",
                    broadcast = true
                )
                stopSelf()
            }
        }
    }

    private fun waitForTorBootstrap(
        process: Process,
        server: ServerLocation,
        protocol: VpnProtocol
    ): Boolean {
        val reader = BufferedReader(InputStreamReader(process.inputStream, Charsets.UTF_8))
        val deadline = System.currentTimeMillis() + TOR_BOOTSTRAP_TIMEOUT_MS
        var bootstrapped = false
        val bootstrapRegex = Regex("""Bootstrapped (\d+)%""")

        while (System.currentTimeMillis() < deadline && isStarting.get()) {
            val line = try {
                if (reader.ready()) {
                    reader.readLine()
                } else {
                    try {
                        process.exitValue()
                        break
                    } catch (_: IllegalThreadStateException) {
                        Thread.sleep(100)
                        continue
                    }
                }
            } catch (_: IOException) {
                break
            } ?: break

            Log.d(TAG, "Tor: $line")
            val match = bootstrapRegex.find(line)
            if (match != null) {
                val pct = match.groupValues[1]
                val msg = "Bootstrapping Tor ($pct%)..."
                publishSnapshot(
                    state = TunnelState.CONNECTING,
                    server = server,
                    protocol = protocol,
                    statusMessage = msg,
                    broadcast = true
                )
                updateNotification(
                    state = TunnelState.CONNECTING,
                    server = server,
                    protocol = protocol,
                    overrideText = msg
                )
                if (pct == "100") {
                    bootstrapped = true
                    break
                }
            }
        }

        if (bootstrapped) {
            // Keep draining Tor stdout so the pipe buffer never fills up
            torLogThread = Thread({
                try {
                    while (isRunning.get() || isStarting.get()) {
                        val line = reader.readLine() ?: break
                        Log.v(TAG, "Tor: $line")
                    }
                } catch (_: IOException) {
                }
            }, "TorLogDrainThread").apply {
                isDaemon = true
                start()
            }
        } else {
            try {
                reader.close()
            } catch (_: IOException) {
            }
        }

        return bootstrapped
    }

    private fun copyAssetIfMissing(assetPath: String, destFile: File) {
        if (destFile.exists() && destFile.length() > 0L) return
        destFile.parentFile?.mkdirs()
        assets.open(assetPath).use { input ->
            FileOutputStream(destFile).use { output ->
                input.copyTo(output)
            }
        }
    }

    private fun pollTProxyStats() {
        try {
            val stats = TProxyService.TProxyGetStats()
            if (stats != null && stats.size >= 4) {
                val txPackets = stats[0].coerceAtLeast(0L)
                val tx = stats[1].coerceAtLeast(0L)
                val rxPackets = stats[2].coerceAtLeast(0L)
                val rx = stats[3].coerceAtLeast(0L)
                val prevTx = lastPollTxBytes.getAndSet(tx)
                val prevRx = lastPollRxBytes.getAndSet(rx)
                val deltaTxBps = ((tx - prevTx).coerceAtLeast(0L) * 8L) / 2L
                val deltaRxBps = ((rx - prevRx).coerceAtLeast(0L) * 8L) / 2L
                if (deltaTxBps > peakTxBps.get()) peakTxBps.set(deltaTxBps)
                if (deltaRxBps > peakRxBps.get()) peakRxBps.set(deltaRxBps)
                txBytes.set(tx)
                rxBytes.set(rx)
                packetsProcessedCount.set(txPackets + rxPackets)
            }
        } catch (e: Throwable) {
            Log.w(TAG, "Failed to poll TProxyGetStats", e)
        }
    }

    private fun tearDownTunnelOnly() {
        mainHandler.removeCallbacks(statsTicker)
        isRunning.set(false)
        isStarting.set(false)

        try {
            TProxyService.TProxyStopService()
        } catch (e: Throwable) {
            Log.w(TAG, "Error stopping TProxyService", e)
        }

        try {
            torProcess?.destroy()
        } catch (e: Exception) {
            Log.w(TAG, "Error destroying Tor process", e)
        } finally {
            torProcess = null
        }

        torLogThread?.interrupt()
        torLogThread = null

        try {
            tunnelInterface?.close()
        } catch (e: IOException) {
            Log.w(TAG, "Error closing tunnel interface", e)
        } finally {
            tunnelInterface = null
        }

        if (prefs.ephemeralRamOnly) {
            try {
                File(filesDir, "tor-cache").deleteRecursively()
            } catch (_: Exception) {
            }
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
            peakRxBps = peakRxBps.get(),
            peakTxBps = peakTxBps.get(),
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
            isRecommended = true,
            isVerifiedWorking = true,
            liveExitRelays = 1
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
        protocol: VpnProtocol,
        overrideText: String?
    ) {
        val nm = getSystemService(NotificationManager::class.java) ?: return
        nm.notify(NOTIFICATION_ID, buildNotification(state, server, protocol, overrideText))
    }

    private fun buildNotification(
        state: TunnelState,
        server: ServerLocation,
        protocol: VpnProtocol,
        overrideText: String?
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
        val contentText = overrideText
            ?: "${protocol.displayName} | RX ${formatBytes(rxBytes.get())} / TX ${formatBytes(txBytes.get())} | Up: ${formatUptime(elapsedMs)}"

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
        private const val TUNNEL_PREFIX = 30
        private const val TUNNEL_DNS = "10.8.0.1"
        private const val TOR_SOCKS_PORT = 19050
        private const val TOR_CONTROL_PORT = 19051
        private const val TOR_DNS_PORT = 15353
        private const val TOR_CONTROL_TIMEOUT_MS = 2_000
        private const val TOR_BOOTSTRAP_TIMEOUT_MS = 60_000L
        private const val STATS_POLL_INTERVAL_MS = 2_000L

        const val ACTION_CONNECT = "com.psdtechnologies.psdvpnpro.ACTION_CONNECT"
        const val ACTION_DISCONNECT = "com.psdtechnologies.psdvpnpro.ACTION_DISCONNECT"
        const val ACTION_SWITCH_FASTEST = "com.psdtechnologies.psdvpnpro.ACTION_SWITCH_FASTEST"
        const val ACTION_SWITCH_SERVER = "com.psdtechnologies.psdvpnpro.ACTION_SWITCH_SERVER"
        const val ACTION_NEW_IDENTITY = "com.psdtechnologies.psdvpnpro.ACTION_NEW_IDENTITY"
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

        fun formatTorExitNodesCommand(exitNodes: String): String {
            return "AUTHENTICATE \"\"\r\nSETCONF ExitNodes=$exitNodes\r\nSIGNAL NEWNYM\r\nQUIT\r\n"
        }

        fun formatTorNewNymCommand(): String {
            return "AUTHENTICATE \"\"\r\nSIGNAL NEWNYM\r\nQUIT\r\n"
        }

        fun resolveTorExitNodes(server: ServerLocation): String {
            return if (server.isVerifiedWorking && server.liveExitRelays >= 3) {
                "{${server.countryCode.lowercase(Locale.US)}}"
            } else {
                "{us},{nl},{de},{se},{ch},{fr},{gb},{sg}"
            }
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

        fun formatBytes(bytes: Long): String {
            val safe = bytes.coerceAtLeast(0L)
            return when {
                safe < 1024L -> "$safe B"
                safe < 1024L * 1024L -> String.format(Locale.US, "%.1f KB", safe / 1024.0)
                safe < 1024L * 1024L * 1024L -> String.format(Locale.US, "%.1f MB", safe / (1024.0 * 1024.0))
                else -> String.format(Locale.US, "%.2f GB", safe / (1024.0 * 1024.0 * 1024.0))
            }
        }
    }
}
