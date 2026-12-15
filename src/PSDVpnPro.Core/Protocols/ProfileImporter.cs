using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Protocols;

/// <summary>
/// Unified profile importer supporting WireGuard .conf, OpenVPN .ovpn, ss://, vless://, and Sing-box/Xray JSON.
/// </summary>
public sealed class ProfileImporter : IProfileImporter
{
    private readonly IWireGuardManager _wireGuardManager;
    private readonly IOpenVpnManager _openVpnManager;

    public ProfileImporter()
        : this(new WireGuardManager(), new OpenVpnManager())
    {
    }

    public ProfileImporter(IWireGuardManager wireGuardManager, IOpenVpnManager openVpnManager)
    {
        _wireGuardManager = wireGuardManager ?? throw new ArgumentNullException(nameof(wireGuardManager));
        _openVpnManager = openVpnManager ?? throw new ArgumentNullException(nameof(openVpnManager));
    }

    /// <summary>
    /// Determines whether the provided text or URI matches a supported VPN profile format.
    /// </summary>
    public bool CanParse(string contentOrUri)
    {
        if (string.IsNullOrWhiteSpace(contentOrUri))
        {
            return false;
        }

        string trimmed = contentOrUri.Trim();
        if (trimmed.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) &&
            trimmed.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return TryDetectJsonFormat(trimmed);
        }

