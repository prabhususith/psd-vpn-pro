package com.psdtechnologies.psdvpnpro.data

enum class VpnProtocol(val displayName: String, val defaultPort: Int) {
    WIREGUARD("WireGuard", 51820),
    AMNEZIA_WG("AmneziaWG", 51821),
    OPENVPN("OpenVPN", 1194),
    SING_BOX("Sing-box", 443);

    companion object {
        fun fromString(value: String?): VpnProtocol {
            if (value.isNullOrBlank()) return WIREGUARD
            return entries.firstOrNull {
                it.name.equals(value, ignoreCase = true) ||
                    it.displayName.equals(value, ignoreCase = true)
            } ?: WIREGUARD
        }
    }
}

data class ServerLocation(
    val id: String,
    val country: String,
    val countryCode: String,
    val stateOrCity: String,
    val host: String,
    val port: Int,
    val latencyMs: Int,
    val loadPercent: Int,
    val protocols: List<VpnProtocol>,
    val isRecommended: Boolean = false,
    val isVerifiedWorking: Boolean = false,
    val liveExitRelays: Int = 0
) {
    fun displayTitle(): String = if (stateOrCity.isBlank()) {
        country
    } else {
        "$country - $stateOrCity"
    }

    fun statusLabel(): String = if (isVerifiedWorking) {
        "Working ($liveExitRelays exits)"
    } else {
        "Standby"
    }
}
