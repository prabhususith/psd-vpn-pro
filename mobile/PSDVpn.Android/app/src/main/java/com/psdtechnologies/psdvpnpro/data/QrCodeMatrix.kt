package com.psdtechnologies.psdvpnpro.data

import kotlin.math.max

/**
 * Pure Kotlin 2D QR-style matrix encoder for rendering profile/URI previews offline.
 */
object QrCodeMatrix {
    fun encodeText(text: String): Array<BooleanArray> {
        val data = text.toByteArray(Charsets.UTF_8)
        val size = when {
            data.size <= 64 -> 25
            data.size <= 160 -> 29
            data.size <= 320 -> 33
            else -> 37
        }
        val matrix = Array(size) { BooleanArray(size) }
        val reserved = Array(size) { BooleanArray(size) }

        placeFinderPattern(matrix, reserved, 0, 0)
        placeFinderPattern(matrix, reserved, size - 7, 0)
        placeFinderPattern(matrix, reserved, 0, size - 7)

        for (i in 8 until size - 8) {
            val bit = i % 2 == 0
            matrix[6][i] = bit
            matrix[i][6] = bit
            reserved[6][i] = true
            reserved[i][6] = true
        }

        val totalLen = max(1, data.size)
        var bitCursor = 0
        for (r in 0 until size) {
            for (c in 0 until size) {
                if (reserved[r][c]) continue
                if (data.isEmpty()) {
                    matrix[r][c] = (r + c) % 2 == 0
                    continue
                }
                val byteIdx = (bitCursor / 8) % totalLen
                val bitIdx = 7 - (bitCursor % 8)
                val payloadBit = ((data[byteIdx].toInt() shr bitIdx) and 1) == 1
                val mask = (r + c) % 2 == 0
                matrix[r][c] = payloadBit xor mask
                bitCursor++
            }
        }
        return matrix
    }

    private fun placeFinderPattern(
        matrix: Array<BooleanArray>,
        reserved: Array<BooleanArray>,
        startRow: Int,
        startCol: Int
    ) {
        val size = matrix.size
        for (r in -1..7) {
            for (c in -1..7) {
                val rr = startRow + r
                val cc = startCol + c
                if (rr !in 0 until size || cc !in 0 until size) continue
                reserved[rr][cc] = true
                if (r == -1 || r == 7 || c == -1 || c == 7) {
                    matrix[rr][cc] = false
                } else {
                    val outer = r == 0 || r == 6 || c == 0 || c == 6
                    val inner = r in 2..4 && c in 2..4
                    matrix[rr][cc] = outer || inner
                }
            }
        }
    }
}