        return trimmed.Contains("remote ", StringComparison.OrdinalIgnoreCase) &&
               (trimmed.Contains("dev ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("client", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Imports a VPN profile from raw configuration text, JSON, or an embedded URI.
    /// </summary>
    public VpnProfile ImportFromText(string content, string? suggestedName = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        string trimmed = content.Trim();
        string fallbackName = string.IsNullOrWhiteSpace(suggestedName) ? "Imported Profile" : suggestedName.Trim();

        if (trimmed.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            return ImportFromUri(trimmed);
        }

        if (trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) &&
            trimmed.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
        {
            return _wireGuardManager.ParseConfig(trimmed, fallbackName);
        }

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return ParseJsonProfile(trimmed, fallbackName);
        }

        if (trimmed.Contains("remote ", StringComparison.OrdinalIgnoreCase))
        {
            return _openVpnManager.ParseOvpn(trimmed, fallbackName);
        }

        throw new FormatException("Unrecognized VPN profile format.");
    }

    /// <summary>
    /// Imports a VPN profile from an ss:// (SIP002 or legacy base64) or vless:// URI.
    /// </summary>
    public VpnProfile ImportFromUri(string uri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        string trimmed = uri.Trim();

        if (trimmed.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseShadowsocksUri(trimmed);
        }

        if (trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            return ParseVlessUri(trimmed);
        }

        throw new FormatException("Unsupported URI scheme. Expected ss:// or vless://.");
    }

    private static bool TryDetectJsonFormat(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return root.TryGetProperty("outbounds", out _) ||
                   root.TryGetProperty("type", out _) ||
                   root.TryGetProperty("protocol", out _) ||
                   root.TryGetProperty("server", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static VpnProfile ParseJsonProfile(string json, string fallbackName)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement target = doc.RootElement;

        if (target.ValueKind == JsonValueKind.Object &&
            target.TryGetProperty("outbounds", out JsonElement outbounds) &&
            outbounds.ValueKind == JsonValueKind.Array &&
            outbounds.GetArrayLength() > 0)
        {
            target = outbounds[0];
        }

        if (target.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("JSON profile must contain an outbound object.");
        }

        string tag = GetStringProperty(target, "tag") ?? fallbackName;

        // Sing-box format: { "type": "vless"|"shadowsocks"|"wireguard", "server": "...", "server_port": 443 }
        if (target.TryGetProperty("type", out _))
        {
            return ParseSingBoxOutbound(target, tag, json);
        }

        // Xray format: { "protocol": "vless", "settings": { "vnext": [...] }, "streamSettings": { ... } }
        if (target.TryGetProperty("protocol", out _))
        {
            return ParseXrayOutbound(target, tag, json);
        }

        throw new FormatException("JSON does not match Sing-box or Xray outbound schema.");
    }

    private static VpnProfile ParseSingBoxOutbound(JsonElement obj, string name, string rawJson)
    {
        string type = (GetStringProperty(obj, "type") ?? "vless").ToLowerInvariant();
        string server = GetStringProperty(obj, "server") ?? string.Empty;
        int port = GetIntProperty(obj, "server_port") ?? 443;
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        VpnProtocol protocol = type switch
        {
            "shadowsocks" => VpnProtocol.Shadowsocks,
            "wireguard" => VpnProtocol.WireGuard,
            _ => VpnProtocol.SingBox
        };

        string? publicKey = GetStringProperty(obj, "peer_public_key");
        string? privateKey = GetStringProperty(obj, "private_key");
        string? psk = GetStringProperty(obj, "pre_shared_key");

        CopyIfPresent(obj, "uuid", metadata);
        CopyIfPresent(obj, "flow", metadata);
        CopyIfPresent(obj, "method", metadata);
        CopyIfPresent(obj, "password", metadata);

        if (obj.TryGetProperty("tls", out JsonElement tls) && tls.ValueKind == JsonValueKind.Object)
        {
            CopyIfPresent(tls, "server_name", metadata, "sni");
            if (tls.TryGetProperty("reality", out JsonElement reality) && reality.ValueKind == JsonValueKind.Object)
            {
                publicKey ??= GetStringProperty(reality, "public_key");
                CopyIfPresent(reality, "short_id", metadata, "sid");
            }
        }

        return new VpnProfile(
            Id: Guid.NewGuid().ToString("N"),
            Name: name,
            Protocol: protocol,
            EndpointHost: server,
            EndpointPort: port,
            PublicKey: publicKey,
            PrivateKey: privateKey,
            PresharedKey: psk,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: Array.Empty<string>(),
            Mtu: GetIntProperty(obj, "mtu") ?? 1420,
            RawConfig: rawJson,
            Metadata: metadata);
    }

    private static VpnProfile ParseXrayOutbound(JsonElement obj, string name, string rawJson)
    {
        string protoStr = (GetStringProperty(obj, "protocol") ?? "vless").ToLowerInvariant();
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string server = string.Empty;
        int port = 443;
        string? publicKey = null;

        if (obj.TryGetProperty("settings", out JsonElement settings) &&
            settings.TryGetProperty("vnext", out JsonElement vnext) &&
            vnext.ValueKind == JsonValueKind.Array &&
            vnext.GetArrayLength() > 0)
        {
            JsonElement first = vnext[0];
            server = GetStringProperty(first, "address") ?? string.Empty;
            port = GetIntProperty(first, "port") ?? 443;

            if (first.TryGetProperty("users", out JsonElement users) &&
                users.ValueKind == JsonValueKind.Array &&
                users.GetArrayLength() > 0)
            {
                JsonElement user = users[0];
                CopyIfPresent(user, "id", metadata, "uuid");
                CopyIfPresent(user, "flow", metadata);
                CopyIfPresent(user, "encryption", metadata);
            }
        }

        if (obj.TryGetProperty("streamSettings", out JsonElement stream))
        {
            CopyIfPresent(stream, "network", metadata, "type");
            CopyIfPresent(stream, "security", metadata);
            if (stream.TryGetProperty("realitySettings", out JsonElement reality))
            {
                publicKey = GetStringProperty(reality, "publicKey");
                CopyIfPresent(reality, "serverName", metadata, "sni");
                CopyIfPresent(reality, "shortId", metadata, "sid");
                CopyIfPresent(reality, "fingerprint", metadata, "fp");
            }
        }

        VpnProtocol protocol = protoStr == "shadowsocks"
            ? VpnProtocol.Shadowsocks
            : VpnProtocol.XrayVlessReality;

        return new VpnProfile(
            Id: Guid.NewGuid().ToString("N"),
            Name: name,
            Protocol: protocol,
            EndpointHost: server,
            EndpointPort: port,
            PublicKey: publicKey,
            PrivateKey: null,
            PresharedKey: null,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: Array.Empty<string>(),
            Mtu: 1420,
            RawConfig: rawJson,
            Metadata: metadata);
    }

    private static VpnProfile ParseShadowsocksUri(string uri)
    {
        string remainder = uri["ss://".Length..];
        string name = "Shadowsocks Profile";

        int hashIdx = remainder.IndexOf('#');
        if (hashIdx >= 0)
        {
            string rawFragment = remainder[(hashIdx + 1)..];
            if (!string.IsNullOrWhiteSpace(rawFragment))
            {
                name = Uri.UnescapeDataString(rawFragment);
            }
            remainder = remainder[..hashIdx];
        }

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int queryIdx = remainder.IndexOf('?');
        if (queryIdx >= 0)
        {
            string query = remainder[(queryIdx + 1)..];
            ParseQueryIntoMetadata(query, metadata);
            remainder = remainder[..queryIdx];
        }

        remainder = remainder.TrimEnd('/');

        string userInfo;
        string hostPort;
        int atIdx = remainder.LastIndexOf('@');
        if (atIdx >= 0)
        {
            // SIP002: ss://BASE64(method:password)@host:port or ss://method:password@host:port
            string rawUserInfo = remainder[..atIdx];
            hostPort = remainder[(atIdx + 1)..];
            userInfo = rawUserInfo.Contains(':', StringComparison.Ordinal)
                ? rawUserInfo
                : DecodeBase64Flexible(rawUserInfo);
        }
        else
        {
            // Legacy: ss://BASE64(method:password@host:port)
            string decoded = DecodeBase64Flexible(remainder);
            int decodedAt = decoded.LastIndexOf('@');
            if (decodedAt < 0)
            {
                throw new FormatException("Invalid Shadowsocks URI: missing '@' separator.");
            }
            userInfo = decoded[..decodedAt];
            hostPort = decoded[(decodedAt + 1)..];
        }

        int colonUserIdx = userInfo.IndexOf(':');
        if (colonUserIdx <= 0)
        {
            throw new FormatException("Invalid Shadowsocks URI: missing method:password.");
        }

        metadata["method"] = userInfo[..colonUserIdx];
        metadata["password"] = userInfo[(colonUserIdx + 1)..];

        (string host, int port) = ParseHostPort(hostPort, 8388);
        if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535)
        {
            throw new FormatException("Invalid Shadowsocks URI: invalid host or port.");
        }

        return new VpnProfile(
            Id: Guid.NewGuid().ToString("N"),
            Name: name,
            Protocol: VpnProtocol.Shadowsocks,
            EndpointHost: host,
            EndpointPort: port,
            PublicKey: null,
            PrivateKey: null,
            PresharedKey: null,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: Array.Empty<string>(),
            Mtu: 1420,
            RawConfig: uri,
            Metadata: metadata);
    }

    private static VpnProfile ParseVlessUri(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed))
        {
            throw new FormatException("Invalid VLESS URI.");
        }

