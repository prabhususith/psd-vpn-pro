package com.psdtechnologies.psdvpnpro.data

import android.content.Context
import android.content.SharedPreferences

class VpnPreferences(private val prefs: SharedPreferences) {

    constructor(context: Context) : this(
        context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    )

    var killSwitchEnabled: Boolean
        get() = prefs.getBoolean(KEY_KILL_SWITCH, true)
        set(value) = prefs.edit().putBoolean(KEY_KILL_SWITCH, value).apply()

    var adBlockEnabled: Boolean
        get() = prefs.getBoolean(KEY_AD_BLOCK, true)
        set(value) = prefs.edit().putBoolean(KEY_AD_BLOCK, value).apply()

    var alwaysOnAutoConnect: Boolean
        get() = prefs.getBoolean(KEY_ALWAYS_ON, false)
        set(value) = prefs.edit().putBoolean(KEY_ALWAYS_ON, value).apply()

    var privateDns: String
        get() = prefs.getString(KEY_PRIVATE_DNS, DEFAULT_DNS) ?: DEFAULT_DNS
        set(value) {
            val sanitized = value.trim().ifEmpty { DEFAULT_DNS }
            prefs.edit().putString(KEY_PRIVATE_DNS, sanitized).apply()
        }

    var selectedProtocol: VpnProtocol
        get() = VpnProtocol.fromString(prefs.getString(KEY_PROTOCOL, VpnProtocol.WIREGUARD.name))
        set(value) = prefs.edit().putString(KEY_PROTOCOL, value.name).apply()

    var selectedServerId: String
        get() = prefs.getString(KEY_SERVER_ID, DEFAULT_SERVER_ID) ?: DEFAULT_SERVER_ID
        set(value) = prefs.edit().putString(KEY_SERVER_ID, value).apply()

    fun getDisallowedPackages(): Set<String> {
        return prefs.getStringSet(KEY_DISALLOWED_PACKAGES, emptySet())?.toSet() ?: emptySet()
    }

    fun setDisallowedPackages(packages: Set<String>) {
        prefs.edit().putStringSet(KEY_DISALLOWED_PACKAGES, packages.toSet()).apply()
    }

    fun toggleDisallowedPackage(packageName: String): Boolean {
        val current = getDisallowedPackages().toMutableSet()
        val added = if (current.contains(packageName)) {
            current.remove(packageName)
            false
        } else {
            current.add(packageName)
            true
        }
        setDisallowedPackages(current)
        return added
    }

    companion object {
        const val PREFS_NAME = "psd_vpn_pro_prefs"
        const val DEFAULT_DNS = "1.1.1.1"
        const val DEFAULT_SERVER_ID = "in-chennai-01"

        private const val KEY_KILL_SWITCH = "kill_switch_enabled"
        private const val KEY_AD_BLOCK = "ad_block_enabled"
        private const val KEY_ALWAYS_ON = "always_on_auto_connect"
        private const val KEY_PRIVATE_DNS = "private_dns"
        private const val KEY_PROTOCOL = "selected_protocol"
        private const val KEY_SERVER_ID = "selected_server_id"
        private const val KEY_DISALLOWED_PACKAGES = "disallowed_packages"
    }
}
