using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Interfaces;

/// <summary>Core tunnel lifecycle orchestrator.</summary>
public interface IVpnTunnelEngine
{
    TunnelState CurrentState { get; }
    ServerLocation? ActiveServer { get; }
    VpnProfile? ActiveProfile { get; }
    event EventHandler<TunnelState>? StateChanged;
    Task<bool> ConnectAsync(ServerLocation server, VpnProfile? profile = null, CancellationToken ct = default);
    Task<bool> ConnectMultiHopAsync(MultiHopChain chain, CancellationToken ct = default);
    Task DisconnectAsync(CancellationToken ct = default);
    TelemetrySample GetLatestTelemetry();
}

/// <summary>WireGuard configuration parser, keypair generator, and Post-Quantum PSK manager.</summary>
public interface IWireGuardManager
{
    (string PrivateKey, string PublicKey) GenerateKeyPair();
    string GeneratePostQuantumPresharedKey();
    VpnProfile ParseConfig(string configContent, string profileName);
    string SerializeConfig(VpnProfile profile);
    bool ValidateConfig(string configContent, out IReadOnlyList<string> errors);
}

/// <summary>OpenVPN .ovpn parser and directive validator.</summary>
public interface IOpenVpnManager
{
    VpnProfile ParseOvpn(string ovpnContent, string profileName);
    string SerializeOvpn(VpnProfile profile);
    bool ValidateOvpn(string ovpnContent, out IReadOnlyList<string> errors);
}

/// <summary>DPI-bypass and obfuscation engine (AmneziaWG, Sing-box, Xray, Shadowsocks, Tor).</summary>
public interface IObfuscationEngine
{
    ObfuscationProfile BuildProfile(VpnProtocol protocol, bool strictDpiBypass);
    string GenerateAmneziaWgParameters(ObfuscationProfile profile);
    string GenerateSingBoxOutboundJson(VpnProfile profile, ObfuscationProfile obfuscation);
    string GenerateXrayVlessRealityJson(VpnProfile profile, string sniHost);
}

/// <summary>System-wide Kill Switch rule generator and state controller.</summary>
public interface IKillSwitchService
{
    bool IsEngaged { get; }
    bool IsPermanentMode { get; }
    IReadOnlyList<string> BuildFirewallRules(string tunnelInterfaceAlias, string? allowedEndpointIp, int allowedPort, bool allowLan);
    Task EngageAsync(string? allowedEndpointIp, int allowedPort, bool permanent, bool allowLan, CancellationToken ct = default);
    Task DisengageAsync(CancellationToken ct = default);
}

/// <summary>Application and CIDR subnet split-tunneling engine.</summary>
public interface ISplitTunnelService
{
    bool IsIpInCidr(string ipAddress, string cidr);
    bool ShouldBypassTunnelForIp(string ipAddress, SplitTunnelMode mode, IReadOnlyList<string> configuredCidrs, bool allowLan);
    bool ShouldBypassTunnelForApp(string appPathOrPackage, SplitTunnelMode mode, IReadOnlyList<string> configuredApps);
    IReadOnlyList<string> ValidateCidrs(IEnumerable<string> cidrs);
}

/// <summary>DNS Privacy Engine (DoH, DoT, DNSCrypt, Ad/Tracker/Malware/Phishing Blocklist).</summary>
public interface IDnsPrivacyEngine
{
    int LoadedRuleCount { get; }
    Task LoadBlocklistsAsync(string blocklistDirectory, CancellationToken ct = default);
    DnsBlockDecision EvaluateDomain(string domain, VpnPreferences preferences);
    string GetUpstreamEndpoint(VpnPreferences preferences);
}

/// <summary>100+ Country and 300+ State/City server directory service.</summary>
public interface IServerDirectoryService
{
    IReadOnlyList<ServerLocation> AllServers { get; }
    Task LoadAsync(string locationsJsonPath, CancellationToken ct = default);
    IReadOnlyList<ServerLocation> Search(string? query = null, string? region = null, VpnProtocol? protocol = null, bool? multiHopOnly = null, bool? streamingOnly = null, bool? p2pOnly = null);
    ServerLocation? GetFastestServer(VpnProtocol? protocol = null);
    IReadOnlyList<string> GetDistinctCountries();
}

/// <summary>Double-VPN / Multi-Hop chain builder and validator.</summary>
public interface IMultiHopRouter
{
    MultiHopChain BuildChain(ServerLocation entry, ServerLocation exit, ServerLocation? relay = null, VpnProtocol entryProtocol = VpnProtocol.WireGuard, VpnProtocol exitProtocol = VpnProtocol.WireGuard);
    bool ValidateChain(MultiHopChain chain, out string? reason);
    int EstimateCombinedLatencyMs(MultiHopChain chain);
}

/// <summary>Public IP, DNS leak, IPv6 leak, WebRTC, and Kill Switch self-verifier.</summary>
public interface ILeakAuditService
{
    Task<LeakAuditReport> RunAuditAsync(VpnPreferences preferences, TunnelState currentState, ServerLocation? activeServer, CancellationToken ct = default, bool queryLivePublicIp = false);
}

/// <summary>Unified profile importer for .conf, .ovpn, ss://, vless://, and Sing-box/Xray JSON.</summary>
public interface IProfileImporter
{
    VpnProfile ImportFromText(string content, string? suggestedName = null);
    VpnProfile ImportFromUri(string uri);
    bool CanParse(string contentOrUri);
}

/// <summary>Resolves Portable Mode (doLocalConf.xml or --portable) vs AppData paths.</summary>
public interface IPortablePathResolver
{
    bool IsPortableMode { get; }
    string BaseDirectory { get; }
    string ConfigDirectory { get; }
    string ProfilesDirectory { get; }
    string LogsDirectory { get; }
    string BlocklistsDirectory { get; }
    string ThemesDirectory { get; }
    string PreferencesFilePath { get; }
}

/// <summary>Registry for Windows System Default + 120+ built-in + 1,000+ indexed themes.</summary>
public interface IThemeRegistry
{
    IReadOnlyList<ThemeDefinition> Themes { get; }
    Task LoadAsync(string? themesIndexPath = null, CancellationToken ct = default);
    ThemeDefinition GetThemeOrDefault(string themeId);
    double ComputeContrastRatio(string foregroundHex, string backgroundHex);
}

/// <summary>4-Tier Adaptive UI Experience Mode capability matrix.</summary>
public interface IExperienceModeService
{
    ExperienceMode CurrentMode { get; set; }
    bool IsFeatureVisible(string featureKey);
    IReadOnlyList<string> GetEnabledFeatures(ExperienceMode mode);
}