        string name = !string.IsNullOrWhiteSpace(parsed.Fragment)
            ? Uri.UnescapeDataString(parsed.Fragment.TrimStart('#'))
            : "VLESS Reality Profile";

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(parsed.UserInfo))
        {
            metadata["uuid"] = Uri.UnescapeDataString(parsed.UserInfo);
        }

        if (!string.IsNullOrWhiteSpace(parsed.Query))
        {
            ParseQueryIntoMetadata(parsed.Query.TrimStart('?'), metadata);
        }

        int port = parsed.Port > 0 ? parsed.Port : 443;
        string? publicKey = metadata.GetValueOrDefault("pbk");

        return new VpnProfile(
            Id: Guid.NewGuid().ToString("N"),
            Name: name,
            Protocol: VpnProtocol.XrayVlessReality,
            EndpointHost: parsed.Host,
            EndpointPort: port,
            PublicKey: string.IsNullOrWhiteSpace(publicKey) ? null : publicKey,
            PrivateKey: null,
            PresharedKey: null,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: Array.Empty<string>(),
            Mtu: 1420,
            RawConfig: uri,
            Metadata: metadata);
    }

    private static void ParseQueryIntoMetadata(string query, Dictionary<string, string> metadata)
    {
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eqIdx = pair.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            string key = Uri.UnescapeDataString(pair[..eqIdx]);
            string value = Uri.UnescapeDataString(pair[(eqIdx + 1)..]);
            metadata[key] = value;
        }
    }

    private static string DecodeBase64Flexible(string input)
    {
        string normalized = input.Trim().Replace('-', '+').Replace('_', '/');
        int mod = normalized.Length % 4;
        if (mod > 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - mod), '=');
        }

        byte[] bytes = Convert.FromBase64String(normalized);
        return Encoding.UTF8.GetString(bytes);
    }

    private static (string Host, int Port) ParseHostPort(string hostPort, int defaultPort)
    {
        string trimmed = hostPort.Trim();
        if (trimmed.StartsWith('['))
        {
            int closeIdx = trimmed.IndexOf(']');
            if (closeIdx > 1)
            {
                string host = trimmed[1..closeIdx];
                if (closeIdx + 1 < trimmed.Length && trimmed[closeIdx + 1] == ':' &&
                    int.TryParse(trimmed[(closeIdx + 2)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port))
                {
                    return (host, port);
                }
                return (host, defaultPort);
            }
        }

        int colonIdx = trimmed.LastIndexOf(':');
        if (colonIdx > 0 && colonIdx < trimmed.Length - 1 &&
            int.TryParse(trimmed[(colonIdx + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPort))
        {
            return (trimmed[..colonIdx], parsedPort);
        }

        return (trimmed, defaultPort);
    }

    private static string? GetStringProperty(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static int? GetIntProperty(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.Number &&
               prop.TryGetInt32(out int value)
            ? value
            : null;
    }

    private static void CopyIfPresent(JsonElement obj, string sourceProp, Dictionary<string, string> metadata, string? targetKey = null)
    {
        string? value = GetStringProperty(obj, sourceProp);
        if (!string.IsNullOrWhiteSpace(value))
        {
            metadata[targetKey ?? sourceProp] = value;
        }
    }
}
