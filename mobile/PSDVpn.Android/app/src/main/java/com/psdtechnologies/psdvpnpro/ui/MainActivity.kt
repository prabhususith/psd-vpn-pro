package com.psdtechnologies.psdvpnpro.ui

import android.Manifest
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.net.VpnService
import android.os.Build
import android.os.Bundle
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
import kotlinx.coroutines.launch

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private lateinit var prefs: VpnPreferences
    private lateinit var directory: ServerDirectory
    private lateinit var serverAdapter: ServerAdapter

    private var currentStatus: PSDVpnService.StatusSnapshot = PSDVpnService.StatusSnapshot()
    private var isSyncingUi = false
    private var isReceiverRegistered = false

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
        setupProtocolChips()
        setupControls()
        setupServerList()
        observeTunnelStatus()
        requestNotificationPermissionIfNeeded()
        updateSelectedServerHeader()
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

    private fun setupControls() {
        binding.switchKillSwitch.isChecked = prefs.killSwitchEnabled
        binding.switchKillSwitch.setOnCheckedChangeListener { _, isChecked ->
            prefs.killSwitchEnabled = isChecked
        }

        binding.switchAdBlock.isChecked = prefs.adBlockEnabled
        binding.switchAdBlock.setOnCheckedChangeListener { _, isChecked ->
            if (isSyncingUi) return@setOnCheckedChangeListener
            prefs.adBlockEnabled = isChecked
        }

        binding.btnPrivateDns.text = "DNS: ${prefs.privateDns}"
        binding.btnPrivateDns.setOnClickListener {
            showPrivateDnsPicker()
        }

        binding.btnSplitTunnel.setOnClickListener {
            startActivity(Intent(this, SplitTunnelActivity::class.java))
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
        }
    }

    private fun setupServerList() {
        serverAdapter = ServerAdapter(prefs.selectedServerId) { server ->
            selectServer(server)
        }
        binding.rvServers.layoutManager = LinearLayoutManager(this)
        binding.rvServers.adapter = serverAdapter
        binding.rvServers.setHasFixedSize(true)

        binding.etSearchServers.doAfterTextChanged {
            applyServerFilter()
        }
        applyServerFilter()
    }

    private fun applyServerFilter() {
        val query = binding.etSearchServers.text?.toString().orEmpty()
        val filtered = directory.filter(query = query, protocol = prefs.selectedProtocol)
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
                "${prefs.selectedProtocol.displayName} | ${server.latencyMs} ms | Load ${server.loadPercent}%"
        }
    }

    private fun showPrivateDnsPicker() {
        val options = arrayOf(
            "1.1.1.1 (Cloudflare)",
            "9.9.9.9 (Quad9)",
            "94.140.14.14 (AdGuard DNS)"
        )
        val ips = arrayOf("1.1.1.1", "9.9.9.9", "94.140.14.14")
        val currentIdx = ips.indexOf(prefs.privateDns).coerceAtLeast(0)

        MaterialAlertDialogBuilder(this)
            .setTitle(R.string.label_private_dns)
            .setSingleChoiceItems(options, currentIdx) { dialog, which ->
                val selectedIp = ips[which]
                prefs.privateDns = selectedIp
                binding.btnPrivateDns.text = "DNS: $selectedIp"
                dialog.dismiss()
            }
            .setNegativeButton(android.R.string.cancel, null)
            .show()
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
            updateSelectedServerHeader()
            currentStatus = PSDVpnService.status.value
            renderStatus(currentStatus)
        } finally {
            isSyncingUi = false
        }
    }

    private fun renderStatus(snapshot: PSDVpnService.StatusSnapshot) {
        binding.tvBlockedStats.text = "Blocked Trackers: ${snapshot.blockedDnsCount}"
        val uptimeMs = if (snapshot.state == PSDVpnService.TunnelState.CONNECTED && snapshot.connectedSinceMs > 0L) {
            (System.currentTimeMillis() - snapshot.connectedSinceMs).coerceAtLeast(0L)
        } else {
            0L
        }
        binding.tvSessionUptime.text = "Uptime: ${PSDVpnService.formatUptime(uptimeMs)}"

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
                binding.tvConnectionState.setText(R.string.status_connecting)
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
}
