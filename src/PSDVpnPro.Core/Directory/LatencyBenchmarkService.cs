using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Models;
using PSDVpnPro.Core.Protocols;

namespace PSDVpnPro.Core.Directory;

/// <summary>
/// Concurrent TCP/ICMP latency benchmarking service for server locations, with safe offline fallback.
/// </summary>
public sealed class LatencyBenchmarkService
{
    /// <summary>
    /// Probes live latencies for the given servers using bounded concurrency and falls back safely
    /// to each server's configured baseline latency when offline or unreachable.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, int>> ProbeLatenciesAsync(
        IEnumerable<ServerLocation> servers,
        int maxConcurrency = 16,
        int timeoutMs = 1500,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(servers);
        if (maxConcurrency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "Max concurrency must be positive.");
        }

        if (timeoutMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(timeoutMs), "Timeout must be positive.");
        }

        var serverList = servers.ToList();
        var results = new ConcurrentDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        var tasks = serverList.Select(async server =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                int measuredMs = await ProbeSingleAsync(server, timeoutMs, ct).ConfigureAwait(false);
                results[server.Id] = measuredMs;
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// Builds a Tor ControlPort command sequence for optional exit-country pinning and NEWNYM circuit rotation.
    /// </summary>
    public static string BuildTorControlCommand(string? exitCountryCode, bool newIdentity)
    {
        return VpnTunnelEngine.BuildTorControlCommand(exitCountryCode, newIdentity);
    }

    private static async Task<int> ProbeSingleAsync(ServerLocation server, int timeoutMs, CancellationToken ct)
    {
        int fallbackLatency = Math.Max(1, server.LatencyMs);
        if (string.IsNullOrWhiteSpace(server.EndpointHost))
        {
            return fallbackLatency;
        }

        if (server.DefaultPort > 0)
        {
            try
            {
                using var client = new TcpClient();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(timeoutMs);

                var sw = Stopwatch.StartNew();
                await client.ConnectAsync(server.EndpointHost, server.DefaultPort, timeoutCts.Token)
                    .ConfigureAwait(false);
                sw.Stop();

                return Math.Max(1, (int)sw.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Fall back to ICMP or baseline latency below.
            }
        }

        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(server.EndpointHost, timeoutMs).ConfigureAwait(false);
            if (reply.Status == IPStatus.Success)
            {
                return Math.Max(1, (int)reply.RoundtripTime);
            }
        }
        catch
        {
            // Offline or ICMP blocked; fall back safely to configured baseline latency.
        }

        return fallbackLatency;
    }
}
