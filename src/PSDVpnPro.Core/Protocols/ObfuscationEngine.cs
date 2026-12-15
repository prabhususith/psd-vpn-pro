using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Protocols;

/// <summary>
/// DPI-bypass and obfuscation profile generator for AmneziaWG, Sing-box, Xray VLESS-Reality, Shadowsocks, and Tor.
/// </summary>
public sealed class ObfuscationEngine : IObfuscationEngine
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true
    };

    /// <summary>
    /// Builds an <see cref="ObfuscationProfile"/> tailored to the requested protocol and strictness level.
    /// </summary>
    public ObfuscationProfile BuildProfile(VpnProtocol protocol, bool strictDpiBypass)
    {
        int junkCount = strictDpiBypass ? 8 : 4;
        int minSize = strictDpiBypass ? 64 : 40;
        int maxSize = strictDpiBypass ? 512 : 160;
        int initJunk = strictDpiBypass ? 96 : 32;
        int respJunk = strictDpiBypass ? 128 : 48;

        string? headerMagic = protocol is VpnProtocol.AmneziaWG or VpnProtocol.WireGuard
            ? (strictDpiBypass ? "1073741825,2147483649,3221225473,3758096385" : "1001,2002,3003,4004")
            : null;

        string? sniHost = protocol switch
        {
            VpnProtocol.XrayVlessReality or VpnProtocol.SingBox => strictDpiBypass ? "www.microsoft.com" : "dl.google.com",
            VpnProtocol.OpenVpnTcp or VpnProtocol.OpenVpnUdp => "cdn.jsdelivr.net",
            _ => null
        };

        string? transportSecurity = protocol switch
        {
            VpnProtocol.XrayVlessReality => "reality",
            VpnProtocol.SingBox => strictDpiBypass ? "reality" : "tls",
            VpnProtocol.AmneziaWG => "amneziawg-1.5",
            VpnProtocol.Shadowsocks => "aead-2022",
            VpnProtocol.TorOrbotBridge => "obfs4",
            _ => "none"
        };

        return new ObfuscationProfile(
            Protocol: protocol,
            JunkPacketCount: junkCount,
            JunkPacketMinSize: minSize,
            JunkPacketMaxSize: maxSize,
            InitPacketJunkSize: initJunk,
            ResponsePacketJunkSize: respJunk,
            HeaderMagic: headerMagic,
            SniSpoofHost: sniHost,
            TransportSecurity: transportSecurity);
    }

    /// <summary>
    /// Formats AmneziaWG INI obfuscation parameters (Jc, Jmin, Jmax, S1, S2, H1-H4).
    /// </summary>
    public string GenerateAmneziaWgParameters(ObfuscationProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        string[] headers = ParseHeaderMagic(profile.HeaderMagic);

        var sb = new StringBuilder();
        sb.Append("Jc = ").AppendLine(Math.Clamp(profile.JunkPacketCount, 1, 128).ToString(CultureInfo.InvariantCulture));
        sb.Append("Jmin = ").AppendLine(Math.Max(8, profile.JunkPacketMinSize).ToString(CultureInfo.InvariantCulture));
        sb.Append("Jmax = ").AppendLine(Math.Max(profile.JunkPacketMinSize, profile.JunkPacketMaxSize).ToString(CultureInfo.InvariantCulture));
        sb.Append("S1 = ").AppendLine(Math.Max(0, profile.InitPacketJunkSize).ToString(CultureInfo.InvariantCulture));
        sb.Append("S2 = ").AppendLine(Math.Max(0, profile.ResponsePacketJunkSize).ToString(CultureInfo.InvariantCulture));
        sb.Append("H1 = ").AppendLine(headers[0]);
        sb.Append("H2 = ").AppendLine(headers[1]);
        sb.Append("H3 = ").AppendLine(headers[2]);
        sb.Append("H4 = ").Append(headers[3]);
        return sb.ToString();
    }

    /// <summary>
    /// Generates a valid Sing-box JSON outbound snippet for the given profile and obfuscation settings.
    /// </summary>
    public string GenerateSingBoxOutboundJson(VpnProfile profile, ObfuscationProfile obfuscation)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(obfuscation);

        string outboundType = profile.Protocol switch
        {
            VpnProtocol.Shadowsocks => "shadowsocks",
            VpnProtocol.WireGuard or VpnProtocol.AmneziaWG => "wireguard",
            _ => "vless"
        };

        string sni = !string.IsNullOrWhiteSpace(obfuscation.SniSpoofHost)
            ? obfuscation.SniSpoofHost
            : profile.Metadata.GetValueOrDefault("sni", "www.microsoft.com");

        var outbound = new Dictionary<string, object?>
        {
            ["type"] = outboundType,
            ["tag"] = string.IsNullOrWhiteSpace(profile.Name) ? "proxy-out" : profile.Name,
            ["server"] = profile.EndpointHost,
            ["server_port"] = profile.EndpointPort
        };

        if (outboundType == "vless")
        {
            outbound["uuid"] = profile.Metadata.GetValueOrDefault("uuid", string.Empty);
            outbound["flow"] = profile.Metadata.GetValueOrDefault("flow", "xtls-rprx-vision");
            outbound["tls"] = BuildSingBoxTls(profile, obfuscation, sni);
        }
        else if (outboundType == "shadowsocks")
        {
            outbound["method"] = profile.Metadata.GetValueOrDefault("method", "2022-blake3-aes-128-gcm");
            outbound["password"] = profile.Metadata.GetValueOrDefault("password", string.Empty);
            outbound["udp_over_tcp"] = true;
        }
        else if (outboundType == "wireguard")
        {
            outbound["private_key"] = profile.PrivateKey ?? string.Empty;
            outbound["peer_public_key"] = profile.PublicKey ?? string.Empty;
            outbound["mtu"] = profile.Mtu > 0 ? profile.Mtu : 1420;
            if (!string.IsNullOrWhiteSpace(profile.PresharedKey))
            {
                outbound["pre_shared_key"] = profile.PresharedKey;
            }
        }

        return JsonSerializer.Serialize(outbound, IndentedJsonOptions);
    }

    /// <summary>
    /// Generates a valid Xray VLESS-Reality JSON outbound snippet.
    /// </summary>
    public string GenerateXrayVlessRealityJson(VpnProfile profile, string sniHost)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string resolvedSni = string.IsNullOrWhiteSpace(sniHost)
            ? profile.Metadata.GetValueOrDefault("sni", "www.microsoft.com")
            : sniHost.Trim();

        string uuid = profile.Metadata.GetValueOrDefault("uuid", string.Empty);
        string flow = profile.Metadata.GetValueOrDefault("flow", "xtls-rprx-vision");
        string publicKey = profile.PublicKey ?? profile.Metadata.GetValueOrDefault("pbk", string.Empty);
        string shortId = profile.Metadata.GetValueOrDefault("sid", string.Empty);
        string fingerprint = profile.Metadata.GetValueOrDefault("fp", "chrome");

        var outbound = new Dictionary<string, object?>
        {
            ["tag"] = string.IsNullOrWhiteSpace(profile.Name) ? "vless-reality" : profile.Name,
            ["protocol"] = "vless",
            ["settings"] = new Dictionary<string, object?>
            {
                ["vnext"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["address"] = profile.EndpointHost,
                        ["port"] = profile.EndpointPort,
                        ["users"] = new[]
                        {
                            new Dictionary<string, object?>
                            {
                                ["id"] = uuid,
                                ["encryption"] = "none",
                                ["flow"] = flow
                            }
                        }
                    }
                }
            },
            ["streamSettings"] = new Dictionary<string, object?>
            {
                ["network"] = profile.Metadata.GetValueOrDefault("type", "tcp"),
                ["security"] = "reality",
                ["realitySettings"] = new Dictionary<string, object?>
                {
                    ["show"] = false,
                    ["fingerprint"] = fingerprint,
                    ["serverName"] = resolvedSni,
                    ["publicKey"] = publicKey,
                    ["shortId"] = shortId,
                    ["spiderX"] = "/"
                }
            }
        };

        return JsonSerializer.Serialize(outbound, IndentedJsonOptions);
    }

    private static Dictionary<string, object?> BuildSingBoxTls(
        VpnProfile profile,
        ObfuscationProfile obfuscation,
        string sni)
    {
        bool useReality = string.Equals(obfuscation.TransportSecurity, "reality", StringComparison.OrdinalIgnoreCase);
        var tls = new Dictionary<string, object?>
        {
            ["enabled"] = true,
            ["server_name"] = sni,
            ["utls"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["fingerprint"] = profile.Metadata.GetValueOrDefault("fp", "chrome")
            }
        };

        if (useReality)
        {
            tls["reality"] = new Dictionary<string, object?>
            {
                ["enabled"] = true,
                ["public_key"] = profile.PublicKey ?? profile.Metadata.GetValueOrDefault("pbk", string.Empty),
                ["short_id"] = profile.Metadata.GetValueOrDefault("sid", string.Empty)
            };
        }

        return tls;
    }

    private static string[] ParseHeaderMagic(string? headerMagic)
    {
        string[] defaults = { "1001", "2002", "3003", "4004" };
        if (string.IsNullOrWhiteSpace(headerMagic))
        {
            return defaults;
        }

        string[] parts = headerMagic.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (int i = 0; i < Math.Min(parts.Length, 4); i++)
        {
            if (uint.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                defaults[i] = parts[i];
            }
        }

        return defaults;
    }
}
