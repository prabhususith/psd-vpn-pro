using System;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Routing;

/// <summary>
/// Double-VPN and Multi-Hop chain builder, validator, and latency estimator.
/// </summary>
public sealed class MultiHopRouter : IMultiHopRouter
{
    private const int HopOverheadMs = 12;

    /// <inheritdoc />
    public MultiHopChain BuildChain(
        ServerLocation entry,
        ServerLocation exit,
        ServerLocation? relay = null,
        VpnProtocol entryProtocol = VpnProtocol.WireGuard,
        VpnProtocol exitProtocol = VpnProtocol.WireGuard)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(exit);

        var chainId = relay is null
            ? $"{entry.Id}->{exit.Id}"
            : $"{entry.Id}->{relay.Id}->{exit.Id}";

        return new MultiHopChain(
            ChainId: chainId,
            EntryNode: entry,
            RelayNode: relay,
            ExitNode: exit,
            EntryProtocol: entryProtocol,
            ExitProtocol: exitProtocol);
    }

    /// <inheritdoc />
    public bool ValidateChain(MultiHopChain chain, out string? reason)
    {
        if (chain is null)
        {
            reason = "Multi-hop chain cannot be null.";
            return false;
        }

        if (chain.EntryNode is null || chain.ExitNode is null)
        {
            reason = "Both entry and exit nodes are required.";
            return false;
        }

        if (string.Equals(chain.EntryNode.Id, chain.ExitNode.Id, StringComparison.OrdinalIgnoreCase))
        {
            reason = "Entry and exit nodes must be distinct servers.";
            return false;
        }

        if (chain.RelayNode is not null)
        {
            if (string.Equals(chain.RelayNode.Id, chain.EntryNode.Id, StringComparison.OrdinalIgnoreCase))
            {
                reason = "Relay node cannot be the same as the entry node.";
                return false;
            }

            if (string.Equals(chain.RelayNode.Id, chain.ExitNode.Id, StringComparison.OrdinalIgnoreCase))
            {
                reason = "Relay node cannot be the same as the exit node.";
                return false;
            }
        }

        reason = null;
        return true;
    }

    /// <inheritdoc />
    public int EstimateCombinedLatencyMs(MultiHopChain chain)
    {
        ArgumentNullException.ThrowIfNull(chain);

        var entryMs = Math.Max(0, chain.EntryNode.LatencyMs);
        var relayMs = chain.RelayNode is null ? 0 : Math.Max(0, chain.RelayNode.LatencyMs);
        var exitMs = Math.Max(0, chain.ExitNode.LatencyMs);

        return entryMs + relayMs + exitMs + HopOverheadMs;
    }
}
