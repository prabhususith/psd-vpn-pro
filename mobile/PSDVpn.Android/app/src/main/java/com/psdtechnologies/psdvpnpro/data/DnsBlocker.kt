package com.psdtechnologies.psdvpnpro.data

import java.util.concurrent.atomic.AtomicInteger

/**
 * Lightweight on-device Ad, Tracker, and Malware DNS domain blocker backed by a HashSet.
 * Designed for low RAM overhead on 2GB-4GB devices.
 */
class DnsBlocker(initialDomains: Collection<String> = DEFAULT_BLOCKED_DOMAINS) {

    private val blockedDomains: HashSet<String> = HashSet(initialDomains.size + 16)
    private val allowedDomains: HashSet<String> = HashSet(16)
    private val blockedCount = AtomicInteger(0)

    init {
        for (domain in initialDomains) {
            val normalized = normalizeDomain(domain)
            if (normalized.isNotEmpty()) {
                blockedDomains.add(normalized)
            }
        }
    }

    fun addBlockedDomain(domain: String) {
        val normalized = normalizeDomain(domain)
        if (normalized.isNotEmpty()) {
            blockedDomains.add(normalized)
            allowedDomains.remove(normalized)
        }
    }

    fun allowDomain(domain: String) {
        val normalized = normalizeDomain(domain)
        if (normalized.isNotEmpty()) {
            allowedDomains.add(normalized)
        }
    }

    fun isBlocked(domain: String): Boolean {
        val normalized = normalizeDomain(domain)
        if (normalized.isEmpty()) return false
        if (allowedDomains.contains(normalized)) return false

        if (blockedDomains.contains(normalized)) {
            blockedCount.incrementAndGet()
            return true
        }

        // Check parent domain suffixes (e.g., metrics.doubleclick.net -> doubleclick.net)
        var dotIndex = normalized.indexOf('.')
        while (dotIndex >= 0 && dotIndex + 1 < normalized.length) {
            val parent = normalized.substring(dotIndex + 1)
            if (allowedDomains.contains(parent)) return false
            if (blockedDomains.contains(parent)) {
                blockedCount.incrementAndGet()
                return true
            }
            dotIndex = normalized.indexOf('.', dotIndex + 1)
        }
        return false
    }

    fun getBlockedHitCount(): Int = blockedCount.get()

    fun resetHitCount() {
        blockedCount.set(0)
    }

    fun ruleCount(): Int = blockedDomains.size

    companion object {
        fun normalizeDomain(domain: String): String {
            return domain.trim().trimEnd('.').lowercase()
        }

        /**
         * Alias for [extractDnsQueryDomain] for callers expecting `extractDomainFromDnsQuery`.
         */
        fun extractDomainFromDnsQuery(dnsPayload: ByteArray, length: Int = dnsPayload.size): String? {
            return extractDnsQueryDomain(dnsPayload, length)
        }

        /**
         * Extracts the queried QNAME from a raw UDP DNS query payload (starts at byte 0 of DNS header).
         * Returns null if the packet is malformed or truncated.
         */
        fun extractDnsQueryDomain(dnsPayload: ByteArray, length: Int): String? {
            if (length < 13) return null
            var offset = 12 // Skip 12-byte DNS header
            val sb = StringBuilder(64)
            while (offset < length) {
                val labelLen = dnsPayload[offset].toInt() and 0xFF
                offset++
                if (labelLen == 0) break
                // Compression pointers (0xC0) should not appear in the first QNAME
                if ((labelLen and 0xC0) != 0) return null
                if (offset + labelLen > length) return null
                if (sb.isNotEmpty()) sb.append('.')
                for (i in 0 until labelLen) {
                    val ch = (dnsPayload[offset + i].toInt() and 0xFF).toChar()
                    sb.append(ch)
                }
                offset += labelLen
            }
            val result = sb.toString()
            return if (result.isEmpty()) null else normalizeDomain(result)
        }

        val DEFAULT_BLOCKED_DOMAINS: Set<String> = hashSetOf(
            "doubleclick.net",
            "googleadservices.com",
            "googlesyndication.com",
            "adservice.google.com",
            "pagead2.googlesyndication.com",
            "analytics.google.com",
            "ads.facebook.com",
            "pixel.facebook.com",
            "graph.instagram.com",
            "ads.twitter.com",
            "analytics.twitter.com",
            "ads.tiktok.com",
            "analytics.tiktok.com",
            "app-measurement.com",
            "adnxs.com",
            "rubiconproject.com",
            "pubmatic.com",
            "openx.net",
            "criteo.com",
            "outbrain.com",
            "taboola.com",
            "scorecardresearch.com",
            "quantserve.com",
            "mixpanel.com",
            "segment.io",
            "amplitude.com",
            "branch.io",
            "adjust.com",
            "appsflyer.com",
            "kochava.com",
            "unityads.unity3d.com",
            "applovin.com",
            "vungle.com",
            "chartboost.com",
            "inmobi.com",
            "mopub.com",
            "adcolony.com",
            "ironsrc.com",
            "tracking.miui.com",
            "data.mistat.xiaomi.com",
            "ad.xiaomi.com",
            "sdkconfig.ad.xiaomi.com",
            "malware-test.psdtechnologies.internal",
            "phishing-test.psdtechnologies.internal"
        )
    }
}
