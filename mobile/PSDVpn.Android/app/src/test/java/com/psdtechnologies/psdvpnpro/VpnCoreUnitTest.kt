package com.psdtechnologies.psdvpnpro

import android.content.SharedPreferences
import com.psdtechnologies.psdvpnpro.data.DnsBlocker
import com.psdtechnologies.psdvpnpro.data.ServerDirectory
import com.psdtechnologies.psdvpnpro.data.ServerLocation
import com.psdtechnologies.psdvpnpro.data.VpnPreferences
import com.psdtechnologies.psdvpnpro.data.VpnProtocol
import com.psdtechnologies.psdvpnpro.vpn.PSDVpnService
import com.psdtechnologies.psdvpnpro.vpn.PacketBufferPool
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File

class VpnCoreUnitTest {

    @Test
    fun dnsBlocker_blocksExactAndSubdomains_andRespectsAllowlist() {
        val blocker = DnsBlocker()
        assertTrue(blocker.isBlocked("doubleclick.net"))
        assertTrue(blocker.isBlocked("metrics.doubleclick.net"))
        assertTrue(blocker.isBlocked("AD.XIAOMI.COM."))
        assertFalse(blocker.isBlocked("example.org"))

        blocker.allowDomain("metrics.doubleclick.net")
        assertFalse(blocker.isBlocked("metrics.doubleclick.net"))
        assertEquals(3, blocker.getBlockedHitCount())
    }

    @Test
    fun dnsBlocker_extractsDomainFromUdpDnsQuery() {
        // 12-byte DNS header + QNAME "ads.facebook.com" + QTYPE/QCLASS
        val qname = byteArrayOf(
            3, 'a'.code.toByte(), 'd'.code.toByte(), 's'.code.toByte(),
            8, 'f'.code.toByte(), 'a'.code.toByte(), 'c'.code.toByte(), 'e'.code.toByte(),
            'b'.code.toByte(), 'o'.code.toByte(), 'o'.code.toByte(), 'k'.code.toByte(),
            3, 'c'.code.toByte(), 'o'.code.toByte(), 'm'.code.toByte(),
            0
        )
        val dnsPayload = ByteArray(12 + qname.size + 4)
        System.arraycopy(qname, 0, dnsPayload, 12, qname.size)

        val extracted = DnsBlocker.extractDnsQueryDomain(dnsPayload, dnsPayload.size)
        assertEquals("ads.facebook.com", extracted)
        assertNull(DnsBlocker.extractDnsQueryDomain(ByteArray(8), 8))
    }

    @Test
    fun serverDirectory_parsesBundledLocationsAndFilters() {
        val assetFile = File("src/main/assets/locations.index.json").let {
            if (it.exists()) it else File("app/src/main/assets/locations.index.json")
        }
        assertTrue("Expected locations.index.json to exist", assetFile.exists())

        val directory = ServerDirectory.fromJson(assetFile.readText(Charsets.UTF_8))
        assertTrue("Expected at least 100 locations", directory.size() >= 100)

        val chennai = directory.filter(query = "Chennai", protocol = VpnProtocol.WIREGUARD)
        assertTrue(chennai.any { it.id == "in-chennai-01" })

        val lowLatency = directory.filter(maxLatencyMs = 30)
        assertTrue(lowLatency.isNotEmpty())
        assertTrue(lowLatency.all { it.latencyMs <= 30 })

        val fastest = directory.fastest(VpnProtocol.AMNEZIA_WG)
        assertNotNull(fastest)
        assertTrue(fastest!!.isVerifiedWorking)

        val workingOnly = directory.filter(workingOnly = true)
        assertTrue(workingOnly.isNotEmpty())
        assertTrue(workingOnly.all { it.isVerifiedWorking })

        val favOnly = directory.filter(
            favoritesOnly = true,
            favoriteIds = setOf("in-chennai-01")
        )
        assertEquals(1, favOnly.size)
        assertEquals("in-chennai-01", favOnly.first().id)
    }

    @Test
    fun packetBufferPool_reuses16KiBBuffersAndBoundsCapacity() {
        val pool = PacketBufferPool(bufferSizeBytes = 16384, maxPoolCapacity = 2)
        val b1 = pool.acquire()
        val b2 = pool.acquire()
        val b3 = pool.acquire()
        assertEquals(16384, b1.size)

        pool.release(b1)
        pool.release(b2)
        pool.release(b3) // Should be dropped because maxPoolCapacity = 2
        assertEquals(2, pool.pooledCount())

        val reacquired = pool.acquire()
        assertSame(b1, reacquired)

        // Wrong-sized buffers must not be pooled
        pool.release(ByteArray(512))
        assertEquals(1, pool.pooledCount())
    }

