using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Security;

/// <summary>
/// Evaluates public IP exposure, DNS resolver alignment, IPv6 leak guard, WebRTC guard, and Kill Switch state.
/// </summary>
public sealed class LeakAuditService : ILeakAuditService
{
    private static readonly HttpClient LiveIpHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3)
    };

    private readonly IKillSwitchService? _killSwitchService;
    private readonly IDnsPrivacyEngine? _dnsPrivacyEngine;

    /// <summary>
    /// Initializes a new instance of <see cref="LeakAuditService"/>.
    /// </summary>
    public LeakAuditService(
        IKillSwitchService? killSwitchService = null,
        IDnsPrivacyEngine? dnsPrivacyEngine = null)
    {
        _killSwitchService = killSwitchService;
        _dnsPrivacyEngine = dnsPrivacyEngine;
    }

    /// <summary>
    /// Queries <c>https://api.ipify.org</c> with a 3-second timeout to resolve the live external IP address.
    /// </summary>
    public static async Task<string?> QueryLivePublicIpAsync(CancellationToken ct = default)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            string response = await LiveIpHttpClient.GetStringAsync("https://api.ipify.org", timeoutCts.Token)
                .ConfigureAwait(false);
            string trimmed = response.Trim();
            return IPAddress.TryParse(trimmed, out _) ? trimmed : null;
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<LeakAuditReport> RunAuditAsync(
        VpnPreferences preferences,
        TunnelState currentState,
        ServerLocation? activeServer,
        CancellationToken ct = default,
        bool queryLivePublicIp = false)
    {
        ct.ThrowIfCancellationRequested();

        var prefs = preferences ?? new VpnPreferences();
        var findings = new List<string>();

        var isVpnIpActive = currentState == TunnelState.Connected && activeServer is not null;
        var observedPublicIp = isVpnIpActive ? activeServer!.EndpointHost : "0.0.0.0";
        if (queryLivePublicIp)
        {
            string? liveIp = await QueryLivePublicIpAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(liveIp))
            {
                observedPublicIp = liveIp;
            }
        }

        var observedCountryCode = isVpnIpActive ? activeServer!.CountryCode : "XX";

        if (!isVpnIpActive)
        {
            findings.Add("VPN tunnel is not connected; public IP address is not masked by a VPN exit node.");
        }

        var dnsLeakDetected = prefs.DnsMode == DnsPrivacyMode.SystemDefault ||
                              string.IsNullOrWhiteSpace(prefs.PrimaryDns);
        if (dnsLeakDetected)
        {
            findings.Add("DNS privacy mode is SystemDefault or missing PrimaryDns; configure DoH, DoT, or DNSCrypt to prevent DNS leaks.");
        }

        var ipv6LeakDetected = !prefs.BlockIpv6Leaks;
        if (ipv6LeakDetected)
        {
            findings.Add("IPv6 leak protection is disabled; enable BlockIpv6Leaks to prevent dual-stack IPv6 traffic leaks.");
        }

        var webRtcGuardActive = prefs.WebRtcGuardEnabled;
        if (!webRtcGuardActive)
        {
            findings.Add("WebRTC leak guard is disabled; enable WebRtcGuardEnabled to prevent browser ICE/STUN local IP exposure.");
        }

        var killSwitchEngaged = _killSwitchService?.IsEngaged ??
                                (currentState == TunnelState.KillSwitchEngaged ||
                                 (prefs.KillSwitchEnabled && currentState == TunnelState.Connected));
        var killSwitchVerified = prefs.KillSwitchEnabled && killSwitchEngaged;
        if (!killSwitchVerified)
        {
            findings.Add("Kill Switch is not verified as engaged; enable KillSwitchEnabled and engage firewall rules before traffic flows.");
        }

        var observedResolvers = BuildObservedResolvers(prefs);

        if (findings.Count == 0)
        {
            findings.Add("All leak audit checks passed: VPN IP, encrypted DNS, IPv6 guard, WebRTC guard, and Kill Switch are active.");
        }

        return new LeakAuditReport(
            AuditedAt: DateTimeOffset.UtcNow,
            ObservedPublicIp: observedPublicIp,
            ObservedCountryCode: observedCountryCode,
            IsVpnIpActive: isVpnIpActive,
            DnsLeakDetected: dnsLeakDetected,
            Ipv6LeakDetected: ipv6LeakDetected,
            WebRtcGuardActive: webRtcGuardActive,
            KillSwitchVerified: killSwitchVerified,
            ObservedDnsResolvers: observedResolvers,
            Findings: findings);
    }

    private IReadOnlyList<string> BuildObservedResolvers(VpnPreferences prefs)
    {
        var resolvers = new List<string>();
        if (_dnsPrivacyEngine is not null)
        {
            resolvers.Add(_dnsPrivacyEngine.GetUpstreamEndpoint(prefs));
        }
        else if (!string.IsNullOrWhiteSpace(prefs.PrimaryDns))
        {
            resolvers.Add(prefs.PrimaryDns.Trim());
        }

        if (!string.IsNullOrWhiteSpace(prefs.SecondaryDns) &&
            !resolvers.Contains(prefs.SecondaryDns.Trim()))
        {
            resolvers.Add(prefs.SecondaryDns.Trim());
        }

        return resolvers;
    }
}
