using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Security;

/// <summary>
/// Application and CIDR subnet split-tunneling engine supporting IPv4 and IPv6 bit-mask matching.
/// </summary>
public sealed class SplitTunnelService : ISplitTunnelService
{
    private static readonly string[] LanAndLinkLocalCidrs =
    {
        "192.168.0.0/16",
        "10.0.0.0/8",
        "172.16.0.0/12",
        "169.254.0.0/16",
        "fe80::/10",
        "fc00::/7"
    };

    /// <inheritdoc />
    public bool IsIpInCidr(string ipAddress, string cidr)
    {
        if (string.IsNullOrWhiteSpace(ipAddress) || !IPAddress.TryParse(ipAddress.Trim(), out var ip))
        {
            return false;
        }

        if (!TryParseCidr(cidr, out var network, out var prefixLength))
        {
            return false;
        }

        if (ip.IsIPv4MappedToIPv6 && network.AddressFamily == AddressFamily.InterNetwork)
        {
            ip = ip.MapToIPv4();
        }
        else if (ip.AddressFamily != network.AddressFamily)
        {
            return false;
        }

        var ipBytes = ip.GetAddressBytes();
        var networkBytes = network.GetAddressBytes();
        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;

        for (var i = 0; i < fullBytes; i++)
        {
            if (ipBytes[i] != networkBytes[i])
            {
                return false;
            }
        }

        if (remainingBits > 0)
        {
            var mask = (byte)(0xFF << (8 - remainingBits));
            if ((ipBytes[fullBytes] & mask) != (networkBytes[fullBytes] & mask))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public bool ShouldBypassTunnelForIp(
        string ipAddress,
        SplitTunnelMode mode,
        IReadOnlyList<string> configuredCidrs,
        bool allowLan)
    {
        if (string.IsNullOrWhiteSpace(ipAddress) || !IPAddress.TryParse(ipAddress.Trim(), out _))
        {
            return false;
        }

        if (allowLan && MatchesAnyCidr(ipAddress, LanAndLinkLocalCidrs))
        {
            return true;
        }

        return mode switch
        {
            SplitTunnelMode.Disabled => false,
            SplitTunnelMode.ExcludeSelected => configuredCidrs is not null && MatchesAnyCidr(ipAddress, configuredCidrs),
            SplitTunnelMode.IncludeOnlySelected => configuredCidrs is null || !MatchesAnyCidr(ipAddress, configuredCidrs),
            _ => false
        };
    }

    /// <inheritdoc />
    public bool ShouldBypassTunnelForApp(
        string appPathOrPackage,
        SplitTunnelMode mode,
        IReadOnlyList<string> configuredApps)
    {
        if (string.IsNullOrWhiteSpace(appPathOrPackage) || mode == SplitTunnelMode.Disabled)
        {
            return false;
        }

        var normalizedInput = appPathOrPackage.Trim();
        var inputFileName = Path.GetFileName(normalizedInput);
        var isMatch = false;

        if (configuredApps is not null)
        {
            foreach (var configured in configuredApps)
            {
                if (string.IsNullOrWhiteSpace(configured))
                {
                    continue;
                }

                var trimmed = configured.Trim();
                var configuredFileName = Path.GetFileName(trimmed);

                if (string.Equals(normalizedInput, trimmed, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(inputFileName) &&
                     !string.IsNullOrEmpty(configuredFileName) &&
                     string.Equals(inputFileName, configuredFileName, StringComparison.OrdinalIgnoreCase)))
                {
                    isMatch = true;
                    break;
                }
            }
        }

        return mode switch
        {
            SplitTunnelMode.ExcludeSelected => isMatch,
            SplitTunnelMode.IncludeOnlySelected => !isMatch,
            _ => false
        };
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ValidateCidrs(IEnumerable<string> cidrs)
    {
        var results = new List<string>();
        if (cidrs is null)
        {
            return results;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in cidrs)
        {
            if (!TryParseCidr(raw, out var network, out var prefixLength))
            {
                continue;
            }

            var normalizedNetwork = ApplyNetworkMask(network, prefixLength);
            var canonical = $"{normalizedNetwork}/{prefixLength}";
            if (seen.Add(canonical))
            {
                results.Add(canonical);
            }
        }

        return results;
    }

    private bool MatchesAnyCidr(string ipAddress, IReadOnlyList<string> cidrs)
    {
        for (var i = 0; i < cidrs.Count; i++)
        {
            if (IsIpInCidr(ipAddress, cidrs[i]))
            {
                return true;
            }
        }
        return false;
    }

    private static bool TryParseCidr(string? cidr, out IPAddress network, out int prefixLength)
    {
        network = IPAddress.None;
        prefixLength = 0;

        if (string.IsNullOrWhiteSpace(cidr))
        {
            return false;
        }

        var trimmed = cidr.Trim();
        var slashIndex = trimmed.IndexOf('/');
        if (slashIndex <= 0 || slashIndex == trimmed.Length - 1)
        {
            return false;
        }

        var ipPart = trimmed[..slashIndex];
        var prefixPart = trimmed[(slashIndex + 1)..];

        if (!IPAddress.TryParse(ipPart, out var parsedIp) ||
            !int.TryParse(prefixPart, out var parsedPrefix))
        {
            return false;
        }

        var maxPrefix = parsedIp.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (parsedPrefix < 0 || parsedPrefix > maxPrefix)
        {
            return false;
        }

        network = parsedIp;
        prefixLength = parsedPrefix;
        return true;
    }

    private static IPAddress ApplyNetworkMask(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        var fullBytes = prefixLength / 8;
        var remainingBits = prefixLength % 8;

        if (fullBytes < bytes.Length)
        {
            if (remainingBits > 0)
            {
                var mask = (byte)(0xFF << (8 - remainingBits));
                bytes[fullBytes] &= mask;
                fullBytes++;
            }

            for (var i = fullBytes; i < bytes.Length; i++)
            {
                bytes[i] = 0;
            }
        }

        return new IPAddress(bytes);
    }
}
