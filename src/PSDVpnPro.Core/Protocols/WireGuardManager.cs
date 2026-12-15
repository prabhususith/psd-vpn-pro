using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Protocols;

/// <summary>
/// WireGuard and AmneziaWG configuration parser, serializer, validator, and Curve25519/PSK key manager.
/// </summary>
public sealed class WireGuardManager : IWireGuardManager
{
    private static readonly BigInteger Curve25519Prime = (BigInteger.One << 255) - 19;
    private static readonly BigInteger A24 = 121665;

    private static readonly HashSet<string> AmneziaKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Jc", "Jmin", "Jmax", "S1", "S2", "H1", "H2", "H3", "H4"
    };

    /// <summary>
    /// Generates a 32-byte RFC 7748 clamped Curve25519 private key and its corresponding public key in Base64.
    /// </summary>
    public (string PrivateKey, string PublicKey) GenerateKeyPair()
    {
        byte[] privateKey = RandomNumberGenerator.GetBytes(32);
        privateKey[0] &= 248;
        privateKey[31] &= 127;
        privateKey[31] |= 64;

        byte[] publicKey = DeriveX25519PublicKey(privateKey);
        return (Convert.ToBase64String(privateKey), Convert.ToBase64String(publicKey));
    }

    /// <summary>
    /// Generates a 32-byte cryptographically random Post-Quantum Preshared Key (PSK) in Base64.
    /// </summary>
    public string GeneratePostQuantumPresharedKey()
    {
        byte[] psk = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(psk);
    }

    /// <summary>
    /// Parses a WireGuard or AmneziaWG INI configuration string into a <see cref="VpnProfile"/>.
    /// </summary>
    public VpnProfile ParseConfig(string configContent, string profileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configContent);
        string name = string.IsNullOrWhiteSpace(profileName) ? "WireGuard Profile" : profileName.Trim();

        ParsedSections parsed = ParseSections(configContent);
        bool isAmnezia = parsed.Interface.Keys.Any(k => AmneziaKeys.Contains(k));

        parsed.Interface.TryGetValue("PrivateKey", out string? privateKey);
        parsed.Peer.TryGetValue("PublicKey", out string? publicKey);
        parsed.Peer.TryGetValue("PresharedKey", out string? presharedKey);

        string endpointHost = string.Empty;
        int endpointPort = 51820;
        if (parsed.Peer.TryGetValue("Endpoint", out string? endpointRaw) && !string.IsNullOrWhiteSpace(endpointRaw))
        {
            (endpointHost, endpointPort) = ParseEndpoint(endpointRaw, 51820);
        }

        IReadOnlyList<string> allowedIps = parsed.Peer.TryGetValue("AllowedIPs", out string? allowedRaw)
            ? SplitCsv(allowedRaw)
            : Array.Empty<string>();

        IReadOnlyList<string> dnsServers = parsed.Interface.TryGetValue("DNS", out string? dnsRaw)
            ? SplitCsv(dnsRaw)
            : Array.Empty<string>();

        int mtu = 1420;
        if (parsed.Interface.TryGetValue("MTU", out string? mtuRaw) &&
            int.TryParse(mtuRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMtu))
        {
            mtu = parsedMtu;
        }

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (parsed.Interface.TryGetValue("Address", out string? address) && !string.IsNullOrWhiteSpace(address))
        {
            metadata["Address"] = address;
        }

        if (parsed.Peer.TryGetValue("PersistentKeepalive", out string? keepalive) && !string.IsNullOrWhiteSpace(keepalive))
        {
            metadata["PersistentKeepalive"] = keepalive;
        }

        foreach (string key in AmneziaKeys)
        {
            if (parsed.Interface.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                metadata[key] = value;
            }
        }

        return new VpnProfile(
            Id: Guid.NewGuid().ToString("N"),
            Name: name,
            Protocol: isAmnezia ? VpnProtocol.AmneziaWG : VpnProtocol.WireGuard,
            EndpointHost: endpointHost,
            EndpointPort: endpointPort,
            PublicKey: string.IsNullOrWhiteSpace(publicKey) ? null : publicKey.Trim(),
            PrivateKey: string.IsNullOrWhiteSpace(privateKey) ? null : privateKey.Trim(),
            PresharedKey: string.IsNullOrWhiteSpace(presharedKey) ? null : presharedKey.Trim(),
            AllowedIps: allowedIps,
            DnsServers: dnsServers,
            Mtu: mtu,
            RawConfig: configContent,
            Metadata: metadata);
    }

    /// <summary>
    /// Serializes a <see cref="VpnProfile"/> into a WireGuard / AmneziaWG INI configuration string.
    /// </summary>
    public string SerializeConfig(VpnProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var sb = new StringBuilder();
        sb.AppendLine("[Interface]");
        if (!string.IsNullOrWhiteSpace(profile.PrivateKey))
        {
            sb.Append("PrivateKey = ").AppendLine(profile.PrivateKey);
        }

        string address = profile.Metadata.TryGetValue("Address", out string? addr) && !string.IsNullOrWhiteSpace(addr)
            ? addr
            : "10.66.66.2/32";
        sb.Append("Address = ").AppendLine(address);

        if (profile.DnsServers.Count > 0)
        {
            sb.Append("DNS = ").AppendLine(string.Join(", ", profile.DnsServers));
        }

        if (profile.Mtu > 0)
        {
            sb.Append("MTU = ").AppendLine(profile.Mtu.ToString(CultureInfo.InvariantCulture));
        }

        foreach (string key in new[] { "Jc", "Jmin", "Jmax", "S1", "S2", "H1", "H2", "H3", "H4" })
        {
            if (profile.Metadata.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                sb.Append(key).Append(" = ").AppendLine(value);
            }
        }

        sb.AppendLine();
        sb.AppendLine("[Peer]");
        if (!string.IsNullOrWhiteSpace(profile.PublicKey))
        {
            sb.Append("PublicKey = ").AppendLine(profile.PublicKey);
        }

        if (!string.IsNullOrWhiteSpace(profile.PresharedKey))
        {
            sb.Append("PresharedKey = ").AppendLine(profile.PresharedKey);
        }

        string allowedIps = profile.AllowedIps.Count > 0
            ? string.Join(", ", profile.AllowedIps)
            : "0.0.0.0/0, ::/0";
        sb.Append("AllowedIPs = ").AppendLine(allowedIps);

        if (!string.IsNullOrWhiteSpace(profile.EndpointHost))
        {
            string formattedHost = profile.EndpointHost.Contains(':', StringComparison.Ordinal) &&
                                   !profile.EndpointHost.StartsWith('[')
                ? $"[{profile.EndpointHost}]"
                : profile.EndpointHost;
            int port = profile.EndpointPort > 0 ? profile.EndpointPort : 51820;
            sb.Append("Endpoint = ").Append(formattedHost).Append(':').AppendLine(port.ToString(CultureInfo.InvariantCulture));
        }

        if (profile.Metadata.TryGetValue("PersistentKeepalive", out string? keepalive) &&
            !string.IsNullOrWhiteSpace(keepalive))
        {
            sb.Append("PersistentKeepalive = ").AppendLine(keepalive);
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Validates WireGuard or AmneziaWG configuration syntax, keys, endpoint, and numeric parameters.
    /// </summary>
    public bool ValidateConfig(string configContent, out IReadOnlyList<string> errors)
    {
        var errorList = new List<string>();
        if (string.IsNullOrWhiteSpace(configContent))
        {
            errorList.Add("Configuration content is empty.");
            errors = errorList;
            return false;
        }

        ParsedSections parsed = ParseSections(configContent);
        if (!parsed.HasInterfaceSection)
        {
            errorList.Add("Missing [Interface] section.");
        }

        if (!parsed.HasPeerSection)
        {
            errorList.Add("Missing [Peer] section.");
        }

        if (!parsed.Interface.TryGetValue("PrivateKey", out string? privateKey) || !IsValidBase64Key(privateKey))
        {
            errorList.Add("[Interface] PrivateKey is missing or not a valid 32-byte base64 key.");
        }

        if (parsed.Interface.TryGetValue("MTU", out string? mtuRaw))
        {
            if (!int.TryParse(mtuRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int mtu) ||
                mtu < 576 || mtu > 65535)
            {
                errorList.Add("[Interface] MTU must be an integer between 576 and 65535.");
            }
        }

        if (!parsed.Peer.TryGetValue("PublicKey", out string? publicKey) || !IsValidBase64Key(publicKey))
        {
            errorList.Add("[Peer] PublicKey is missing or not a valid 32-byte base64 key.");
        }

        if (parsed.Peer.TryGetValue("PresharedKey", out string? psk) && !IsValidBase64Key(psk))
        {
            errorList.Add("[Peer] PresharedKey is not a valid 32-byte base64 key.");
        }

        if (!parsed.Peer.TryGetValue("Endpoint", out string? endpoint) || string.IsNullOrWhiteSpace(endpoint))
        {
            errorList.Add("[Peer] Endpoint is missing.");
        }
        else
        {
            (string host, int port) = ParseEndpoint(endpoint, -1);
            if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535)
            {
                errorList.Add("[Peer] Endpoint must specify a valid host and port (1-65535).");
            }
        }

        if (parsed.Peer.TryGetValue("PersistentKeepalive", out string? keepaliveRaw))
        {
            if (!int.TryParse(keepaliveRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int keepalive) ||
                keepalive < 0 || keepalive > 65535)
            {
                errorList.Add("[Peer] PersistentKeepalive must be an integer between 0 and 65535.");
            }
        }

        ValidateAmneziaParameters(parsed.Interface, errorList);

        errors = errorList;
        return errorList.Count == 0;
    }

    private static void ValidateAmneziaParameters(Dictionary<string, string> iface, List<string> errors)
    {
        int? jmin = null;
        int? jmax = null;

        foreach (string key in AmneziaKeys)
        {
            if (!iface.TryGetValue(key, out string? raw))
            {
                continue;
            }

            if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long val) || val < 0)
            {
                errors.Add($"[Interface] AmneziaWG parameter '{key}' must be a non-negative integer.");
                continue;
            }

            if (key.Equals("Jmin", StringComparison.OrdinalIgnoreCase))
            {
                jmin = (int)Math.Min(val, int.MaxValue);
            }
            else if (key.Equals("Jmax", StringComparison.OrdinalIgnoreCase))
            {
                jmax = (int)Math.Min(val, int.MaxValue);
            }
        }

        if (jmin.HasValue && jmax.HasValue && jmin.Value > jmax.Value)
        {
            errors.Add("[Interface] AmneziaWG parameter Jmin cannot exceed Jmax.");
        }
    }

    private static bool IsValidBase64Key(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[32];
        return Convert.TryFromBase64String(value.Trim(), buffer, out int bytesWritten) && bytesWritten == 32;
    }

    private static (string Host, int Port) ParseEndpoint(string endpoint, int defaultPort)
    {
        string trimmed = endpoint.Trim();
        if (trimmed.StartsWith('['))
        {
            int closeIdx = trimmed.IndexOf(']');
            if (closeIdx > 1)
            {
                string ipv6Host = trimmed[1..closeIdx];
                if (closeIdx + 1 < trimmed.Length && trimmed[closeIdx + 1] == ':' &&
                    int.TryParse(trimmed[(closeIdx + 2)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ipv6Port))
                {
                    return (ipv6Host, ipv6Port);
                }

                return (ipv6Host, defaultPort);
            }
        }

        int lastColon = trimmed.LastIndexOf(':');
        if (lastColon > 0 && lastColon < trimmed.Length - 1 &&
            int.TryParse(trimmed[(lastColon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
        {
            return (trimmed[..lastColon].Trim(), port);
        }

        return (trimmed, defaultPort);
    }

    private static IReadOnlyList<string> SplitCsv(string raw)
    {
        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static ParsedSections ParseSections(string content)
    {
        var result = new ParsedSections();
        string currentSection = string.Empty;

        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                if (currentSection.Equals("Interface", StringComparison.OrdinalIgnoreCase))
                {
                    result.HasInterfaceSection = true;
                }
                else if (currentSection.Equals("Peer", StringComparison.OrdinalIgnoreCase))
                {
                    result.HasPeerSection = true;
                }

                continue;
            }

            int eqIdx = line.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            string key = line[..eqIdx].Trim();
            string value = line[(eqIdx + 1)..].Trim();

            if (currentSection.Equals("Interface", StringComparison.OrdinalIgnoreCase))
            {
                result.Interface[key] = value;
            }
            else if (currentSection.Equals("Peer", StringComparison.OrdinalIgnoreCase))
            {
                result.Peer[key] = value;
            }
        }

        return result;
    }

    /// <summary>
    /// Computes RFC 7748 X25519 scalar multiplication against basepoint u = 9 over GF(2^255 - 19).
    /// </summary>
    private static byte[] DeriveX25519PublicKey(byte[] clampedPrivateKey)
    {
        BigInteger k = new BigInteger(clampedPrivateKey, isUnsigned: true, isBigEndian: false);
        BigInteger u = 9;
        BigInteger x1 = u;
        BigInteger x2 = BigInteger.One;
        BigInteger z2 = BigInteger.Zero;
        BigInteger x3 = u;
        BigInteger z3 = BigInteger.One;
        int swap = 0;

        for (int t = 254; t >= 0; t--)
        {
            int kt = (int)((k >> t) & BigInteger.One);
            swap ^= kt;
            if (swap != 0)
            {
                (x2, x3) = (x3, x2);
                (z2, z3) = (z3, z2);
            }
            swap = kt;

            BigInteger a = ModP(x2 + z2);
            BigInteger aa = ModP(a * a);
            BigInteger b = ModP(x2 - z2);
            BigInteger bb = ModP(b * b);
            BigInteger e = ModP(aa - bb);
            BigInteger c = ModP(x3 + z3);
            BigInteger d = ModP(x3 - z3);
            BigInteger da = ModP(d * a);
            BigInteger cb = ModP(c * b);

            BigInteger sum = ModP(da + cb);
            x3 = ModP(sum * sum);
            BigInteger diff = ModP(da - cb);
            z3 = ModP(x1 * ModP(diff * diff));
            x2 = ModP(aa * bb);
            z2 = ModP(e * ModP(aa + ModP(A24 * e)));
        }

        if (swap != 0)
        {
            (x2, x3) = (x3, x2);
            (z2, z3) = (z3, z2);
        }

        BigInteger z2Inv = BigInteger.ModPow(z2, Curve25519Prime - 2, Curve25519Prime);
        BigInteger result = ModP(x2 * z2Inv);

        byte[] raw = result.ToByteArray(isUnsigned: true, isBigEndian: false);
        byte[] output = new byte[32];
        Buffer.BlockCopy(raw, 0, output, 0, Math.Min(raw.Length, 32));
        return output;
    }

    private static BigInteger ModP(BigInteger value)
    {
        BigInteger r = value % Curve25519Prime;
        return r.Sign < 0 ? r + Curve25519Prime : r;
    }

    private sealed class ParsedSections
    {
        public bool HasInterfaceSection { get; set; }
        public bool HasPeerSection { get; set; }
        public Dictionary<string, string> Interface { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Peer { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
