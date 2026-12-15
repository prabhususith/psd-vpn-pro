using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Interfaces;

namespace PSDVpnPro.Core.Security;

/// <summary>
/// System-wide Kill Switch rule generator and state controller using Windows netsh advfirewall rules.
/// </summary>
public sealed class KillSwitchService : IKillSwitchService
{
    private const string RulePrefix = "PSDVpnPro_KS_";
    private const string DefaultTunnelAlias = "PSDVpnProTun";

    private static readonly string[] LanCidrs =
    {
        "192.168.0.0/16",
        "10.0.0.0/8",
        "172.16.0.0/12"
    };

    private readonly object _sync = new();
    private readonly string _tunnelInterfaceAlias;
    private readonly bool _applySystemFirewallRules;
    private List<string> _activeRules = new();

    /// <summary>
    /// Initializes a new instance of <see cref="KillSwitchService"/>.
    /// </summary>
    /// <param name="tunnelInterfaceAlias">Network interface alias for the VPN tunnel.</param>
    /// <param name="applySystemFirewallRules">
    /// When true and running elevated on Windows, executes generated netsh commands against the host firewall.
    /// </param>
    public KillSwitchService(string tunnelInterfaceAlias = DefaultTunnelAlias, bool applySystemFirewallRules = false)
    {
        _tunnelInterfaceAlias = string.IsNullOrWhiteSpace(tunnelInterfaceAlias)
            ? DefaultTunnelAlias
            : tunnelInterfaceAlias.Trim();
        _applySystemFirewallRules = applySystemFirewallRules;
    }

    /// <inheritdoc />
    public bool IsEngaged { get; private set; }

    /// <inheritdoc />
    public bool IsPermanentMode { get; private set; }

    /// <summary>
    /// Gets the currently stored firewall rules from the most recent engagement.
    /// </summary>
    public IReadOnlyList<string> ActiveRules
    {
        get
        {
            lock (_sync)
            {
                return _activeRules.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> BuildFirewallRules(
        string tunnelInterfaceAlias,
        string? allowedEndpointIp,
        int allowedPort,
        bool allowLan)
    {
        var alias = string.IsNullOrWhiteSpace(tunnelInterfaceAlias)
            ? DefaultTunnelAlias
            : tunnelInterfaceAlias.Trim();

        var rules = new List<string>
        {
            BuildAddRuleCommand($"{RulePrefix}Allow_Loopback_IPv4", "allow", "remoteip=127.0.0.0/8"),
            BuildAddRuleCommand($"{RulePrefix}Allow_Loopback_IPv6", "allow", "remoteip=::1"),
            BuildAddRuleCommand($"{RulePrefix}Allow_DHCP_IPv4", "allow", "protocol=UDP localport=68 remoteport=67"),
            BuildAddRuleCommand($"{RulePrefix}Allow_DHCP_IPv6", "allow", "protocol=UDP localport=546 remoteport=547"),
            BuildAddRuleCommand($"{RulePrefix}Allow_Tunnel_{SanitizeRuleToken(alias)}", "allow", "interfacetype=ras")
        };

        if (allowLan)
        {
            for (var i = 0; i < LanCidrs.Length; i++)
            {
                rules.Add(BuildAddRuleCommand(
                    $"{RulePrefix}Allow_LAN_{i + 1}",
                    "allow",
                    $"remoteip={LanCidrs[i]}"));
            }
        }

        if (!string.IsNullOrWhiteSpace(allowedEndpointIp) &&
            IPAddress.TryParse(allowedEndpointIp.Trim(), out var parsedIp))
        {
            var portSegment = allowedPort is > 0 and <= 65535
                ? $" remoteport={allowedPort}"
                : string.Empty;

            if (!string.IsNullOrEmpty(portSegment))
            {
                rules.Add(BuildAddRuleCommand(
                    $"{RulePrefix}Allow_Endpoint_UDP",
                    "allow",
                    $"remoteip={parsedIp} protocol=UDP{portSegment}"));
                rules.Add(BuildAddRuleCommand(
                    $"{RulePrefix}Allow_Endpoint_TCP",
                    "allow",
                    $"remoteip={parsedIp} protocol=TCP{portSegment}"));
            }
            else
            {
                rules.Add(BuildAddRuleCommand(
                    $"{RulePrefix}Allow_Endpoint",
                    "allow",
                    $"remoteip={parsedIp}"));
            }
        }

        rules.Add(BuildAddRuleCommand($"{RulePrefix}Block_NonTunnel_Outbound", "block", "remoteip=any"));

        return rules;
    }

    /// <inheritdoc />
    public async Task EngageAsync(
        string? allowedEndpointIp,
        int allowedPort,
        bool permanent,
        bool allowLan,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var generatedRules = BuildFirewallRules(_tunnelInterfaceAlias, allowedEndpointIp, allowedPort, allowLan);

        lock (_sync)
        {
            _activeRules = new List<string>(generatedRules);
            IsEngaged = true;
            IsPermanentMode = permanent;
        }

        if (_applySystemFirewallRules && OperatingSystem.IsWindows() && IsRunningElevated())
        {
            await DeleteExistingRulesAsync(ct).ConfigureAwait(false);
            foreach (var command in generatedRules)
            {
                ct.ThrowIfCancellationRequested();
                await ExecuteNetshAsync(command, ct).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task DisengageAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        lock (_sync)
        {
            _activeRules.Clear();
            IsEngaged = false;
            IsPermanentMode = false;
        }

        if (_applySystemFirewallRules && OperatingSystem.IsWindows() && IsRunningElevated())
        {
            await DeleteExistingRulesAsync(ct).ConfigureAwait(false);
        }
    }

    private static string BuildAddRuleCommand(string ruleName, string action, string extraArgs) =>
        $"netsh advfirewall firewall add rule name=\"{ruleName}\" dir=out action={action} {extraArgs} enable=yes profile=any";

    private static string SanitizeRuleToken(string value)
    {
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_' && chars[i] != '-')
            {
                chars[i] = '_';
            }
        }
        return new string(chars);
    }

    private static bool IsRunningElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static async Task DeleteExistingRulesAsync(CancellationToken ct)
    {
        // Remove each known rule prefix group cleanly; netsh supports deleting by exact name or all.
        string[] knownNames =
        {
            $"{RulePrefix}Allow_Loopback_IPv4",
            $"{RulePrefix}Allow_Loopback_IPv6",
            $"{RulePrefix}Allow_DHCP_IPv4",
            $"{RulePrefix}Allow_DHCP_IPv6",
            $"{RulePrefix}Allow_LAN_1",
            $"{RulePrefix}Allow_LAN_2",
            $"{RulePrefix}Allow_LAN_3",
            $"{RulePrefix}Allow_Endpoint_UDP",
            $"{RulePrefix}Allow_Endpoint_TCP",
            $"{RulePrefix}Allow_Endpoint",
            $"{RulePrefix}Block_NonTunnel_Outbound"
        };

        foreach (var name in knownNames)
        {
            ct.ThrowIfCancellationRequested();
            await ExecuteNetshAsync($"netsh advfirewall firewall delete rule name=\"{name}\"", ct).ConfigureAwait(false);
        }
    }

    private static async Task ExecuteNetshAsync(string fullCommand, CancellationToken ct)
    {
        const string prefix = "netsh ";
        var arguments = fullCommand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? fullCommand[prefix.Length..]
            : fullCommand;

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        process.Start();
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
    }
}
