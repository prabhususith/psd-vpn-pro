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

    var experienceMode: String
        get() = prefs.getString(KEY_EXPERIENCE_MODE, MODE_RECOMMENDED) ?: MODE_RECOMMENDED
        set(value) {
            val normalized = if (value in EXPERIENCE_MODES) value else MODE_RECOMMENDED
            prefs.edit().putString(KEY_EXPERIENCE_MODE, normalized).apply()
        }

    var themePreset: String
        get() = prefs.getString(KEY_THEME_PRESET, THEME_DEFAULT_DARK) ?: THEME_DEFAULT_DARK
        set(value) {
            val normalized = if (value in THEME_PRESETS) value else THEME_DEFAULT_DARK
            prefs.edit().putString(KEY_THEME_PRESET, normalized).apply()
        }

    var dnsPrivacyMode: String
        get() = prefs.getString(KEY_DNS_PRIVACY_MODE, DNS_MODE_DOH) ?: DNS_MODE_DOH
        set(value) {
            val normalized = if (value in DNS_PRIVACY_MODES) value else DNS_MODE_DOH
            prefs.edit().putString(KEY_DNS_PRIVACY_MODE, normalized).apply()
        }

    var blockAds: Boolean
        get() = prefs.getBoolean(KEY_BLOCK_ADS, true)
        set(value) = prefs.edit().putBoolean(KEY_BLOCK_ADS, value).apply()

    var blockTrackers: Boolean
        get() = prefs.getBoolean(KEY_BLOCK_TRACKERS, true)
        set(value) = prefs.edit().putBoolean(KEY_BLOCK_TRACKERS, value).apply()

    var blockMalware: Boolean
        get() = prefs.getBoolean(KEY_BLOCK_MALWARE, true)
        set(value) = prefs.edit().putBoolean(KEY_BLOCK_MALWARE, value).apply()

    var blockPhishing: Boolean
        get() = prefs.getBoolean(KEY_BLOCK_PHISHING, true)
        set(value) = prefs.edit().putBoolean(KEY_BLOCK_PHISHING, value).apply()

    var ipv6GuardEnabled: Boolean
        get() = prefs.getBoolean(KEY_IPV6_GUARD, true)
        set(value) = prefs.edit().putBoolean(KEY_IPV6_GUARD, value).apply()

    var webRtcGuardEnabled: Boolean
        get() = prefs.getBoolean(KEY_WEBRTC_GUARD, true)
        set(value) = prefs.edit().putBoolean(KEY_WEBRTC_GUARD, value).apply()

    var ephemeralRamOnly: Boolean
        get() = prefs.getBoolean(KEY_EPHEMERAL_RAM_ONLY, false)
        set(value) = prefs.edit().putBoolean(KEY_EPHEMERAL_RAM_ONLY, value).apply()

    var workingOnlyFilter: Boolean
        get() = prefs.getBoolean(KEY_WORKING_ONLY, false)
        set(value) = prefs.edit().putBoolean(KEY_WORKING_ONLY, value).apply()

    var favoritesOnlyFilter: Boolean
        get() = prefs.getBoolean(KEY_FAVORITES_ONLY, false)
        set(value) = prefs.edit().putBoolean(KEY_FAVORITES_ONLY, value).apply()

    var multiHopEntryId: String
        get() = prefs.getString(KEY_MULTIHOP_ENTRY, "") ?: ""
        set(value) = prefs.edit().putString(KEY_MULTIHOP_ENTRY, value).apply()

    var multiHopExitId: String
        get() = prefs.getString(KEY_MULTIHOP_EXIT, "") ?: ""
        set(value) = prefs.edit().putString(KEY_MULTIHOP_EXIT, value).apply()

    var importedProfilesCount: Int
        get() = prefs.getInt(KEY_IMPORTED_PROFILES_COUNT, 0)
        set(value) = prefs.edit().putInt(KEY_IMPORTED_PROFILES_COUNT, value).apply()

    var lastImportedProfileName: String
        get() = prefs.getString(KEY_LAST_IMPORTED_PROFILE, "") ?: ""
        set(value) = prefs.edit().putString(KEY_LAST_IMPORTED_PROFILE, value).apply()

    fun getFavoriteServerIds(): Set<String> {
        return prefs.getStringSet(KEY_FAVORITE_SERVERS, emptySet())?.toSet() ?: emptySet()
    }

    fun setFavoriteServerIds(ids: Set<String>) {
        prefs.edit().putStringSet(KEY_FAVORITE_SERVERS, ids.toSet()).apply()
    }

    fun toggleFavoriteServer(serverId: String): Boolean {
        val current = getFavoriteServerIds().toMutableSet()
        val added = if (current.contains(serverId)) {
            current.remove(serverId)
            false
        } else {
            current.add(serverId)
            true
        }
        setFavoriteServerIds(current)
        return added
    }

    fun getDisallowedPackages(): Set<String> {
        return prefs.getStringSet(KEY_DISALLOWED_PACKAGES, emptySet())?.toSet() ?: emptySet()
    }

    fun getCustomDnsAllowlist(): Set<String> {
        return prefs.getStringSet(KEY_CUSTOM_DNS_ALLOWLIST, emptySet())?.toSet() ?: emptySet()
    }

    fun addCustomDnsAllow(domain: String) {
        val norm = domain.trim().lowercase()
        if (norm.isEmpty()) return
        val allow = getCustomDnsAllowlist().toMutableSet().apply { add(norm) }
        val deny = getCustomDnsDenylist().toMutableSet().apply { remove(norm) }
        prefs.edit()
            .putStringSet(KEY_CUSTOM_DNS_ALLOWLIST, allow)
            .putStringSet(KEY_CUSTOM_DNS_DENYLIST, deny)
            .apply()
    }

    fun getCustomDnsDenylist(): Set<String> {
        return prefs.getStringSet(KEY_CUSTOM_DNS_DENYLIST, emptySet())?.toSet() ?: emptySet()
    }

    fun addCustomDnsDeny(domain: String) {
        val norm = domain.trim().lowercase()
        if (norm.isEmpty()) return
        val deny = getCustomDnsDenylist().toMutableSet().apply { add(norm) }
        val allow = getCustomDnsAllowlist().toMutableSet().apply { remove(norm) }
        prefs.edit()
            .putStringSet(KEY_CUSTOM_DNS_DENYLIST, deny)
            .putStringSet(KEY_CUSTOM_DNS_ALLOWLIST, allow)
            .apply()
    }

    var autoRotateMinutes: Int
        get() = prefs.getInt(KEY_AUTO_ROTATE_MINUTES, 0)
        set(value) = prefs.edit().putInt(KEY_AUTO_ROTATE_MINUTES, value.coerceAtLeast(0)).apply()

    var autoDisconnectMinutes: Int
        get() = prefs.getInt(KEY_AUTO_DISCONNECT_MINUTES, 0)
        set(value) = prefs.edit().putInt(KEY_AUTO_DISCONNECT_MINUTES, value.coerceAtLeast(0)).apply()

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

        const val MODE_BASIC = "Basic"
        const val MODE_MODERATE = "Moderate"
        const val MODE_RECOMMENDED = "Recommended"
        const val MODE_ADVANCED = "Advanced"
        val EXPERIENCE_MODES = listOf(MODE_BASIC, MODE_MODERATE, MODE_RECOMMENDED, MODE_ADVANCED)

        const val THEME_DEFAULT_DARK = "Default Dark"
        const val THEME_NORDIC = "Nordic"
        const val THEME_EMERALD = "Emerald"
        const val THEME_LIGHT = "Light"
        const val THEME_HIGH_CONTRAST = "High Contrast"
        val THEME_PRESETS = listOf(
            THEME_DEFAULT_DARK,
            THEME_NORDIC,
            THEME_EMERALD,
            THEME_LIGHT,
            THEME_HIGH_CONTRAST
        )

        const val DNS_MODE_DOH = "DoH"
        const val DNS_MODE_DOT = "DoT"
        const val DNS_MODE_DNSCRYPT = "DNSCrypt"
        const val DNS_MODE_CUSTOM = "Custom"
        val DNS_PRIVACY_MODES = listOf(DNS_MODE_DOH, DNS_MODE_DOT, DNS_MODE_DNSCRYPT, DNS_MODE_CUSTOM)

        private const val KEY_KILL_SWITCH = "kill_switch_enabled"
        private const val KEY_AD_BLOCK = "ad_block_enabled"
        private const val KEY_ALWAYS_ON = "always_on_auto_connect"
        private const val KEY_PRIVATE_DNS = "private_dns"
        private const val KEY_PROTOCOL = "selected_protocol"
        private const val KEY_SERVER_ID = "selected_server_id"
        private const val KEY_DISALLOWED_PACKAGES = "disallowed_packages"
        private const val KEY_EXPERIENCE_MODE = "experience_mode"
        private const val KEY_THEME_PRESET = "theme_preset"
        private const val KEY_DNS_PRIVACY_MODE = "dns_privacy_mode"
        private const val KEY_BLOCK_ADS = "block_ads"
        private const val KEY_BLOCK_TRACKERS = "block_trackers"
        private const val KEY_BLOCK_MALWARE = "block_malware"
        private const val KEY_BLOCK_PHISHING = "block_phishing"
        private const val KEY_IPV6_GUARD = "ipv6_guard_enabled"
        private const val KEY_WEBRTC_GUARD = "webrtc_guard_enabled"
        private const val KEY_EPHEMERAL_RAM_ONLY = "ephemeral_ram_only"
        private const val KEY_WORKING_ONLY = "working_only_filter"
        private const val KEY_FAVORITES_ONLY = "favorites_only_filter"
        private const val KEY_FAVORITE_SERVERS = "favorite_server_ids"
        private const val KEY_MULTIHOP_ENTRY = "multihop_entry_id"
        private const val KEY_MULTIHOP_EXIT = "multihop_exit_id"
        private const val KEY_IMPORTED_PROFILES_COUNT = "imported_profiles_count"
        private const val KEY_LAST_IMPORTED_PROFILE = "last_imported_profile"
        private const val KEY_CUSTOM_DNS_ALLOWLIST = "custom_dns_allowlist"
        private const val KEY_CUSTOM_DNS_DENYLIST = "custom_dns_denylist"
        private const val KEY_AUTO_ROTATE_MINUTES = "auto_rotate_minutes"
        private const val KEY_AUTO_DISCONNECT_MINUTES = "auto_disconnect_minutes"
    }
}
