package com.psdtechnologies.psdvpnpro.vpn

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.net.VpnService
import android.os.Build
import android.util.Log
import com.psdtechnologies.psdvpnpro.data.VpnPreferences

class VpnBootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent?) {
        if (intent?.action != Intent.ACTION_BOOT_COMPLETED) return

        val prefs = VpnPreferences(context)
        if (!prefs.alwaysOnAutoConnect) return

        // Only start automatically if VPN permission was already granted by the user
        if (VpnService.prepare(context) != null) {
            Log.i(TAG, "Skipping auto-connect on boot: VPN permission not granted")
            return
        }

        val serviceIntent = Intent(context, PSDVpnService::class.java).apply {
            action = PSDVpnService.ACTION_CONNECT
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            context.startForegroundService(serviceIntent)
        } else {
            context.startService(serviceIntent)
        }
    }

    companion object {
        private const val TAG = "VpnBootReceiver"
    }
}
