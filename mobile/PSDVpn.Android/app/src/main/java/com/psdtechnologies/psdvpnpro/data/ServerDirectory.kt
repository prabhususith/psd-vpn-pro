package com.psdtechnologies.psdvpnpro.data

import android.content.Context
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONArray
import java.io.BufferedReader
import java.io.InputStreamReader

class ServerDirectory(private val servers: List<ServerLocation>) {

    fun all(): List<ServerLocation> = servers

    fun size(): Int = servers.size

    fun findById(id: String): ServerLocation? = servers.firstOrNull { it.id == id }

    fun fastest(protocol: VpnProtocol? = null): ServerLocation? {
        val candidates = if (protocol == null) {
            servers
        } else {
            servers.filter { protocol in it.protocols }
        }
        val working = candidates.filter { it.isVerifiedWorking }
        val pool = if (working.isNotEmpty()) working else candidates
        return pool.minByOrNull { it.latencyMs }
    }

    fun countries(): List<String> {
        return servers.asSequence()
            .map { it.country }
            .distinct()
            .sorted()
            .toList()
    }

    fun withUpdatedLatencies(updatedLatencies: Map<String, Int>): ServerDirectory {
        if (updatedLatencies.isEmpty()) return this
        val updated = servers.map { server ->
            val newLatency = updatedLatencies[server.id]
            if (newLatency != null) server.copy(latencyMs = newLatency) else server
        }
        return ServerDirectory(updated)
    }

    fun filter(
        query: String = "",
        protocol: VpnProtocol? = null,
        maxLatencyMs: Int? = null,
        workingOnly: Boolean = false,
        favoritesOnly: Boolean = false,
        favoriteIds: Set<String> = emptySet(),
        countryFilter: String? = null
    ): List<ServerLocation> {
        val normalizedQuery = query.trim().lowercase()
        val normalizedCountry = countryFilter?.trim().orEmpty()
        return servers.asSequence()
            .filter { server ->
                if (protocol != null && protocol !in server.protocols) return@filter false
                if (maxLatencyMs != null && server.latencyMs > maxLatencyMs) return@filter false
                if (workingOnly && !server.isVerifiedWorking) return@filter false
                if (favoritesOnly && server.id !in favoriteIds) return@filter false
                if (normalizedCountry.isNotEmpty() &&
                    !normalizedCountry.equals("All Regions", ignoreCase = true) &&
                    !server.country.equals(normalizedCountry, ignoreCase = true)
                ) {
                    return@filter false
                }
                if (normalizedQuery.isNotEmpty()) {
                    val matchesCountry = server.country.lowercase().contains(normalizedQuery)
                    val matchesState = server.stateOrCity.lowercase().contains(normalizedQuery)
                    val matchesCode = server.countryCode.lowercase().contains(normalizedQuery)
                    if (!matchesCountry && !matchesState && !matchesCode) return@filter false
                }
                true
            }
            .sortedWith(
                compareByDescending<ServerLocation> { it.isVerifiedWorking }
                    .thenBy { it.latencyMs }
                    .thenBy { it.country }
            )
            .toList()
    }

    companion object {
        private const val ASSET_FILE = "locations.index.json"

        fun empty(): ServerDirectory = ServerDirectory(emptyList())

        suspend fun loadFromAssetsAsync(context: Context): ServerDirectory = withContext(Dispatchers.IO) {
            loadFromAssets(context)
        }

        fun loadFromAssets(context: Context): ServerDirectory {
            val json = context.assets.open(ASSET_FILE).use { stream ->
                BufferedReader(InputStreamReader(stream, Charsets.UTF_8)).readText()
            }
            return fromJson(json)
        }

        fun fromJson(jsonString: String): ServerDirectory {
            val array = JSONArray(jsonString)
            val list = ArrayList<ServerLocation>(array.length())
            for (i in 0 until array.length()) {
                val obj = array.getJSONObject(i)
                val protoArray = obj.optJSONArray("protocols")
                val protocols = if (protoArray != null && protoArray.length() > 0) {
                    val parsed = ArrayList<VpnProtocol>(protoArray.length())
                    for (j in 0 until protoArray.length()) {
                        parsed.add(VpnProtocol.fromString(protoArray.optString(j)))
                    }
                    parsed
                } else {
                    listOf(VpnProtocol.WIREGUARD, VpnProtocol.AMNEZIA_WG, VpnProtocol.OPENVPN, VpnProtocol.SING_BOX)
                }

                list.add(
                    ServerLocation(
                        id = obj.getString("id"),
                        country = obj.getString("country"),
                        countryCode = obj.optString("countryCode", "UN"),
                        stateOrCity = obj.optString("stateOrCity", ""),
                        host = obj.getString("host"),
                        port = obj.optInt("port", 51820),
                        latencyMs = obj.optInt("latencyMs", 100),
                        loadPercent = obj.optInt("loadPercent", 25),
                        protocols = protocols,
                        isRecommended = obj.optBoolean("recommended", false),
                        isVerifiedWorking = obj.optBoolean("isVerifiedWorking", false),
                        liveExitRelays = obj.optInt("liveExitRelays", 0)
                    )
                )
            }
            return ServerDirectory(list)
        }
    }
}