    @Test
    fun packetBufferPool_validatesCidrAndIpv4UdpDnsBounds() {
        assertTrue(PacketBufferPool.isValidIpv4Cidr("10.8.0.2/24"))
        assertTrue(PacketBufferPool.isValidIpv4Cidr("0.0.0.0/0"))
        assertFalse(PacketBufferPool.isValidIpv4Cidr("10.8.0.2/33"))
        assertFalse(PacketBufferPool.isValidIpv4Cidr("999.0.0.1/24"))
        assertFalse(PacketBufferPool.isValidIpv4Cidr("10.8.0.2"))

        // Minimal 20-byte IPv4 + 8-byte UDP (dst port 53) + 14-byte DNS payload = 42 bytes
        val packet = ByteArray(42)
        packet[0] = 0x45.toByte() // IPv4, IHL=5 (20 bytes)
        packet[9] = 17 // UDP
        packet[22] = 0 // dst port high byte
        packet[23] = 53 // dst port low byte
        packet[24] = 0 // UDP length high byte
        packet[25] = 22 // UDP length = 8 + 14

        val range = PacketBufferPool.extractIpv4UdpDnsPayloadRange(packet, packet.size)
        assertNotNull(range)
        assertEquals(28, range!!.first)
        assertEquals(14, range.second)

        // Non-DNS port (443) returns null
        packet[22] = 0x01
        packet[23] = 0xBB.toByte()
        assertNull(PacketBufferPool.extractIpv4UdpDnsPayloadRange(packet, packet.size))
    }

    @Test
    fun vpnPreferences_storesSettingsAndSplitTunnelPackages() {
        val prefs = VpnPreferences(InMemorySharedPreferences())
        assertTrue(prefs.killSwitchEnabled)
        assertTrue(prefs.adBlockEnabled)
        assertEquals("1.1.1.1", prefs.privateDns)
        assertEquals(VpnProtocol.WIREGUARD, prefs.selectedProtocol)

        prefs.killSwitchEnabled = false
        prefs.adBlockEnabled = false
        prefs.privateDns = "   "
        assertEquals("1.1.1.1", prefs.privateDns)

        prefs.privateDns = "9.9.9.9"
        prefs.selectedProtocol = VpnProtocol.SING_BOX
        assertFalse(prefs.killSwitchEnabled)
        assertFalse(prefs.adBlockEnabled)
        assertEquals("9.9.9.9", prefs.privateDns)
        assertEquals(VpnProtocol.SING_BOX, prefs.selectedProtocol)

        assertTrue(prefs.toggleDisallowedPackage("com.android.chrome"))
        assertTrue(prefs.getDisallowedPackages().contains("com.android.chrome"))
        assertFalse(prefs.toggleDisallowedPackage("com.android.chrome"))
        assertFalse(prefs.getDisallowedPackages().contains("com.android.chrome"))

        // PC parity preferences
        assertEquals(VpnPreferences.MODE_RECOMMENDED, prefs.experienceMode)
        prefs.experienceMode = VpnPreferences.MODE_ADVANCED
        assertEquals(VpnPreferences.MODE_ADVANCED, prefs.experienceMode)

        prefs.themePreset = VpnPreferences.THEME_NORDIC
        assertEquals(VpnPreferences.THEME_NORDIC, prefs.themePreset)

        prefs.dnsPrivacyMode = VpnPreferences.DNS_MODE_DOT
        assertEquals(VpnPreferences.DNS_MODE_DOT, prefs.dnsPrivacyMode)

        assertTrue(prefs.toggleFavoriteServer("in-chennai-01"))
        assertTrue(prefs.getFavoriteServerIds().contains("in-chennai-01"))
        assertFalse(prefs.toggleFavoriteServer("in-chennai-01"))
        assertFalse(prefs.getFavoriteServerIds().contains("in-chennai-01"))

        prefs.addCustomDnsAllow("allowed-example.com")
        assertTrue(prefs.getCustomDnsAllowlist().contains("allowed-example.com"))
        prefs.addCustomDnsDeny("allowed-example.com")
        assertTrue(prefs.getCustomDnsDenylist().contains("allowed-example.com"))
        assertFalse(prefs.getCustomDnsAllowlist().contains("allowed-example.com"))

        prefs.autoRotateMinutes = 10
        prefs.autoDisconnectMinutes = 60
        assertEquals(10, prefs.autoRotateMinutes)
        assertEquals(60, prefs.autoDisconnectMinutes)
    }

    @Test
    fun qrCodeMatrix_encodeText_producesSquareFinderMatrix() {
        val matrix = com.psdtechnologies.psdvpnpro.data.QrCodeMatrix.encodeText(
            "ss://YWVzLTI1Ni1nY206cGFzc3dvcmQ=@198.51.100.1:8388#MobileNode"
        )
        assertTrue(matrix.size >= 25)
        assertEquals(matrix.size, matrix[0].size)
        assertTrue(matrix[0][0])
        assertTrue(matrix[3][3])
    }

