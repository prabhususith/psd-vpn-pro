using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Security;

/// <summary>Snapshot of a local host network interface.</summary>
public sealed record LocalAdapterInfo(
    string Name,
    string InterfaceType,
    string OperationalStatus,
    string Ipv4Address,
    string GatewayAddress,
    string DnsServers
);

/// <summary>
/// Inspects local network adapters/gateways and computes a real-time 0-100 Security &amp; Privacy Posture Score.
/// </summary>
public sealed class LanDiscoveryService
{
    /// <summary>Enumerates active local network adapters with IPv4, gateway, and DNS metadata.</summary>
    public IReadOnlyList<LocalAdapterInfo> GetActiveAdapters()
    {
        var list = new List<LocalAdapterInfo>();
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                IPInterfaceProperties props = ni.GetIPProperties();
                string ipv4 = props.UnicastAddresses
                    .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?
                    .Address.ToString() ?? "--";
                string gw = props.GatewayAddresses
                    .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?
                    .Address.ToString() ?? "--";
                string dns = string.Join(", ", props.DnsAddresses
                    .Where(d => d.AddressFamily == AddressFamily.InterNetwork)
                    .Select(d => d.ToString()));
                if (string.IsNullOrWhiteSpace(dns)) dns = "--";

                list.Add(new LocalAdapterInfo(
                    Name: ni.Name,
                    InterfaceType: ni.NetworkInterfaceType.ToString(),
                    OperationalStatus: ni.OperationalStatus.ToString(),
                    Ipv4Address: ipv4,
                    GatewayAddress: gw,
                    DnsServers: dns));
            }
        }
        catch
        {
            // Return whatever adapters were safely enumerated.
        }

        return list;
    }

    /// <summary>Computes a deterministic 0-100 Privacy &amp; Security Posture Score.</summary>
    public static int ComputePostureScore(
        VpnPreferences preferences,
        TunnelState tunnelState,
        ServerLocation? activeServer)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        int score = 0;
        if (tunnelState == TunnelState.Connected) score += 35;
        if (preferences.KillSwitchEnabled) score += 20;
        if (preferences.DnsMode != DnsPrivacyMode.SystemDefault &&
            (preferences.BlockAds || preferences.BlockTrackers || preferences.BlockMalware || preferences.BlockPhishing))
        {
            score += 20;
        }
        else if (preferences.BlockAds || preferences.BlockMalware)
        {
            score += 10;
        }

        if (preferences.BlockIpv6Leaks) score += 10;
        if (preferences.WebRtcGuardEnabled) score += 5;

        if (preferences.EphemeralRamOnlyMode || (activeServer?.IsVerifiedWorking ?? false))
        {
            score += 10;
        }

        return Math.Clamp(score, 0, 100);
    }

    /// <summary>Computes a human-readable connection health grade (A+ through C) from posture score and latency.</summary>
    public static string ComputeHealthGrade(int postureScore, int latencyMs)
    {
        if (postureScore >= 90 && (latencyMs <= 0 || latencyMs <= 120)) return "Grade A+";
        if (postureScore >= 75) return "Grade A";
        if (postureScore >= 55) return "Grade B";
        return "Grade C";
    }
}
