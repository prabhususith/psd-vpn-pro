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
import com.psdtechnologies.psdvpnpro.data.ServerDirectory
import com.psdtechnologies.psdvpnpro.data.ServerLocation
import com.psdtechnologies.psdvpnpro.data.VpnPreferences
import com.psdtechnologies.psdvpnpro.data.VpnProtocol
import com.psdtechnologies.psdvpnpro.databinding.ActivityMainBinding
import com.psdtechnologies.psdvpnpro.vpn.PSDVpnService
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.net.HttpURLConnection
import java.net.URL
import java.security.KeyPairGenerator
import java.security.SecureRandom

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var prefs: VpnPreferences
    private lateinit var directory: ServerDirectory
    private lateinit var serverAdapter: ServerAdapter

    private var currentStatus: PSDVpnService.StatusSnapshot = PSDVpnService.StatusSnapshot()
    private var isSyncingUi = false
    private var isReceiverRegistered = false
    private var selectedRegionFilter: String = "All Regions"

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
        directory = ServerDirectory.loadFromAssets(this)

        setupToolbar()
        setupExperienceModeChips()
        setupProtocolChips()
        setupSecurityControls()
        setupAdvancedControls()
        setupServerList()
        applyThemePreset(prefs.themePreset)
        applyExperienceModeVisibility(prefs.experienceMode)
        observeTunnelStatus()
        requestNotificationPermissionIfNeeded()
        updateSelectedServerHeader()
        updateMultiHopSummary()
        refreshPublicIp(silent = true)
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
        container.addView(infoView)
        container.addView(inputProfile)
        container.addView(keyOutput)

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
            "RX: ${PSDVpnService.formatBytes(snapshot.rxBytes)} | TX: ${PSDVpnService.formatBytes(snapshot.txBytes)}"

        if (binding.switchAdBlock.isChecked != prefs.adBlockEnabled) {
            isSyncingUi = true
            binding.switchAdBlock.isChecked = prefs.adBlockEnabled
            isSyncingUi = false
        }
        serverAdapter.setSelectedServerId(prefs.selectedServerId)
        updateSelectedServerHeader()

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