    @Test
    fun packetBufferPool_buildsValidIpv4UdpDnsNxdomainResponse() {
        // QNAME: doubleclick.net
        val qname = byteArrayOf(
            11, 'd'.code.toByte(), 'o'.code.toByte(), 'u'.code.toByte(), 'b'.code.toByte(),
            'l'.code.toByte(), 'e'.code.toByte(), 'c'.code.toByte(), 'l'.code.toByte(),
            'i'.code.toByte(), 'c'.code.toByte(), 'k'.code.toByte(),
            3, 'n'.code.toByte(), 'e'.code.toByte(), 't'.code.toByte(),
            0
        )
        val dnsLen = 12 + qname.size + 4
        val udpLen = 8 + dnsLen
        val totalLen = 20 + udpLen
        val packet = ByteArray(totalLen)

        // IPv4 header
        packet[0] = 0x45.toByte() // v4, IHL=5
        packet[2] = ((totalLen ushr 8) and 0xFF).toByte()
        packet[3] = (totalLen and 0xFF).toByte()
        packet[8] = 64 // TTL
        packet[9] = 17 // UDP
        // Src IP: 10.8.0.2
        packet[12] = 10; packet[13] = 8; packet[14] = 0; packet[15] = 2
        // Dst IP: 10.8.0.1
        packet[16] = 10; packet[17] = 8; packet[18] = 0; packet[19] = 1

        // UDP header: srcPort = 54321 (0xD431), dstPort = 53
        packet[20] = 0xD4.toByte()
        packet[21] = 0x31.toByte()
        packet[22] = 0x00
        packet[23] = 53
        packet[24] = ((udpLen ushr 8) and 0xFF).toByte()
        packet[25] = (udpLen and 0xFF).toByte()

        // DNS header: TxID = 0x1234, RD = 1 (0x0100), QDCOUNT = 1
        packet[28] = 0x12
        packet[29] = 0x34
        packet[30] = 0x01
        packet[31] = 0x00
        packet[32] = 0x00
        packet[33] = 0x01
        System.arraycopy(qname, 0, packet, 40, qname.size)

        val dnsSlice = packet.copyOfRange(28, 28 + dnsLen)
        assertEquals("doubleclick.net", DnsBlocker.extractDomainFromDnsQuery(dnsSlice, dnsLen))

        val resp = PacketBufferPool.buildDnsNxdomainResponse(packet, packet.size)
        assertNotNull(resp)
        resp!!
        assertEquals(totalLen, resp.size)

        // Verify IPv4 src/dst swap (src=10.8.0.1, dst=10.8.0.2)
        assertEquals(10, resp[12].toInt() and 0xFF)
        assertEquals(8, resp[13].toInt() and 0xFF)
        assertEquals(0, resp[14].toInt() and 0xFF)
        assertEquals(1, resp[15].toInt() and 0xFF)
        assertEquals(10, resp[16].toInt() and 0xFF)
        assertEquals(8, resp[17].toInt() and 0xFF)
        assertEquals(0, resp[18].toInt() and 0xFF)
        assertEquals(2, resp[19].toInt() and 0xFF)

        // Verify IPv4 header checksum is valid (ones-complement sum over header including checksum == 0)
        assertEquals(0, PacketBufferPool.computeOnesComplementChecksum(resp, 0, 20))

        // Verify UDP port swap (srcPort=53, dstPort=54321)
        val respSrcPort = ((resp[20].toInt() and 0xFF) shl 8) or (resp[21].toInt() and 0xFF)
        val respDstPort = ((resp[22].toInt() and 0xFF) shl 8) or (resp[23].toInt() and 0xFF)
        assertEquals(53, respSrcPort)
        assertEquals(54321, respDstPort)

        // Verify DNS TxID preserved, QR=1, RCODE=3 (NXDOMAIN), AN/NS/AR=0
        assertEquals(0x12, resp[28].toInt() and 0xFF)
        assertEquals(0x34, resp[29].toInt() and 0xFF)
        assertTrue((resp[30].toInt() and 0x80) != 0) // QR=1
        assertEquals(3, resp[31].toInt() and 0x0F)   // RCODE=3 (NXDOMAIN)
        assertEquals(0, resp[34].toInt() and 0xFF)   // ANCOUNT hi
        assertEquals(0, resp[35].toInt() and 0xFF)   // ANCOUNT lo
    }

