using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Protocols;

/// <summary>
/// OpenVPN (.ovpn) configuration parser, serializer, and directive validator.
/// </summary>
public sealed class OpenVpnManager : IOpenVpnManager
{
    private static readonly HashSet<string> ValidProtos = new(StringComparer.OrdinalIgnoreCase)
    {
        "udp", "udp4", "udp6", "tcp", "tcp4", "tcp6", "tcp-client", "tcp4-client", "tcp6-client"
    };

    private static readonly string[] InlineBlockTags = { "ca", "cert", "key", "tls-auth", "tls-crypt", "tls-crypt-v2" };

    /// <summary>
    /// Parses an OpenVPN .ovpn configuration string into a <see cref="VpnProfile"/>.
    /// </summary>
    public VpnProfile ParseOvpn(string ovpnContent, string profileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ovpnContent);
        string name = string.IsNullOrWhiteSpace(profileName) ? "OpenVPN Profile" : profileName.Trim();

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dnsServers = new List<string>();
        string endpointHost = string.Empty;
        int endpointPort = 1194;
        VpnProtocol protocol = VpnProtocol.OpenVpnUdp;
        int mtu = 1500;

        ParseDirectives(ovpnContent, metadata, dnsServers, ref endpointHost, ref endpointPort, ref protocol, ref mtu);

