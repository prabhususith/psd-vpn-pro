using System;
using System.Collections.Generic;

namespace PSDVpnPro.Core.Models;

/// <summary>Supported VPN tunnel protocols.</summary>
public enum VpnProtocol
{
    WireGuard,
    AmneziaWG,
    OpenVpnUdp,
    OpenVpnTcp,
    SingBox,
    XrayVlessReality,
    Shadowsocks,
    TorOrbotBridge
}

/// <summary>Adaptive UI experience tiers.</summary>
public enum ExperienceMode
{
    Basic,
    Moderate,
    Recommended,
    Advanced
}

/// <summary>Tunnel connection lifecycle states.</summary>
public enum TunnelState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
    Disconnecting,
    KillSwitchEngaged,
    Error
}

/// <summary>Split-tunneling rule direction.</summary>
public enum SplitTunnelMode
{
    Disabled,
    ExcludeSelected,
    IncludeOnlySelected
}

/// <summary>DNS privacy transport modes.</summary>
public enum DnsPrivacyMode
{
    SystemDefault,
    DnsOverHttps,
    DnsOverTls,
    DnsCrypt,
    CustomStatic
}

/// <summary>Represents a server location in the 100+ country directory.</summary>
public sealed record ServerLocation(
    string Id,
    string CountryCode,
    string CountryName,
    string Region,
    string StateOrProvince,
    string City,
    double Latitude,
    double Longitude,
    int LatencyMs,
    int LoadPercent,
    IReadOnlyList<VpnProtocol> SupportedProtocols,
    bool SupportsMultiHop,
    bool SupportsTorOverVpn,
    bool SupportsP2P,
    bool SupportsStreaming,
    string EndpointHost,
    int DefaultPort,
    bool IsVerifiedWorking = false,
    int LiveExitRelays = 0
);

/// <summary>Parsed or imported VPN profile.</summary>
public sealed record VpnProfile(
    string Id,
    string Name,
    VpnProtocol Protocol,
    string EndpointHost,
    int EndpointPort,
    string? PublicKey,
    string? PrivateKey,
    string? PresharedKey,
    IReadOnlyList<string> AllowedIps,
    IReadOnlyList<string> DnsServers,
    int Mtu,
    string RawConfig,
    Dictionary<string, string> Metadata
);

/// <summary>AmneziaWG / Sing-box / Xray obfuscation parameters.</summary>
public sealed record ObfuscationProfile(
    VpnProtocol Protocol,
    int JunkPacketCount,
    int JunkPacketMinSize,
    int JunkPacketMaxSize,
    int InitPacketJunkSize,
    int ResponsePacketJunkSize,
    string? HeaderMagic,
    string? SniSpoofHost,
    string? TransportSecurity
);

/// <summary>Multi-hop chain definition (entry -> optional relay -> exit).</summary>
public sealed record MultiHopChain(
    string ChainId,
    ServerLocation EntryNode,
    ServerLocation? RelayNode,
    ServerLocation ExitNode,
    VpnProtocol EntryProtocol,
    VpnProtocol ExitProtocol
);

/// <summary>Real-time tunnel telemetry sample.</summary>
public sealed record TelemetrySample(
    DateTimeOffset Timestamp,
    long BytesReceivedPerSec,
    long BytesSentPerSec,
    long TotalBytesReceived,
    long TotalBytesSent,
    int LatencyMs,
    double PacketLossPercent,
    TunnelState State
);

/// <summary>Leak audit result covering IP, DNS, IPv6, WebRTC, and Kill Switch.</summary>
public sealed record LeakAuditReport(
    DateTimeOffset AuditedAt,
    string ObservedPublicIp,
    string ObservedCountryCode,
    bool IsVpnIpActive,
    bool DnsLeakDetected,
    bool Ipv6LeakDetected,
    bool WebRtcGuardActive,
    bool KillSwitchVerified,
    IReadOnlyList<string> ObservedDnsResolvers,
    IReadOnlyList<string> Findings
);

/// <summary>DNS blocklist category counts and lookup status.</summary>
public sealed record DnsBlockDecision(
    string Domain,
    bool Blocked,
    string? Category,
    string? MatchedRule
);

/// <summary>UI Theme definition.</summary>
public sealed record ThemeDefinition(
    string Id,
    string Name,
    string Category,
    bool IsDark,
    bool IsSystemDefault,
    string BackgroundHex,
    string SurfaceHex,
    string SurfaceAltHex,
    string AccentHex,
    string TextPrimaryHex,
    string TextSecondaryHex,
    string BorderHex,
    string SuccessHex,
    string WarningHex,
    string DangerHex
);

/// <summary>Persistent user preferences (stored in Portable config or AppData).</summary>
public sealed class VpnPreferences
{
    public ExperienceMode ExperienceMode { get; set; } = ExperienceMode.Recommended;
    public string ActiveThemeId { get; set; } = "system-default";
    public VpnProtocol PreferredProtocol { get; set; } = VpnProtocol.WireGuard;
    public bool KillSwitchEnabled { get; set; } = true;
    public bool PermanentKillSwitch { get; set; } = false;
    public bool EphemeralRamOnlyMode { get; set; } = false;
    public bool AutoConnectOnStartup { get; set; } = false;
    public bool AutoConnectOnUntrustedWifi { get; set; } = true;
    public bool BlockIpv6Leaks { get; set; } = true;
    public bool WebRtcGuardEnabled { get; set; } = true;
    public DnsPrivacyMode DnsMode { get; set; } = DnsPrivacyMode.DnsOverHttps;
    public string PrimaryDns { get; set; } = "1.1.1.2";
    public string SecondaryDns { get; set; } = "9.9.9.9";
    public bool BlockAds { get; set; } = true;
    public bool BlockTrackers { get; set; } = true;
    public bool BlockMalware { get; set; } = true;
    public bool BlockPhishing { get; set; } = true;
    public SplitTunnelMode SplitTunnelMode { get; set; } = SplitTunnelMode.ExcludeSelected;
    public bool AllowLanBypass { get; set; } = true;
    public List<string> SplitTunnelApps { get; set; } = new();
    public List<string> SplitTunnelCidrs { get; set; } = new() { "192.168.0.0/16", "10.0.0.0/8", "172.16.0.0/12" };
    public List<string> FavoriteServerIds { get; set; } = new();
    public List<string> RecentServerIds { get; set; } = new();
    public int WireGuardMtu { get; set; } = 1420;
    public bool PostQuantumPskEnabled { get; set; } = true;
    public bool ObfuscationEnabled { get; set; } = false;
    public int LocalSocks5Port { get; set; } = 10808;
    public bool EnableLocalSocks5Proxy { get; set; } = false;
    public string? LastSelectedServerId { get; set; }
    public List<string> CustomDnsAllowlist { get; set; } = new();
    public List<string> CustomDnsDenylist { get; set; } = new();
}
