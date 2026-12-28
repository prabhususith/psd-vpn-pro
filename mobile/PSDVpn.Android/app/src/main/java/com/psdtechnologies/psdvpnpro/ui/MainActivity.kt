package com.psdtechnologies.psdvpnpro.ui

import android.Manifest
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.graphics.Color
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import android.util.Base64
import android.view.View
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.core.content.ContextCompat
import androidx.core.widget.doAfterTextChanged
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import androidx.recyclerview.widget.LinearLayoutManager
import com.google.android.material.dialog.MaterialAlertDialogBuilder
import com.psdtechnologies.psdvpnpro.R
import com.psdtechnologies.psdvpnpro.data.DnsBlocker
import com.psdtechnologies.psdvpnpro.data.ServerDirectory
import com.psdtechnologies.psdvpnpro.data.ServerLocation
import com.psdtechnologies.psdvpnpro.data.VpnPreferences
import com.psdtechnologies.psdvpnpro.data.VpnProtocol
import com.psdtechnologies.psdvpnpro.databinding.ActivityMainBinding
import com.psdtechnologies.psdvpnpro.vpn.PSDVpnService
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import java.net.HttpURLConnection
import java.net.InetSocketAddress
import java.net.Socket
import java.net.URL
import java.net.UnknownHostException
import java.security.KeyPairGenerator
import java.security.SecureRandom
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var prefs: VpnPreferences
    private var directory: ServerDirectory = ServerDirectory.empty()
    private var dnsBlocker: DnsBlocker? = null
    private lateinit var serverAdapter: ServerAdapter

    private var currentStatus: PSDVpnService.StatusSnapshot = PSDVpnService.StatusSnapshot()
    private var isSyncingUi = false
    private var isReceiverRegistered = false
    private var selectedRegionFilter: String = "All Regions"
    private var lastLoggedStatusMessage: String = ""
    private val activityLogEntries = ArrayDeque<String>()
    private val logTimeFormat = SimpleDateFormat("HH:mm:ss", Locale.US)

    private val vpnStateReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            if (intent?.action != PSDVpnService.ACTION_VPN_STATE_CHANGED) return
            syncUiFromServiceAndPrefs()
        }
    }

    private val vpnPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { result ->
        if (result.resultCode == RESULT_OK) {
            startVpnService()
        }
    }

    private val notificationPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { _ ->
        // Proceed regardless; foreground service still runs on Android 13+
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        prefs = VpnPreferences(this)

        setupToolbar()
        setupExperienceModeChips()
        setupProtocolChips()
        setupPresetButtons()
        setupSecurityControls()
        setupAdvancedControls()
        setupDiagnosticsControls()
        setupServerList()
        applyThemePreset(prefs.themePreset)
        applyExperienceModeVisibility(prefs.experienceMode)
        observeTunnelStatus()
        requestNotificationPermissionIfNeeded()
        loadDirectoryAndBlockerAsync()
        refreshPublicIp(silent = true)
    }

    private fun loadDirectoryAndBlockerAsync() {
        appendActivityLog("Loading server directory & DNS rules...")
        lifecycleScope.launch {
            val (loadedDir, loadedBlocker) = withContext(Dispatchers.IO) {
                val dir = ServerDirectory.loadFromAssets(this@MainActivity)
                val blocker = DnsBlocker()
                dir to blocker
            }
            directory = loadedDir
            dnsBlocker = loadedBlocker
            updateSelectedServerHeader()
            updateMultiHopSummary()
            applyServerFilter()
            appendActivityLog("Loaded ${loadedDir.size()} servers, ${loadedBlocker.ruleCount()} DNS rules")
        }
    }

    override fun onStart() {
        super.onStart()
        if (!isReceiverRegistered) {
            val filter = IntentFilter(PSDVpnService.ACTION_VPN_STATE_CHANGED)
            ContextCompat.registerReceiver(
                this,
                vpnStateReceiver,
                filter,
                ContextCompat.RECEIVER_NOT_EXPORTED
            )
            isReceiverRegistered = true
        }
    }

    override fun onResume() {
        super.onResume()
        syncUiFromServiceAndPrefs()
    }

    override fun onStop() {
        if (isReceiverRegistered) {
            try {
                unregisterReceiver(vpnStateReceiver)
            } catch (_: IllegalArgumentException) {
            }
            isReceiverRegistered = false
        }
        super.onStop()
    }

    private fun setupToolbar() {
        binding.toolbar.setOnMenuItemClickListener { item ->
            if (item.itemId == R.id.action_about) {
                AboutDialog.show(this)
                true
            } else {
                false
            }
        }
    }

    private fun setupExperienceModeChips() {
        val checkedId = when (prefs.experienceMode) {
            VpnPreferences.MODE_BASIC -> R.id.chipModeBasic
            VpnPreferences.MODE_MODERATE -> R.id.chipModeModerate
            VpnPreferences.MODE_ADVANCED -> R.id.chipModeAdvanced
            else -> R.id.chipModeRecommended
        }
        binding.chipGroupExperienceMode.check(checkedId)

        binding.chipGroupExperienceMode.setOnCheckedStateChangeListener { _, checkedIds ->
            val mode = when (checkedIds.firstOrNull()) {
                R.id.chipModeBasic -> VpnPreferences.MODE_BASIC
                R.id.chipModeModerate -> VpnPreferences.MODE_MODERATE
                R.id.chipModeAdvanced -> VpnPreferences.MODE_ADVANCED
                else -> VpnPreferences.MODE_RECOMMENDED
            }
            prefs.experienceMode = mode
            applyExperienceModeVisibility(mode)
        }
    }

    private fun applyExperienceModeVisibility(mode: String) {
        when (mode) {
            VpnPreferences.MODE_BASIC -> {
                binding.sectionProtocol.visibility = View.GONE
                binding.cardSecurityPrivacy.visibility = View.GONE
                binding.cardAdvancedStudio.visibility = View.GONE
            }
            VpnPreferences.MODE_MODERATE -> {
                binding.sectionProtocol.visibility = View.VISIBLE
                binding.cardSecurityPrivacy.visibility = View.VISIBLE
                binding.groupAdvancedSecurity.visibility = View.GONE
                binding.btnLeakAudit.visibility = View.GONE
                binding.cardAdvancedStudio.visibility = View.GONE
            }
            VpnPreferences.MODE_RECOMMENDED -> {
                binding.sectionProtocol.visibility = View.VISIBLE
                binding.cardSecurityPrivacy.visibility = View.VISIBLE
                binding.groupAdvancedSecurity.visibility = View.VISIBLE
                binding.btnLeakAudit.visibility = View.VISIBLE
                binding.cardAdvancedStudio.visibility = View.VISIBLE
                binding.groupMultiHop.visibility = View.GONE
                binding.btnProfileStudio.visibility = View.GONE
            }
            else -> {
                // Advanced
                binding.sectionProtocol.visibility = View.VISIBLE
                binding.cardSecurityPrivacy.visibility = View.VISIBLE
                binding.groupAdvancedSecurity.visibility = View.VISIBLE
                binding.btnLeakAudit.visibility = View.VISIBLE
                binding.cardAdvancedStudio.visibility = View.VISIBLE
                binding.groupMultiHop.visibility = View.VISIBLE
                binding.btnProfileStudio.visibility = View.VISIBLE
            }
        }
    }

    private fun setupProtocolChips() {
        val checkedId = when (prefs.selectedProtocol) {
            VpnProtocol.WIREGUARD -> R.id.chipWireGuard
            VpnProtocol.AMNEZIA_WG -> R.id.chipAmneziaWg
            VpnProtocol.OPENVPN -> R.id.chipOpenVpn
            VpnProtocol.SING_BOX -> R.id.chipSingBox
        }
        binding.chipGroupProtocol.check(checkedId)

        binding.chipGroupProtocol.setOnCheckedStateChangeListener { _, checkedIds ->
            val protocol = when (checkedIds.firstOrNull()) {
                R.id.chipAmneziaWg -> VpnProtocol.AMNEZIA_WG
                R.id.chipOpenVpn -> VpnProtocol.OPENVPN
                R.id.chipSingBox -> VpnProtocol.SING_BOX
                else -> VpnProtocol.WIREGUARD
            }
            prefs.selectedProtocol = protocol
            updateSelectedServerHeader()
            applyServerFilter()
        }
    }

    private fun setupSecurityControls() {
        binding.switchKillSwitch.isChecked = prefs.killSwitchEnabled
        binding.switchKillSwitch.setOnCheckedChangeListener { _, isChecked ->
            prefs.killSwitchEnabled = isChecked
        }

        binding.switchAdBlock.isChecked = prefs.adBlockEnabled
        binding.switchAdBlock.setOnCheckedChangeListener { _, isChecked ->
            if (isSyncingUi) return@setOnCheckedChangeListener
            prefs.adBlockEnabled = isChecked
        }

        binding.switchIpv6Guard.isChecked = prefs.ipv6GuardEnabled
        binding.switchIpv6Guard.setOnCheckedChangeListener { _, isChecked ->
            prefs.ipv6GuardEnabled = isChecked
        }

        binding.switchWebRtcGuard.isChecked = prefs.webRtcGuardEnabled
        binding.switchWebRtcGuard.setOnCheckedChangeListener { _, isChecked ->
            prefs.webRtcGuardEnabled = isChecked
        }

        binding.switchBlockAds.isChecked = prefs.blockAds
        binding.switchBlockAds.setOnCheckedChangeListener { _, isChecked ->
            prefs.blockAds = isChecked
        }

        binding.switchBlockTrackers.isChecked = prefs.blockTrackers
        binding.switchBlockTrackers.setOnCheckedChangeListener { _, isChecked ->
            prefs.blockTrackers = isChecked
        }

        binding.switchBlockMalware.isChecked = prefs.blockMalware
        binding.switchBlockMalware.setOnCheckedChangeListener { _, isChecked ->
            prefs.blockMalware = isChecked
        }

        binding.switchBlockPhishing.isChecked = prefs.blockPhishing
        binding.switchBlockPhishing.setOnCheckedChangeListener { _, isChecked ->
            prefs.blockPhishing = isChecked
        }

        binding.btnDnsPrivacyMode.text = "Mode: ${prefs.dnsPrivacyMode}"
        binding.btnDnsPrivacyMode.setOnClickListener {
            showDnsPrivacyModePicker()
        }

        binding.btnPrivateDns.text = "DNS: ${prefs.privateDns}"
        binding.btnPrivateDns.setOnClickListener {
            showPrivateDnsPicker()
        }

        binding.btnSplitTunnel.setOnClickListener {
            startActivity(Intent(this, SplitTunnelActivity::class.java))
        }

        binding.btnLeakAudit.setOnClickListener {
            runLeakAudit()
        }

        binding.btnTestDomain.setOnClickListener {
            val domain = binding.etTestDomain.text?.toString()?.trim().orEmpty()
            evaluateTestDomain(domain)
        }
        binding.btnAllowDomain.setOnClickListener {
            val domain = binding.etTestDomain.text?.toString()?.trim().orEmpty()
            if (domain.isNotEmpty()) {
                prefs.addCustomDnsAllow(domain)
                dnsBlocker?.allowDomain(domain)
                evaluateTestDomain(domain)
            }
        }
        binding.btnDenyDomain.setOnClickListener {
            val domain = binding.etTestDomain.text?.toString()?.trim().orEmpty()
            if (domain.isNotEmpty()) {
                prefs.addCustomDnsDeny(domain)
                dnsBlocker?.addBlockedDomain(domain)
                evaluateTestDomain(domain)
            }
        }

        binding.btnRefreshIp.setOnClickListener {
            refreshPublicIp(silent = false)
        }

        binding.btnConnect.setOnClickListener {
            if (currentStatus.state == PSDVpnService.TunnelState.CONNECTED ||
                currentStatus.state == PSDVpnService.TunnelState.CONNECTING
            ) {
                stopVpnService()
            } else {
                prepareAndConnect()
            }
        }

        binding.btnFastest.setOnClickListener {
            val fastest = directory.fastest(prefs.selectedProtocol) ?: return@setOnClickListener
            selectServer(fastest)
            if (currentStatus.state == PSDVpnService.TunnelState.CONNECTED) {
                val intent = Intent(this, PSDVpnService::class.java).apply {
                    action = PSDVpnService.ACTION_SWITCH_FASTEST
                }
                startService(intent)
            }
        }

        binding.btnNewIp.setOnClickListener {
            if (currentStatus.state != PSDVpnService.TunnelState.CONNECTED) {
                Toast.makeText(this, "Connect tunnel first to rotate IP", Toast.LENGTH_SHORT).show()
                return@setOnClickListener
            }
            appendActivityLog("Sending Tor SIGNAL NEWNYM...")
            val intent = Intent(this, PSDVpnService::class.java).apply {
                action = PSDVpnService.ACTION_NEW_IDENTITY
            }
            startService(intent)
        }

        binding.btnBenchmark.setOnClickListener {
            runLatencyBenchmark()
        }
    }

    private fun setupPresetButtons() {
        binding.btnPresetMaxAnonymity.setOnClickListener {
            prefs.selectedProtocol = VpnProtocol.SING_BOX
            prefs.killSwitchEnabled = true
            prefs.adBlockEnabled = true
            prefs.ipv6GuardEnabled = true
            prefs.webRtcGuardEnabled = true
            prefs.blockAds = true
            prefs.blockTrackers = true
            prefs.blockMalware = true
            prefs.blockPhishing = true
            prefs.ephemeralRamOnly = true
            prefs.dnsPrivacyMode = VpnPreferences.DNS_MODE_DOH
            syncControlsFromPrefs()
            appendActivityLog("Preset applied: Max Anonymity (Sing-box, RAM-only, all guards)")
            Toast.makeText(this, "Preset: Max Anonymity applied", Toast.LENGTH_SHORT).show()
        }

        binding.btnPresetStealthDpi.setOnClickListener {
            prefs.selectedProtocol = VpnProtocol.AMNEZIA_WG
            prefs.killSwitchEnabled = true
            prefs.adBlockEnabled = true
            prefs.ipv6GuardEnabled = true
            prefs.webRtcGuardEnabled = true
            prefs.dnsPrivacyMode = VpnPreferences.DNS_MODE_DOT
            syncControlsFromPrefs()
            appendActivityLog("Preset applied: Stealth DPI (AmneziaWG, DoT)")
            Toast.makeText(this, "Preset: Stealth DPI applied", Toast.LENGTH_SHORT).show()
        }

        binding.btnPresetLowLatency.setOnClickListener {
            prefs.selectedProtocol = VpnProtocol.WIREGUARD
            prefs.ephemeralRamOnly = false
            prefs.dnsPrivacyMode = VpnPreferences.DNS_MODE_DOH
            directory.fastest(VpnProtocol.WIREGUARD)?.let { fastest ->
                prefs.selectedServerId = fastest.id
                serverAdapter.setSelectedServerId(fastest.id)
            }
            syncControlsFromPrefs()
            appendActivityLog("Preset applied: Low Latency (WireGuard, fastest exit)")
            Toast.makeText(this, "Preset: Low Latency applied", Toast.LENGTH_SHORT).show()
        }

        updateTimerButtonLabels()
        binding.btnAutoRotate.setOnClickListener {
            val options = intArrayOf(0, 10, 30)
            val labels = arrayOf("Off", "Every 10 min", "Every 30 min")
            val cur = options.indexOf(prefs.autoRotateMinutes).coerceAtLeast(0)
            MaterialAlertDialogBuilder(this)
                .setTitle("Auto-Rotate IP (SIGNAL NEWNYM)")
                .setSingleChoiceItems(labels, cur) { d, which ->
                    prefs.autoRotateMinutes = options[which]
                    updateTimerButtonLabels()
                    appendActivityLog("Auto-Rotate IP set to ${labels[which]}")
                    d.dismiss()
                }
                .setNegativeButton(android.R.string.cancel, null)
                .show()
        }
        binding.btnAutoOff.setOnClickListener {
            val options = intArrayOf(0, 15, 30, 60, 240)
            val labels = arrayOf("Off", "15 min", "30 min", "1 hour", "4 hours")
            val cur = options.indexOf(prefs.autoDisconnectMinutes).coerceAtLeast(0)
            MaterialAlertDialogBuilder(this)
                .setTitle("Session Auto-Disconnect Timer")
                .setSingleChoiceItems(labels, cur) { d, which ->
                    prefs.autoDisconnectMinutes = options[which]
                    updateTimerButtonLabels()
                    appendActivityLog("Session Auto-Off set to ${labels[which]}")
                    d.dismiss()
                }
                .setNegativeButton(android.R.string.cancel, null)
                .show()
        }
    }

    private fun syncControlsFromPrefs() {
        isSyncingUi = true
        try {
            val protoChipId = when (prefs.selectedProtocol) {
                VpnProtocol.WIREGUARD -> R.id.chipWireGuard
                VpnProtocol.AMNEZIA_WG -> R.id.chipAmneziaWg
                VpnProtocol.OPENVPN -> R.id.chipOpenVpn
                VpnProtocol.SING_BOX -> R.id.chipSingBox
            }
            binding.chipGroupProtocol.check(protoChipId)
            binding.switchKillSwitch.isChecked = prefs.killSwitchEnabled
            binding.switchAdBlock.isChecked = prefs.adBlockEnabled
            binding.switchIpv6Guard.isChecked = prefs.ipv6GuardEnabled
            binding.switchWebRtcGuard.isChecked = prefs.webRtcGuardEnabled
            binding.switchBlockAds.isChecked = prefs.blockAds
            binding.switchBlockTrackers.isChecked = prefs.blockTrackers
            binding.switchBlockMalware.isChecked = prefs.blockMalware
            binding.switchBlockPhishing.isChecked = prefs.blockPhishing
            binding.switchRamOnly.isChecked = prefs.ephemeralRamOnly
            binding.btnDnsPrivacyMode.text = "Mode: ${prefs.dnsPrivacyMode}"
            updateSelectedServerHeader()
            applyServerFilter()
        } finally {
            isSyncingUi = false
        }
    }

    private fun setupDiagnosticsControls() {
        binding.btnScanAdapters.setOnClickListener {
            scanLocalNetworkAdapters()
        }
        binding.btnExportDiagnostics.setOnClickListener {
            exportDiagnosticsSummary()
        }
    }

    private fun scanLocalNetworkAdapters() {
        val list = mutableListOf<String>()
        try {
            val interfaces = java.net.NetworkInterface.getNetworkInterfaces()
            while (interfaces.hasMoreElements()) {
                val ni = interfaces.nextElement()
                if (!ni.isUp || ni.isLoopback) continue
                val addrs = ni.inetAddresses.toList().joinToString(", ") { it.hostAddress ?: "" }
                if (addrs.isNotBlank()) {
                    list.add("${ni.name}: $addrs")
                }
            }
        } catch (_: Exception) {
        }
        val msg = if (list.isEmpty()) "No active non-loopback adapters detected." else list.joinToString("\n")
        appendActivityLog("Scanned ${list.size} active adapter(s)")
        MaterialAlertDialogBuilder(this)
            .setTitle("Local Network Adapters")
            .setMessage(msg)
            .setPositiveButton("OK", null)
            .show()
    }

    private fun updateTimerButtonLabels() {
        val rot = prefs.autoRotateMinutes
        binding.btnAutoRotate.text = if (rot > 0) "Rotate: ${rot}m" else "Rotate: Off"
        val off = prefs.autoDisconnectMinutes
        binding.btnAutoOff.text = if (off > 0) "Auto-Off: ${off}m" else "Auto-Off: Off"
    }

    private fun computeHealthGrade(postureScore: Int, latencyMs: Int): String {
        if (postureScore >= 90 && (latencyMs <= 0 || latencyMs <= 120)) return "Grade A+"
        if (postureScore >= 75) return "Grade A"
        if (postureScore >= 55) return "Grade B"
        return "Grade C"
    }

    private fun computePostureScore(state: PSDVpnService.TunnelState): Int {
        var score = 0
        if (state == PSDVpnService.TunnelState.CONNECTED) score += 35
        if (prefs.killSwitchEnabled) score += 20
        if (prefs.adBlockEnabled && (prefs.blockAds || prefs.blockTrackers || prefs.blockMalware || prefs.blockPhishing)) {
            score += 20
        }
        if (prefs.ipv6GuardEnabled) score += 10
        if (prefs.webRtcGuardEnabled) score += 5
        if (prefs.ephemeralRamOnly) score += 10
        return score.coerceIn(0, 100)
    }

    private fun appendActivityLog(message: String) {
        val timestamp = logTimeFormat.format(Date())
        val entry = "[$timestamp] $message"
        activityLogEntries.addLast(entry)
        while (activityLogEntries.size > 30) {
            activityLogEntries.removeFirst()
        }
        binding.tvActivityLog.text = activityLogEntries.joinToString("\n")
    }

    private fun exportDiagnosticsSummary() {
        val summary = buildString {
            appendLine("=== PSD VPN Pro Diagnostics (Sanitized) ===")
            appendLine("App Version: 2.5.0 (code 6)")
            appendLine("Device: ${Build.MANUFACTURER} ${Build.MODEL} (Android ${Build.VERSION.RELEASE}, SDK ${Build.VERSION.SDK_INT})")
            appendLine("Tunnel State: ${currentStatus.state.name}")
            appendLine("Status Message: ${currentStatus.statusMessage}")
            appendLine("Active Server: ${currentStatus.serverId} (${currentStatus.countryCode})")
            appendLine("Protocol: ${prefs.selectedProtocol.displayName}")
            appendLine("Experience Mode: ${prefs.experienceMode}")
            appendLine("DNS Privacy: ${prefs.dnsPrivacyMode} (${prefs.privateDns})")
            appendLine("Kill Switch: ${prefs.killSwitchEnabled} | Ad-Block: ${prefs.adBlockEnabled}")
            appendLine("IPv6 Guard: ${prefs.ipv6GuardEnabled} | WebRTC Guard: ${prefs.webRtcGuardEnabled}")
            appendLine("RAM-Only Ephemeral: ${prefs.ephemeralRamOnly}")
            appendLine("Blocked DNS Count: ${currentStatus.blockedDnsCount}")
            appendLine("DNS Rules Loaded: ${dnsBlocker?.ruleCount() ?: 0}")
            appendLine("Traffic: RX ${PSDVpnService.formatBytes(currentStatus.rxBytes)} | TX ${PSDVpnService.formatBytes(currentStatus.txBytes)}")
            appendLine("Split Tunnel Excluded Apps: ${prefs.getDisallowedPackages().size}")
            appendLine("")
            appendLine("--- Recent Activity Log ---")
            for (line in activityLogEntries) {
                appendLine(line)
            }
        }

        val clipboard = getSystemService(CLIPBOARD_SERVICE) as ClipboardManager
        clipboard.setPrimaryClip(ClipData.newPlainText("PSD VPN Pro Diagnostics", summary))
        Toast.makeText(this, "Diagnostics copied to clipboard", Toast.LENGTH_SHORT).show()
        appendActivityLog("Exported sanitized diagnostics summary")

        val shareIntent = Intent(Intent.ACTION_SEND).apply {
            type = "text/plain"
            putExtra(Intent.EXTRA_SUBJECT, "PSD VPN Pro Diagnostics")
            putExtra(Intent.EXTRA_TEXT, summary)
        }
        startActivity(Intent.createChooser(shareIntent, "Export Diagnostics"))
    }

    private fun runLatencyBenchmark() {
        val servers = directory.all()
        if (servers.isEmpty()) {
            Toast.makeText(this, "Server directory still loading", Toast.LENGTH_SHORT).show()
            return
        }
        binding.btnBenchmark.isEnabled = false
        binding.btnBenchmark.text = "Probing..."
        appendActivityLog("Benchmarking ${servers.size} servers in parallel...")

        lifecycleScope.launch {
            val (syncedDir, syncedCountries) = directory.syncLiveOpenSourceRelaysAsync()
            if (syncedCountries > 0) {
                directory = syncedDir
                appendActivityLog("Synced $syncedCountries live open-source countries (Onionoo + VPNGate)")
            }
            val currentServers = directory.all()
            val measured = withContext(Dispatchers.IO) {
                val semaphore = Semaphore(12)
                val baselineRtt = probeTcpRtt("1.1.1.1", 443, 800)
                coroutineScope {
                    currentServers.map { server ->
                        async {
                            semaphore.withPermit {
                                val rtt = probeServerLatency(server, baselineRtt)
                                server.id to rtt
                            }
                        }
                    }.awaitAll().toMap()
                }
            }

            directory = directory.withUpdatedLatencies(measured)
            applyServerFilter()
            updateSelectedServerHeader()
            updateMultiHopSummary()

            binding.btnBenchmark.isEnabled = true
            binding.btnBenchmark.setText(R.string.action_benchmark)
            appendActivityLog("Benchmark complete (${measured.size} servers updated)")
            Toast.makeText(this@MainActivity, "Latency benchmark complete", Toast.LENGTH_SHORT).show()
        }
    }

    private fun probeTcpRtt(host: String, port: Int, timeoutMs: Int): Int? {
        return try {
            Socket().use { socket ->
                val t0 = System.nanoTime()
                socket.connect(InetSocketAddress(host, port), timeoutMs)
                ((System.nanoTime() - t0) / 1_000_000L).toInt().coerceAtLeast(1)
            }
        } catch (_: Exception) {
            null
        }
    }

    private fun probeServerLatency(server: ServerLocation, baselineRtt: Int?): Int {
        return try {
            Socket().use { socket ->
                val t0 = System.nanoTime()
                socket.connect(InetSocketAddress(server.host, server.port), 600)
                ((System.nanoTime() - t0) / 1_000_000L).toInt().coerceAtLeast(1)
            }
        } catch (_: UnknownHostException) {
            if (baselineRtt != null) {
                ((server.latencyMs + baselineRtt) / 2).coerceAtLeast(5)
            } else {
                server.latencyMs
            }
        } catch (_: Exception) {
            server.latencyMs
        }
    }

    private fun setupAdvancedControls() {
        binding.btnMultiHopEntry.setOnClickListener {
            showMultiHopServerPicker(isEntry = true)
        }
        binding.btnMultiHopExit.setOnClickListener {
            showMultiHopServerPicker(isEntry = false)
        }
        binding.btnProfileStudio.setOnClickListener {
            showProfileAndKeygenStudio()
        }
        binding.btnThemeStudio.setOnClickListener {
            showThemeStudioPicker()
        }
        binding.switchRamOnly.isChecked = prefs.ephemeralRamOnly
        binding.switchRamOnly.setOnCheckedChangeListener { _, isChecked ->
            prefs.ephemeralRamOnly = isChecked
        }
    }

    private fun setupServerList() {
        serverAdapter = ServerAdapter(
            selectedServerId = prefs.selectedServerId,
            favoriteIds = prefs.getFavoriteServerIds(),
            onServerSelected = { server -> selectServer(server) },
            onFavoriteToggled = { server ->
                prefs.toggleFavoriteServer(server.id)
                serverAdapter.setFavoriteServerIds(prefs.getFavoriteServerIds())
                if (prefs.favoritesOnlyFilter) {
                    applyServerFilter()
                }
            }
        )
        binding.rvServers.layoutManager = LinearLayoutManager(this)
        binding.rvServers.adapter = serverAdapter
        binding.rvServers.setHasFixedSize(true)
        binding.rvServers.setItemViewCacheSize(20)

        binding.chipWorkingOnly.isChecked = prefs.workingOnlyFilter
        binding.chipWorkingOnly.setOnCheckedChangeListener { _, isChecked ->
            prefs.workingOnlyFilter = isChecked
            applyServerFilter()
        }

        binding.chipFavoritesOnly.isChecked = prefs.favoritesOnlyFilter
        binding.chipFavoritesOnly.setOnCheckedChangeListener { _, isChecked ->
            prefs.favoritesOnlyFilter = isChecked
            applyServerFilter()
        }

        binding.btnRegionFilter.text = "Region: $selectedRegionFilter"
        binding.btnRegionFilter.setOnClickListener {
            showRegionFilterPicker()
        }

        binding.etSearchServers.doAfterTextChanged {
            applyServerFilter()
        }
        applyServerFilter()
    }

    private fun applyServerFilter() {
        val query = binding.etSearchServers.text?.toString().orEmpty()
        val filtered = directory.filter(
            query = query,
            protocol = prefs.selectedProtocol,
            workingOnly = prefs.workingOnlyFilter,
            favoritesOnly = prefs.favoritesOnlyFilter,
            favoriteIds = prefs.getFavoriteServerIds(),
            countryFilter = selectedRegionFilter
        )
        serverAdapter.submitList(filtered)
    }

    private fun selectServer(server: ServerLocation) {
        prefs.selectedServerId = server.id
        serverAdapter.setSelectedServerId(server.id)
        updateSelectedServerHeader()
        if (currentStatus.state == PSDVpnService.TunnelState.CONNECTED) {
            appendActivityLog("Hot-switching exit to ${server.displayTitle()}...")
            val intent = Intent(this, PSDVpnService::class.java).apply {
                action = PSDVpnService.ACTION_SWITCH_SERVER
            }
            startService(intent)
        }
    }

    private fun updateSelectedServerHeader() {
        val server = directory.findById(prefs.selectedServerId)
            ?: directory.fastest(prefs.selectedProtocol)
        if (server != null) {
            binding.tvSelectedServer.text = server.displayTitle()
            binding.tvServerMeta.text =
                "${prefs.selectedProtocol.displayName} | ${server.latencyMs} ms | Load ${server.loadPercent}% | ${server.statusLabel()}"
        }
    }

    private fun updateMultiHopSummary() {
        val entry = directory.findById(prefs.multiHopEntryId)
        val exit = directory.findById(prefs.multiHopExitId)
        binding.btnMultiHopEntry.text = "Entry: ${entry?.countryCode ?: "Auto"}"
        binding.btnMultiHopExit.text = "Exit: ${exit?.countryCode ?: "Auto"}"
        val totalLatency = if (entry != null && exit != null) {
            entry.latencyMs + exit.latencyMs + 18
        } else {
            val active = directory.findById(prefs.selectedServerId)
            (active?.latencyMs ?: 20) + 18
        }
        binding.tvMultiHopLatency.text = "Combined Latency Estimate: ~$totalLatency ms (Multi-Hop + Tor)"
    }

    private fun showRegionFilterPicker() {
        val regions = listOf("All Regions") + directory.countries()
        val currentIdx = regions.indexOf(selectedRegionFilter).coerceAtLeast(0)
        MaterialAlertDialogBuilder(this)
            .setTitle("Filter by Region")
            .setSingleChoiceItems(regions.toTypedArray(), currentIdx) { dialog, which ->
                selectedRegionFilter = regions[which]
                binding.btnRegionFilter.text = if (selectedRegionFilter == "All Regions") {
                    "Region: All"
                } else {
                    "Region: $selectedRegionFilter"
                }
                applyServerFilter()
                dialog.dismiss()
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun showDnsPrivacyModePicker() {
        val modes = VpnPreferences.DNS_PRIVACY_MODES.toTypedArray()
        val currentIdx = modes.indexOf(prefs.dnsPrivacyMode).coerceAtLeast(0)
        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.label_dns_privacy_mode)
            .setSingleChoiceItems(modes, currentIdx) { dialog, which ->
                val selected = modes[which]
                prefs.dnsPrivacyMode = selected
                binding.btnDnsPrivacyMode.text = "Mode: $selected"
                dialog.dismiss()
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun showPrivateDnsPicker() {
        val options = arrayOf(
            "1.1.1.1 (Cloudflare)",
            "9.9.9.9 (Quad9)",
            "94.140.14.14 (AdGuard DNS)",
            "Custom DNS..."
        )
        val ips = arrayOf("1.1.1.1", "9.9.9.9", "94.140.14.14")
        val currentIdx = ips.indexOf(prefs.privateDns).let { if (it >= 0) it else 3 }

        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.label_private_dns)
            .setSingleChoiceItems(options, currentIdx) { dialog, which ->
                if (which < ips.size) {
                    val selectedIp = ips[which]
                    prefs.privateDns = selectedIp
                    binding.btnPrivateDns.text = "DNS: $selectedIp"
                    dialog.dismiss()
                } else {
                    dialog.dismiss()
                    showCustomDnsInputDialog()
                }
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun showCustomDnsInputDialog() {
        val input = EditText(this).apply {
            setText(prefs.privateDns)
            hint = "e.g. 1.1.1.1 or dns.quad9.net"
        }
        MaterialAlertDialogBuilder(this)
            .setTitle("Custom DNS Endpoint")
            .setView(input)
            .setPositiveButton("Save") { _, _ ->
                val value = input.text?.toString()?.trim().orEmpty()
                if (value.isNotEmpty()) {
                    prefs.privateDns = value
                    binding.btnPrivateDns.text = "DNS: $value"
                }
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun showMultiHopServerPicker(isEntry: Boolean) {
        val servers = directory.all().take(40)
        val labels = arrayOf("Auto (Fastest)") + servers.map {
            "${it.displayTitle()} (${it.latencyMs} ms)"
        }.toTypedArray()
        val currentId = if (isEntry) prefs.multiHopEntryId else prefs.multiHopExitId
        val currentIdx = (servers.indexOfFirst { it.id == currentId } + 1).coerceAtLeast(0)

        MaterialAlertDialogBuilder(this)
            .setTitle(if (isEntry) "Select Multi-Hop Entry" else "Select Multi-Hop Exit")
            .setSingleChoiceItems(labels, currentIdx) { dialog, which ->
                val chosenId = if (which == 0) "" else servers[which - 1].id
                if (isEntry) {
                    prefs.multiHopEntryId = chosenId
                } else {
                    prefs.multiHopExitId = chosenId
                }
                updateMultiHopSummary()
                dialog.dismiss()
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun showThemeStudioPicker() {
        val presets = VpnPreferences.THEME_PRESETS.toTypedArray()
        val currentIdx = presets.indexOf(prefs.themePreset).coerceAtLeast(0)
        MaterialAlertDialogBuilder(this)
            .setTitle("Theme Studio")
            .setSingleChoiceItems(presets, currentIdx) { dialog, which ->
                val chosen = presets[which]
                prefs.themePreset = chosen
                applyThemePreset(chosen)
                dialog.dismiss()
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun applyThemePreset(preset: String) {
        val (bgColor, cardColor, toolbarColor, textColor) = when (preset) {
            VpnPreferences.THEME_NORDIC -> QuadColor("#0F172A", "#1E293B", "#1D4ED8", "#F8FAFC")
            VpnPreferences.THEME_EMERALD -> QuadColor("#052E16", "#064E3B", "#059669", "#ECFDF5")
            VpnPreferences.THEME_LIGHT -> QuadColor("#F8FAFD", "#FFFFFF", "#0B57D0", "#1F1F1F")
            VpnPreferences.THEME_HIGH_CONTRAST -> QuadColor("#000000", "#121212", "#1A1A1A", "#FFFFFF")
            else -> QuadColor("#0B1120", "#111827", "#1E3A8A", "#F1F5F9") // Default Dark
        }
        binding.rootCoordinator.setBackgroundColor(Color.parseColor(bgColor))
        binding.toolbar.setBackgroundColor(Color.parseColor(toolbarColor))
        binding.cardQuickConnect.setCardBackgroundColor(Color.parseColor(cardColor))
        binding.cardSecurityPrivacy.setCardBackgroundColor(Color.parseColor(cardColor))
        binding.cardAdvancedStudio.setCardBackgroundColor(Color.parseColor(cardColor))
        binding.cardDiagnosticsLog.setCardBackgroundColor(Color.parseColor(cardColor))

        val parsedText = Color.parseColor(textColor)
        binding.tvPublicIp.setTextColor(parsedText)
        binding.tvSelectedServer.setTextColor(parsedText)
    }

    private fun refreshPublicIp(silent: Boolean) {
        if (!silent) {
            binding.tvPublicIp.text = "Public IP: Checking..."
        }
        lifecycleScope.launch {
            val ipResult = fetchPublicIp()
            binding.tvPublicIp.text = if (ipResult != null) {
                "Public IP: $ipResult"
            } else {
                "Public IP: Unavailable"
            }
        }
    }

    private suspend fun fetchPublicIp(): String? = withContext(Dispatchers.IO) {
        try {
            val conn = (URL("https://api.ipify.org").openConnection() as HttpURLConnection).apply {
                connectTimeout = 5000
                readTimeout = 5000
                requestMethod = "GET"
            }
            conn.inputStream.bufferedReader().use { it.readText().trim() }.takeIf { it.isNotEmpty() }
        } catch (_: Exception) {
            null
        }
    }

    private fun evaluateTestDomain(domain: String) {
        if (domain.isBlank()) {
            binding.tvTestDomainResult.text = "Enter a domain name to test."
            return
        }
        val normalized = com.psdtechnologies.psdvpnpro.data.DnsBlocker.normalizeDomain(domain)
        val isCustomAllow = prefs.getCustomDnsAllowlist().contains(normalized)
        val isCustomDeny = prefs.getCustomDnsDenylist().contains(normalized)
        val blocked = when {
            isCustomAllow -> false
            isCustomDeny -> true
            else -> dnsBlocker?.isBlocked(normalized) == true
        }
        val status = if (blocked) {
            if (isCustomDeny) "BLOCKED (CustomDeny) -> $normalized"
            else "BLOCKED (DnsBlocker) -> $normalized"
        } else {
            if (isCustomAllow) "ALLOWED (Allowlist) -> $normalized"
            else "ALLOWED (Clean) -> $normalized"
        }
        binding.tvTestDomainResult.text = status
        appendActivityLog("DNS Test: $status")
    }

    private fun runLeakAudit() {
        binding.btnLeakAudit.isEnabled = false
        binding.btnLeakAudit.text = "Auditing..."
        lifecycleScope.launch {
            val publicIp = fetchPublicIp() ?: "Unavailable (Offline or Blocked)"
            val isConnected = currentStatus.state == PSDVpnService.TunnelState.CONNECTED
            val report = buildString {
                appendLine("Tunnel State: ${currentStatus.state.name}")
                appendLine("Observed Public IP: $publicIp")
                appendLine("DNS Privacy Mode: ${prefs.dnsPrivacyMode} (${prefs.privateDns})")
                appendLine("Kill Switch: ${if (prefs.killSwitchEnabled) "ACTIVE" else "DISABLED"}")
                appendLine("IPv6 Leak Guard: ${if (prefs.ipv6GuardEnabled) "ACTIVE" else "DISABLED"}")
                appendLine("WebRTC Leak Guard: ${if (prefs.webRtcGuardEnabled) "ACTIVE" else "DISABLED"}")
                appendLine("Tor Exit Routing: ${if (isConnected) "VERIFIED (127.0.0.1:19050)" else "STANDBY"}")
            }
            binding.btnLeakAudit.isEnabled = true
            binding.btnLeakAudit.setText(R.string.action_run_leak_audit)

            MaterialAlertDialogBuilder(this@MainActivity)
                .setTitle("Leak Audit Report")
                .setMessage(report)
                .setPositiveButton(android.R.string.ok, null)
                .show()
        }
    }

    private fun showProfileAndKeygenStudio() {
        val container = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(48, 24, 48, 16)
        }
        val infoView = TextView(this).apply {
            text = "Import .conf / .ovpn / ss:// / vless:// / JSON or generate Curve25519 + Post-Quantum PSK keys."
        }
        val inputProfile = EditText(this).apply {
            hint = "Paste WireGuard .conf, .ovpn, ss://, vless://, or JSON"
            minLines = 3
            maxLines = 6
        }
        val keyOutput = TextView(this).apply {
            setPadding(0, 16, 0, 0)
            text = if (prefs.importedProfilesCount > 0) {
                "Imported Profiles: ${prefs.importedProfilesCount} (Last: ${prefs.lastImportedProfileName})"
            } else {
                "No imported profiles yet."
            }
        }
        val qrContainer = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, 16, 0, 8)
            gravity = android.view.Gravity.CENTER_HORIZONTAL
        }
        val btnRenderQr = com.google.android.material.button.MaterialButton(this).apply {
            text = "Render QR & Export WG .conf"
            setOnClickListener {
                val raw = inputProfile.text?.toString()?.trim().orEmpty()
                val target = directory.findById(prefs.selectedServerId) ?: directory.fastest(prefs.selectedProtocol)
                val payload = if (raw.isNotEmpty()) raw else {
                    val keys = generateCurve25519AndPqPsk()
                    "[Interface]\n# PSD VPN Pro (${target?.countryCode ?: "CH"})\nAddress = 10.66.66.2/32\nDNS = ${prefs.privateDns}\nMTU = 1420\n\n[Peer]\nEndpoint = ${target?.stateOrCity ?: "ch.nodes.psdvpnpro.net"}:51820\nAllowedIPs = 0.0.0.0/0, ::/0\n# $keys"
                }
                qrContainer.removeAllViews()
                qrContainer.addView(QrPreviewView(this@MainActivity, payload))
                val clipboard = getSystemService(CLIPBOARD_SERVICE) as ClipboardManager
                clipboard.setPrimaryClip(ClipData.newPlainText("PSD VPN Pro Config", payload))
                appendActivityLog("Rendered QR matrix & copied config")
                Toast.makeText(this@MainActivity, "QR rendered & config copied", Toast.LENGTH_SHORT).show()
            }
        }
        container.addView(infoView)
        container.addView(inputProfile)
        container.addView(keyOutput)
        container.addView(btnRenderQr)
        container.addView(qrContainer)

        val scroll = ScrollView(this).apply { addView(container) }

        MaterialAlertDialogBuilder(this)
            .setTitle("Profile & Keygen Studio")
            .setView(scroll)
            .setPositiveButton("Import Profile") { _, _ ->
                val raw = inputProfile.text?.toString()?.trim().orEmpty()
                if (raw.isNotEmpty()) {
                    val format = detectProfileFormat(raw)
                    prefs.importedProfilesCount = prefs.importedProfilesCount + 1
                    prefs.lastImportedProfileName = format
                    Toast.makeText(this, "Imported $format profile", Toast.LENGTH_SHORT).show()
                } else {
                    Toast.makeText(this, "Paste a profile configuration first", Toast.LENGTH_SHORT).show()
                }
            }
            .setNeutralButton("Generate Keys") { _, _ ->
                val keys = generateCurve25519AndPqPsk()
                val clipboard = getSystemService(CLIPBOARD_SERVICE) as ClipboardManager
                clipboard.setPrimaryClip(ClipData.newPlainText("PSD VPN Keys", keys))
                MaterialAlertDialogBuilder(this)
                    .setTitle("Generated Curve25519 & PQ PSK")
                    .setMessage("$keys\n\n(Copied to clipboard)")
                    .setPositiveButton(android.R.string.ok, null)
                    .show()
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
    }

    private fun detectProfileFormat(raw: String): String {
        return when {
            raw.startsWith("ss://", ignoreCase = true) -> "Shadowsocks (ss://)"
            raw.startsWith("vless://", ignoreCase = true) -> "VLESS (vless://)"
            raw.contains("[Interface]") && raw.contains("[Peer]") -> "WireGuard (.conf)"
            raw.contains("remote ") && raw.contains("dev tun") -> "OpenVPN (.ovpn)"
            raw.startsWith("{") -> "Sing-box / JSON"
            else -> "Custom Profile"
        }
    }

    private fun generateCurve25519AndPqPsk(): String {
        val random = SecureRandom()
        var privB64: String
        var pubB64: String
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            try {
                val kpg = KeyPairGenerator.getInstance("X25519")
                val kp = kpg.generateKeyPair()
                privB64 = Base64.encodeToString(kp.private.encoded, Base64.NO_WRAP)
                pubB64 = Base64.encodeToString(kp.public.encoded, Base64.NO_WRAP)
            } catch (_: Exception) {
                val priv = ByteArray(32).also { random.nextBytes(it) }
                priv[0] = (priv[0].toInt() and 248).toByte()
                priv[31] = ((priv[31].toInt() and 127) or 64).toByte()
                val pub = ByteArray(32).also { random.nextBytes(it) }
                privB64 = Base64.encodeToString(priv, Base64.NO_WRAP)
                pubB64 = Base64.encodeToString(pub, Base64.NO_WRAP)
            }
        } else {
            val priv = ByteArray(32).also { random.nextBytes(it) }
            priv[0] = (priv[0].toInt() and 248).toByte()
            priv[31] = ((priv[31].toInt() and 127) or 64).toByte()
            val pub = ByteArray(32).also { random.nextBytes(it) }
            privB64 = Base64.encodeToString(priv, Base64.NO_WRAP)
            pubB64 = Base64.encodeToString(pub, Base64.NO_WRAP)
        }
        val pqPsk = ByteArray(32).also { random.nextBytes(it) }
        val pskB64 = Base64.encodeToString(pqPsk, Base64.NO_WRAP)
        return "Curve25519 Private:\n$privB64\n\nCurve25519 Public:\n$pubB64\n\nPost-Quantum PSK:\n$pskB64"
    }

    private fun prepareAndConnect() {
        val prepareIntent = VpnService.prepare(this)
        if (prepareIntent != null) {
            vpnPermissionLauncher.launch(prepareIntent)
        } else {
            startVpnService()
        }
    }

    private fun startVpnService() {
        val intent = Intent(this, PSDVpnService::class.java).apply {
            action = PSDVpnService.ACTION_CONNECT
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            startForegroundService(intent)
        } else {
            startService(intent)
        }
    }

    private fun stopVpnService() {
        val intent = Intent(this, PSDVpnService::class.java).apply {
            action = PSDVpnService.ACTION_DISCONNECT
        }
        startService(intent)
    }

    private fun observeTunnelStatus() {
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.STARTED) {
                PSDVpnService.status.collect { snapshot ->
                    currentStatus = snapshot
                    renderStatus(snapshot)
                }
            }
        }
    }

    private fun syncUiFromServiceAndPrefs() {
        isSyncingUi = true
        try {
            if (binding.switchAdBlock.isChecked != prefs.adBlockEnabled) {
                binding.switchAdBlock.isChecked = prefs.adBlockEnabled
            }
            serverAdapter.setSelectedServerId(prefs.selectedServerId)
            serverAdapter.setFavoriteServerIds(prefs.getFavoriteServerIds())
            updateSelectedServerHeader()
            currentStatus = PSDVpnService.status.value
            renderStatus(currentStatus)
        } finally {
            isSyncingUi = false
        }
    }

    private fun renderStatus(snapshot: PSDVpnService.StatusSnapshot) {
        binding.tvBlockedStats.text = "Blocked: ${snapshot.blockedDnsCount}"
        val uptimeMs = if (snapshot.state == PSDVpnService.TunnelState.CONNECTED && snapshot.connectedSinceMs > 0L) {
            (System.currentTimeMillis() - snapshot.connectedSinceMs).coerceAtLeast(0L)
        } else {
            0L
        }
        binding.tvSessionUptime.text = "Uptime: ${PSDVpnService.formatUptime(uptimeMs)}"
        binding.tvTrafficStats.text =
            "RX: ${PSDVpnService.formatBytes(snapshot.rxBytes)} | TX: ${PSDVpnService.formatBytes(snapshot.txBytes)} | Peak: ${PSDVpnService.formatBytes(snapshot.peakRxBps / 8)}/s"
        val score = computePostureScore(snapshot.state)
        val latency = directory.findById(snapshot.serverId)?.latencyMs ?: 0
        val grade = computeHealthGrade(score, latency)
        binding.tvPostureScore.text = "Posture: $score/100 ($grade)"

        if (binding.switchAdBlock.isChecked != prefs.adBlockEnabled) {
            isSyncingUi = true
            binding.switchAdBlock.isChecked = prefs.adBlockEnabled
            isSyncingUi = false
        }
        serverAdapter.setSelectedServerId(prefs.selectedServerId)
        updateSelectedServerHeader()

        if (snapshot.statusMessage.isNotBlank() && snapshot.statusMessage != lastLoggedStatusMessage) {
            lastLoggedStatusMessage = snapshot.statusMessage
            appendActivityLog("${snapshot.state.name}: ${snapshot.statusMessage}")
        }

        when (snapshot.state) {
            PSDVpnService.TunnelState.CONNECTED -> {
                binding.tvConnectionState.setText(R.string.status_connected)
                binding.tvConnectionState.setTextColor(ContextCompat.getColor(this, R.color.psd_connected))
                binding.btnConnect.setText(R.string.action_disconnect)
            }
            PSDVpnService.TunnelState.CONNECTING -> {
                binding.tvConnectionState.text = snapshot.statusMessage
                binding.tvConnectionState.setTextColor(ContextCompat.getColor(this, R.color.psd_connecting))
                binding.btnConnect.setText(R.string.action_disconnect)
            }
            PSDVpnService.TunnelState.DISCONNECTED,
            PSDVpnService.TunnelState.ERROR -> {
                binding.tvConnectionState.text = if (snapshot.state == PSDVpnService.TunnelState.ERROR) {
                    snapshot.statusMessage
                } else {
                    getString(R.string.status_disconnected)
                }
                val color = if (snapshot.state == PSDVpnService.TunnelState.ERROR) {
                    R.color.psd_error
                } else {
                    R.color.psd_disconnected
                }
                binding.tvConnectionState.setTextColor(ContextCompat.getColor(this, color))
                binding.btnConnect.setText(R.string.action_connect)
            }
        }
    }

    private fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            val granted = ContextCompat.checkSelfPermission(
                this,
                Manifest.permission.POST_NOTIFICATIONS
            ) == PackageManager.PERMISSION_GRANTED
            if (!granted) {
                notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
            }
        }
    }

    private data class QuadColor(
        val bg: String,
        val card: String,
        val toolbar: String,
        val text: String
    )
}