        return new VpnProfile(
            Id: Guid.NewGuid().ToString("N"),
            Name: name,
            Protocol: protocol,
            EndpointHost: endpointHost,
            EndpointPort: endpointPort,
            PublicKey: null,
            PrivateKey: null,
            PresharedKey: null,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: dnsServers,
            Mtu: mtu,
            RawConfig: ovpnContent,
            Metadata: metadata);
    }

    /// <summary>
    /// Serializes a <see cref="VpnProfile"/> into an OpenVPN .ovpn configuration string.
    /// </summary>
    public string SerializeOvpn(VpnProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var sb = new StringBuilder();
        sb.AppendLine("client");

        string dev = profile.Metadata.TryGetValue("dev", out string? devVal) && !string.IsNullOrWhiteSpace(devVal)
            ? devVal
            : "tun";
        sb.Append("dev ").AppendLine(dev);

        string proto = profile.Protocol == VpnProtocol.OpenVpnTcp ? "tcp" : "udp";
        if (profile.Metadata.TryGetValue("proto", out string? protoVal) && !string.IsNullOrWhiteSpace(protoVal))
        {
            proto = protoVal;
        }
        sb.Append("proto ").AppendLine(proto);

        if (!string.IsNullOrWhiteSpace(profile.EndpointHost))
        {
            int port = profile.EndpointPort > 0 ? profile.EndpointPort : 1194;
            sb.Append("remote ").Append(profile.EndpointHost).Append(' ').AppendLine(port.ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine("resolv-retry infinite");
        sb.AppendLine("nobind");
        sb.AppendLine("persist-key");
        sb.AppendLine("persist-tun");

        string cipher = profile.Metadata.TryGetValue("cipher", out string? cipherVal) && !string.IsNullOrWhiteSpace(cipherVal)
            ? cipherVal
            : "AES-256-GCM";
        sb.Append("cipher ").AppendLine(cipher);

        string auth = profile.Metadata.TryGetValue("auth", out string? authVal) && !string.IsNullOrWhiteSpace(authVal)
            ? authVal
            : "SHA256";
        sb.Append("auth ").AppendLine(auth);

        if (profile.Mtu > 0 && profile.Mtu != 1500)
        {
            sb.Append("tun-mtu ").AppendLine(profile.Mtu.ToString(CultureInfo.InvariantCulture));
        }

        foreach (string dns in profile.DnsServers)
        {
            if (!string.IsNullOrWhiteSpace(dns))
            {
                sb.Append("dhcp-option DNS ").AppendLine(dns.Trim());
            }
        }

        if (profile.Metadata.TryGetValue("tls-crypt", out string? tlsCrypt) && !string.IsNullOrWhiteSpace(tlsCrypt))
        {
            AppendDirectiveOrBlock(sb, "tls-crypt", tlsCrypt);
        }
        else if (profile.Metadata.TryGetValue("tls-auth", out string? tlsAuth) && !string.IsNullOrWhiteSpace(tlsAuth))
        {
            AppendDirectiveOrBlock(sb, "tls-auth", tlsAuth);
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Validates an OpenVPN .ovpn configuration for required directives, valid port/protocol, and balanced inline blocks.
    /// </summary>
    public bool ValidateOvpn(string ovpnContent, out IReadOnlyList<string> errors)
    {
        var errorList = new List<string>();
        if (string.IsNullOrWhiteSpace(ovpnContent))
        {
            errorList.Add("OpenVPN configuration content is empty.");
            errors = errorList;
            return false;
        }

        bool hasClient = false;
        bool hasDev = false;
        bool hasRemote = false;
        string? activeBlock = null;
        var openedBlocks = new Stack<string>();

        foreach (string rawLine in ovpnContent.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('<') && line.EndsWith('>'))
            {
                string tag = line[1..^1].Trim();
                if (tag.StartsWith('/'))
                {
                    string closing = tag[1..];
                    if (openedBlocks.Count == 0 || !openedBlocks.Peek().Equals(closing, StringComparison.OrdinalIgnoreCase))
                    {
                        errorList.Add($"Unexpected closing tag </{closing}>.");
                    }
                    else
                    {
                        openedBlocks.Pop();
                        activeBlock = openedBlocks.Count > 0 ? openedBlocks.Peek() : null;
                    }
                }
                else
                {
                    openedBlocks.Push(tag);
                    activeBlock = tag;
                }

                continue;
            }

            if (activeBlock is not null)
            {
                continue;
            }

            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                continue;
            }

            string directive = tokens[0].ToLowerInvariant();
            switch (directive)
            {
                case "client":
                case "tls-client":
                    hasClient = true;
                    break;
                case "dev":
                    hasDev = true;
                    if (tokens.Length < 2 || (!tokens[1].StartsWith("tun", StringComparison.OrdinalIgnoreCase) &&
                                              !tokens[1].StartsWith("tap", StringComparison.OrdinalIgnoreCase)))
                    {
                        errorList.Add("Directive 'dev' must specify 'tun' or 'tap'.");
                    }
                    break;
                case "proto":
                    if (tokens.Length < 2 || !ValidProtos.Contains(tokens[1]))
                    {
                        errorList.Add($"Unsupported 'proto' directive: '{(tokens.Length > 1 ? tokens[1] : string.Empty)}'.");
                    }
                    break;
                case "remote":
                    hasRemote = true;
                    if (tokens.Length < 2 || string.IsNullOrWhiteSpace(tokens[1]))
                    {
                        errorList.Add("Directive 'remote' is missing a host.");
                    }
                    else if (tokens.Length >= 3 &&
                             (!int.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) ||
                              port < 1 || port > 65535))
                    {
                        errorList.Add($"Directive 'remote' specifies an invalid port '{tokens[2]}'.");
                    }
                    break;
            }
        }

        while (openedBlocks.Count > 0)
        {
            errorList.Add($"Unclosed inline block <{openedBlocks.Pop()}>.");
        }

        if (!hasClient)
        {
            errorList.Add("Missing 'client' or 'tls-client' directive.");
        }

        if (!hasDev)
        {
            errorList.Add("Missing 'dev' directive.");
        }

        if (!hasRemote)
        {
            errorList.Add("Missing 'remote' directive.");
        }

        errors = errorList;
        return errorList.Count == 0;
    }

    private static void ParseDirectives(
        string ovpnContent,
        Dictionary<string, string> metadata,
        List<string> dnsServers,
        ref string endpointHost,
        ref int endpointPort,
        ref VpnProtocol protocol,
        ref int mtu)
    {
        string? activeBlock = null;
        var blockContent = new StringBuilder();

        foreach (string rawLine in ovpnContent.Split('\n'))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('<') && line.EndsWith('>'))
            {
                string tag = line[1..^1].Trim();
                if (tag.StartsWith('/'))
                {
                    string closing = tag[1..];
                    if (activeBlock is not null && activeBlock.Equals(closing, StringComparison.OrdinalIgnoreCase))
                    {
                        metadata[activeBlock.ToLowerInvariant()] = blockContent.ToString().Trim();
                        blockContent.Clear();
                        activeBlock = null;
                    }
                }
                else if (InlineBlockTags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                {
                    activeBlock = tag;
                    blockContent.Clear();
                }

                continue;
            }

            if (activeBlock is not null)
            {
                blockContent.AppendLine(line);
                continue;
            }

            string[] tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                continue;
            }

            string directive = tokens[0].ToLowerInvariant();
            switch (directive)
            {
                case "remote" when tokens.Length >= 2:
                    if (string.IsNullOrEmpty(endpointHost))
                    {
                        endpointHost = tokens[1];
                        if (tokens.Length >= 3 &&
                            int.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
                        {
                            endpointPort = port;
                        }
                    }
                    break;

                case "proto" when tokens.Length >= 2:
                    metadata["proto"] = tokens[1];
                    if (tokens[1].StartsWith("tcp", StringComparison.OrdinalIgnoreCase))
                    {
                        protocol = VpnProtocol.OpenVpnTcp;
                    }
                    else if (tokens[1].StartsWith("udp", StringComparison.OrdinalIgnoreCase))
                    {
                        protocol = VpnProtocol.OpenVpnUdp;
                    }
                    break;

                case "dev" when tokens.Length >= 2:
                case "cipher" when tokens.Length >= 2:
                case "auth" when tokens.Length >= 2:
                case "key-direction" when tokens.Length >= 2:
                    metadata[directive] = tokens[1];
                    break;

                case "tls-crypt" when tokens.Length >= 2:
                case "tls-auth" when tokens.Length >= 2:
                    metadata[directive] = string.Join(' ', tokens.Skip(1));
                    break;

                case "tun-mtu" when tokens.Length >= 2 &&
                                    int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedMtu):
                    mtu = parsedMtu;
                    break;

                case "dhcp-option" when tokens.Length >= 3 &&
                                        tokens[1].Equals("DNS", StringComparison.OrdinalIgnoreCase):
                    dnsServers.Add(tokens[2]);
                    break;
            }
        }
    }

    private static void AppendDirectiveOrBlock(StringBuilder sb, string tag, string value)
    {
        if (value.Contains("BEGIN ", StringComparison.OrdinalIgnoreCase) || value.Contains('\n'))
        {
            sb.Append('<').Append(tag).AppendLine(">");
            sb.AppendLine(value.Trim());
            sb.Append("</").Append(tag).AppendLine(">");
        }
        else
        {
            sb.Append(tag).Append(' ').AppendLine(value);
        }
    }
}
