package com.psdtechnologies.psdvpnpro.vpn

import java.util.ArrayDeque

/**
 * Fixed-capacity reusable 16 KiB packet buffer pool backed by ArrayDeque.
 * Prevents per-packet heap allocations and OutOfMemoryError on 2GB-4GB RAM devices.
 */
class PacketBufferPool(
    val bufferSizeBytes: Int = DEFAULT_BUFFER_SIZE,
    val maxPoolCapacity: Int = DEFAULT_MAX_CAPACITY
) {
    private val pool = ArrayDeque<ByteArray>(maxPoolCapacity)
    private val lock = Any()

    fun acquire(): ByteArray {
        synchronized(lock) {
            return if (pool.isNotEmpty()) {
                pool.removeFirst()
            } else {
                ByteArray(bufferSizeBytes)
            }
        }
    }

    fun release(buffer: ByteArray) {
        if (buffer.size != bufferSizeBytes) return
        synchronized(lock) {
            if (pool.size < maxPoolCapacity) {
                pool.addLast(buffer)
            }
        }
    }

    fun pooledCount(): Int {
        synchronized(lock) {
            return pool.size
        }
    }

    fun clear() {
        synchronized(lock) {
            pool.clear()
        }
    }

    companion object {
        const val DEFAULT_BUFFER_SIZE = 16384 // 16 KiB
        const val DEFAULT_MAX_CAPACITY = 16   // Max 256 KiB retained in pool

        /**
         * Validates an IPv4 CIDR string such as "10.8.0.2/24" or "0.0.0.0/0".
         */
        fun isValidIpv4Cidr(cidr: String): Boolean {
            val parts = cidr.split('/')
            if (parts.size != 2) return false
            val prefix = parts[1].toIntOrNull() ?: return false
            if (prefix < 0 || prefix > 32) return false

            val octets = parts[0].split('.')
            if (octets.size != 4) return false
            return octets.all { octet ->
                val value = octet.toIntOrNull() ?: return@all false
                value in 0..255
            }
        }

        /**
         * Extracts UDP payload offset and length if the packet is an IPv4 UDP packet to port 53 (DNS).
         * Returns Pair(payloadOffset, payloadLength) or null if not a DNS UDP packet.
         */
        fun extractIpv4UdpDnsPayloadRange(packet: ByteArray, length: Int): Pair<Int, Int>? {
            if (length < 28) return null
            val version = (packet[0].toInt() ushr 4) and 0x0F
            if (version != 4) return null
            val ihlBytes = (packet[0].toInt() and 0x0F) * 4
            if (ihlBytes < 20 || length < ihlBytes + 8) return null
            val protocol = packet[9].toInt() and 0xFF
            if (protocol != 17) return null // 17 = UDP

            val dstPort = ((packet[ihlBytes + 2].toInt() and 0xFF) shl 8) or
                (packet[ihlBytes + 3].toInt() and 0xFF)
            if (dstPort != 53) return null

            val udpLength = ((packet[ihlBytes + 4].toInt() and 0xFF) shl 8) or
                (packet[ihlBytes + 5].toInt() and 0xFF)
            val payloadOffset = ihlBytes + 8
            val payloadLength = (udpLength - 8).coerceAtMost(length - payloadOffset)
            if (payloadLength <= 0) return null
            return payloadOffset to payloadLength
        }

        /**
         * Builds an IPv4/UDP DNS NXDOMAIN response packet into [outBuffer] from an incoming DNS query.
         * Returns the response packet length in bytes, or -1 if the input is not a valid IPv4 UDP DNS query.
         */
        fun buildDnsNxdomainResponse(
            requestPacket: ByteArray,
            requestLength: Int,
            outBuffer: ByteArray
        ): Int {
            val dnsRange = extractIpv4UdpDnsPayloadRange(requestPacket, requestLength) ?: return -1
            val (dnsOffset, dnsLen) = dnsRange
            if (dnsLen < 12) return -1

            val ihlBytes = (requestPacket[0].toInt() and 0x0F) * 4
            val totalLen = ihlBytes + 8 + dnsLen
            if (outBuffer.size < totalLen) return -1

            System.arraycopy(requestPacket, 0, outBuffer, 0, totalLen)

            // IPv4 total length & TTL
            outBuffer[2] = ((totalLen ushr 8) and 0xFF).toByte()
            outBuffer[3] = (totalLen and 0xFF).toByte()
            outBuffer[8] = 64

            // Swap IPv4 source (12..15) and destination (16..19)
            for (i in 0 until 4) {
                val tmp = outBuffer[12 + i]
                outBuffer[12 + i] = outBuffer[16 + i]
                outBuffer[16 + i] = tmp
            }

            // Recompute IPv4 header checksum
            outBuffer[10] = 0
            outBuffer[11] = 0
            val ipChecksum = computeOnesComplementChecksum(outBuffer, 0, ihlBytes)
            outBuffer[10] = ((ipChecksum ushr 8) and 0xFF).toByte()
            outBuffer[11] = (ipChecksum and 0xFF).toByte()

            // Swap UDP source port (0..1) and destination port (2..3)
            for (i in 0 until 2) {
                val tmp = outBuffer[ihlBytes + i]
                outBuffer[ihlBytes + i] = outBuffer[ihlBytes + 2 + i]
                outBuffer[ihlBytes + 2 + i] = tmp
            }

            // Set UDP length
            val udpLen = 8 + dnsLen
            outBuffer[ihlBytes + 4] = ((udpLen ushr 8) and 0xFF).toByte()
            outBuffer[ihlBytes + 5] = (udpLen and 0xFF).toByte()

            // DNS header: QR=1, preserve Opcode & RD, RA=1, RCODE=3 (NXDOMAIN)
            val reqFlagsHigh = requestPacket[dnsOffset + 2].toInt() and 0x79
            outBuffer[dnsOffset + 2] = (0x80 or reqFlagsHigh).toByte()
            outBuffer[dnsOffset + 3] = 0x83.toByte()

            // Zero ANCOUNT, NSCOUNT, ARCOUNT
            for (i in 6 until 12) {
                outBuffer[dnsOffset + i] = 0
            }

            // Compute UDP checksum with IPv4 pseudo-header
            outBuffer[ihlBytes + 6] = 0
            outBuffer[ihlBytes + 7] = 0
            val udpChecksum = computeUdpIpv4Checksum(outBuffer, ihlBytes, udpLen)
            outBuffer[ihlBytes + 6] = ((udpChecksum ushr 8) and 0xFF).toByte()
            outBuffer[ihlBytes + 7] = (udpChecksum and 0xFF).toByte()

            return totalLen
        }

        /**
         * Convenience overload returning a newly allocated NXDOMAIN response packet, or null if invalid.
         */
        fun buildDnsNxdomainResponse(
            requestPacket: ByteArray,
            requestLength: Int = requestPacket.size
        ): ByteArray? {
            val scratch = ByteArray(requestLength.coerceAtLeast(1))
            val respLen = buildDnsNxdomainResponse(requestPacket, requestLength, scratch)
            if (respLen <= 0) return null
            return if (respLen == scratch.size) scratch else scratch.copyOf(respLen)
        }

        fun computeOnesComplementChecksum(data: ByteArray, offset: Int, length: Int): Int {
            var sum = 0
            var i = offset
            val end = offset + length
            while (i + 1 < end) {
                val word = ((data[i].toInt() and 0xFF) shl 8) or (data[i + 1].toInt() and 0xFF)
                sum += word
                i += 2
            }
            if (i < end) {
                sum += (data[i].toInt() and 0xFF) shl 8
            }
            while ((sum ushr 16) != 0) {
                sum = (sum and 0xFFFF) + (sum ushr 16)
            }
            return sum.inv() and 0xFFFF
        }

        private fun computeUdpIpv4Checksum(packet: ByteArray, ihlBytes: Int, udpLen: Int): Int {
            var sum = 0
            // Pseudo-header: src IP (12..15), dst IP (16..19), protocol (17), UDP length
            for (i in 12 until 20 step 2) {
                sum += ((packet[i].toInt() and 0xFF) shl 8) or (packet[i + 1].toInt() and 0xFF)
            }
            sum += 17 // UDP protocol
            sum += udpLen

            var i = ihlBytes
            val end = ihlBytes + udpLen
            while (i + 1 < end) {
                val word = ((packet[i].toInt() and 0xFF) shl 8) or (packet[i + 1].toInt() and 0xFF)
                sum += word
                i += 2
            }
            if (i < end) {
                sum += (packet[i].toInt() and 0xFF) shl 8
            }
            while ((sum ushr 16) != 0) {
                sum = (sum and 0xFFFF) + (sum ushr 16)
            }
            val result = sum.inv() and 0xFFFF
            return if (result == 0) 0xFFFF else result
        }
    }
}