    @Test
    fun vpnService_notificationActionConstantsAreDistinctAndPrefixed() {
        val actions = listOf(
            PSDVpnService.ACTION_CONNECT,
            PSDVpnService.ACTION_DISCONNECT,
            PSDVpnService.ACTION_SWITCH_FASTEST,
            PSDVpnService.ACTION_SWITCH_SERVER,
            PSDVpnService.ACTION_NEW_IDENTITY,
            PSDVpnService.ACTION_TOGGLE_ADBLOCK,
            PSDVpnService.ACTION_VPN_STATE_CHANGED
        )
        assertEquals(actions.size, actions.toSet().size)
        for (action in actions) {
            assertTrue(action.startsWith("com.psdtechnologies.psdvpnpro."))
        }
        assertEquals("00:00", PSDVpnService.formatUptime(0L))
        assertEquals("01:05", PSDVpnService.formatUptime(65_000L))
        assertEquals("01:01:05", PSDVpnService.formatUptime(3_665_000L))
        assertEquals("512 B", PSDVpnService.formatBytes(512L))
        assertEquals("1.5 KB", PSDVpnService.formatBytes(1536L))
    }

    @Test
    fun vpnService_torControlPortCommandsAreFormattedCorrectly() {
        val exitCmd = PSDVpnService.formatTorExitNodesCommand("{de}")
        assertEquals(
            "AUTHENTICATE \"\"\r\nSETCONF ExitNodes={de}\r\nSIGNAL NEWNYM\r\nQUIT\r\n",
            exitCmd
        )

        val newNymCmd = PSDVpnService.formatTorNewNymCommand()
        assertEquals(
            "AUTHENTICATE \"\"\r\nSIGNAL NEWNYM\r\nQUIT\r\n",
            newNymCmd
        )

        val verifiedServer = ServerLocation(
            id = "de-fra-01",
            country = "Germany",
            countryCode = "DE",
            stateOrCity = "Frankfurt",
            host = "de-fra-01.psdtechnologies.internal",
            port = 51820,
            latencyMs = 42,
            loadPercent = 20,
            protocols = listOf(VpnProtocol.WIREGUARD),
            isVerifiedWorking = true,
            liveExitRelays = 5
        )
        assertEquals("{de}", PSDVpnService.resolveTorExitNodes(verifiedServer))

        val standbyServer = verifiedServer.copy(isVerifiedWorking = false, liveExitRelays = 1)
        assertEquals("{us},{nl},{de},{se},{ch},{fr},{gb},{sg}", PSDVpnService.resolveTorExitNodes(standbyServer))
    }

    private class InMemorySharedPreferences : SharedPreferences {
        private val map = HashMap<String, Any?>()

        override fun getAll(): MutableMap<String, *> = HashMap(map)
        override fun getString(key: String?, defValue: String?): String? = (map[key] as? String) ?: defValue
        @Suppress("UNCHECKED_CAST")
        override fun getStringSet(key: String?, defValues: MutableSet<String>?): MutableSet<String>? =
            (map[key] as? Set<String>)?.toMutableSet() ?: defValues
        override fun getInt(key: String?, defValue: Int): Int = (map[key] as? Int) ?: defValue
        override fun getLong(key: String?, defValue: Long): Long = (map[key] as? Long) ?: defValue
        override fun getFloat(key: String?, defValue: Float): Float = (map[key] as? Float) ?: defValue
        override fun getBoolean(key: String?, defValue: Boolean): Boolean = (map[key] as? Boolean) ?: defValue
        override fun contains(key: String?): Boolean = map.containsKey(key)
        override fun registerOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) {}
        override fun unregisterOnSharedPreferenceChangeListener(listener: SharedPreferences.OnSharedPreferenceChangeListener?) {}

        override fun edit(): SharedPreferences.Editor = object : SharedPreferences.Editor {
            private val pending = HashMap<String, Any?>()
            private var clearAll = false

            override fun putString(key: String?, value: String?) = apply { if (key != null) pending[key] = value }
            override fun putStringSet(key: String?, values: MutableSet<String>?) =
                apply { if (key != null) pending[key] = values?.toSet() }
            override fun putInt(key: String?, value: Int) = apply { if (key != null) pending[key] = value }
            override fun putLong(key: String?, value: Long) = apply { if (key != null) pending[key] = value }
            override fun putFloat(key: String?, value: Float) = apply { if (key != null) pending[key] = value }
            override fun putBoolean(key: String?, value: Boolean) = apply { if (key != null) pending[key] = value }
            override fun remove(key: String?) = apply { if (key != null) pending[key] = null }
            override fun clear() = apply { clearAll = true }
            override fun commit(): Boolean {
                apply()
                return true
            }
            override fun apply() {
                if (clearAll) map.clear()
                for ((k, v) in pending) {
                    if (v == null) map.remove(k) else map[k] = v
                }
            }
        }
    }
}
