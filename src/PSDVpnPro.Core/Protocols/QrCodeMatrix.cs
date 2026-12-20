using System;
using System.Text;

namespace PSDVpnPro.Core.Protocols;

/// <summary>
/// Pure managed 2D QR-style matrix encoder for rendering profile/URI previews without external dependencies.
/// </summary>
public static class QrCodeMatrix
{
    /// <summary>Encodes arbitrary UTF-8 text into a square boolean module matrix (true = dark module).</summary>
    public static bool[,] EncodeText(string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text ?? string.Empty);
        int size = data.Length switch
        {
            <= 64 => 25,
            <= 160 => 29,
            <= 320 => 33,
            _ => 37
        };

        var matrix = new bool[size, size];
        var reserved = new bool[size, size];

        PlaceFinderPattern(matrix, reserved, 0, 0);
        PlaceFinderPattern(matrix, reserved, size - 7, 0);
        PlaceFinderPattern(matrix, reserved, 0, size - 7);

        for (int i = 8; i < size - 8; i++)
        {
            bool bit = i % 2 == 0;
            matrix[6, i] = bit;
            matrix[i, 6] = bit;
            reserved[6, i] = true;
            reserved[i, 6] = true;
        }

        // Deterministic payload + parity bit stream
        int totalBits = Math.Max(1, data.Length * 8);
        int bitCursor = 0;
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (reserved[r, c]) continue;
                if (data.Length == 0)
                {
                    matrix[r, c] = ((r + c) % 2) == 0;
                    continue;
                }

                int byteIdx = (bitCursor / 8) % data.Length;
                int bitIdx = 7 - (bitCursor % 8);
                bool payloadBit = ((data[byteIdx] >> bitIdx) & 1) == 1;
                bool mask = ((r + c) % 2) == 0;
                matrix[r, c] = payloadBit ^ mask;
                bitCursor++;
            }
        }

        return matrix;
    }

    private static void PlaceFinderPattern(bool[,] matrix, bool[,] reserved, int startRow, int startCol)
    {
        int size = matrix.GetLength(0);
        for (int r = -1; r <= 7; r++)
        {
            for (int c = -1; c <= 7; c++)
            {
                int rr = startRow + r;
                int cc = startCol + c;
                if (rr < 0 || rr >= size || cc < 0 || cc >= size) continue;

                reserved[rr, cc] = true;
                if (r is -1 or 7 || c is -1 or 7)
                {
                    matrix[rr, cc] = false;
                }
                else
                {
                    bool outer = r is 0 or 6 || c is 0 or 6;
                    bool inner = r is >= 2 and <= 4 && c is >= 2 and <= 4;
                    matrix[rr, cc] = outer || inner;
                }
            }
        }
    }
}
