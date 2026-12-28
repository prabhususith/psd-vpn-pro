using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Directory;

/// <summary>
/// Loads and queries the global server directory across countries, regions, protocols, and capabilities.
/// </summary>
public sealed class ServerDirectoryService : IServerDirectoryService
{
    private const string DefaultRelativeIndexPath = "shared/servers/locations.index.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private IReadOnlyList<ServerLocation> _servers = Array.Empty<ServerLocation>();

    /// <inheritdoc />
    public IReadOnlyList<ServerLocation> AllServers => _servers;

    /// <inheritdoc />
    public async Task LoadAsync(string locationsJsonPath, CancellationToken ct = default)
    {
        string? resolvedPath = ResolveIndexPath(locationsJsonPath, DefaultRelativeIndexPath);
        if (resolvedPath is null)
        {
            _servers = Array.Empty<ServerLocation>();
            return;
        }

        string json = await File.ReadAllTextAsync(resolvedPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            _servers = Array.Empty<ServerLocation>();
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            _servers = root.Deserialize<List<ServerLocation>>(JsonOptions) ?? new List<ServerLocation>();
        }
        else if (root.ValueKind == JsonValueKind.Object &&
                 ((root.TryGetProperty("locations", out JsonElement serversElement) && serversElement.ValueKind == JsonValueKind.Array) ||
                  (root.TryGetProperty("servers", out serversElement) && serversElement.ValueKind == JsonValueKind.Array)))
        {
            _servers = serversElement.Deserialize<List<ServerLocation>>(JsonOptions) ?? new List<ServerLocation>();
        }
        else
        {
            _servers = Array.Empty<ServerLocation>();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ServerLocation> Search(
        string? query = null,
        string? region = null,
        VpnProtocol? protocol = null,
        bool? multiHopOnly = null,
        bool? streamingOnly = null,
        bool? p2pOnly = null)
    {
        IEnumerable<ServerLocation> results = _servers;

        if (!string.IsNullOrWhiteSpace(query))
        {
            string trimmed = query.Trim();
            results = results.Where(s =>
                s.CountryName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                s.CountryCode.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                s.StateOrProvince.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                s.City.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                s.Region.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                s.Id.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(region))
        {
            string trimmedRegion = region.Trim();
            results = results.Where(s =>
                string.Equals(s.Region, trimmedRegion, StringComparison.OrdinalIgnoreCase));
        }

        if (protocol.HasValue)
        {
            VpnProtocol targetProtocol = protocol.Value;
            results = results.Where(s => s.SupportedProtocols.Contains(targetProtocol));
        }

        if (multiHopOnly.HasValue)
        {
            results = results.Where(s => s.SupportsMultiHop == multiHopOnly.Value);
        }

        if (streamingOnly.HasValue)
        {
            results = results.Where(s => s.SupportsStreaming == streamingOnly.Value);
        }

        if (p2pOnly.HasValue)
        {
            results = results.Where(s => s.SupportsP2P == p2pOnly.Value);
        }

        return results
            .OrderBy(s => s.CountryName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.City, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.LatencyMs)
            .ToArray();
    }

    /// <inheritdoc />
    public ServerLocation? GetFastestServer(VpnProtocol? protocol = null)
    {
        IEnumerable<ServerLocation> candidates = _servers;
        if (protocol.HasValue)
        {
            VpnProtocol targetProtocol = protocol.Value;
            candidates = candidates.Where(s => s.SupportedProtocols.Contains(targetProtocol));
        }

        var working = candidates.Where(s => s.IsVerifiedWorking).ToList();
        if (working.Count > 0)
        {
            return working.MinBy(s => s.LatencyMs + (s.LoadPercent * 0.4));
        }

        return candidates.MinBy(s => s.LatencyMs + (s.LoadPercent * 0.4));
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetDistinctCountries()
    {
        return _servers
            .Select(s => s.CountryName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Queries live open-source relay directories (Tor Onionoo + VPNGate) to refresh working status.
    /// Returns the number of countries with verified live relays (0 if offline).
    /// </summary>
    public async Task<int> SyncLiveOpenSourceRelaysAsync(CancellationToken ct = default)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("PSDVpnPro/2.5.0");

        try
        {
            string onionooJson = await http.GetStringAsync(
                "https://onionoo.torproject.org/details?running=true&flag=Exit&fields=country", ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(onionooJson);
            if (doc.RootElement.TryGetProperty("relays", out JsonElement relays) && relays.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement relay in relays.EnumerateArray())
                {
                    if (relay.TryGetProperty("country", out JsonElement ccEl))
                    {
                        string? cc = ccEl.GetString()?.Trim().ToUpperInvariant();
                        if (!string.IsNullOrEmpty(cc) && cc.Length == 2)
                        {
                            counts[cc] = counts.GetValueOrDefault(cc) + 1;
                        }
                    }
                }
            }
        }
        catch
        {
            // Continue with other sources or cached directory state.
        }

        try
        {
            string vgCsv = await http.GetStringAsync("https://www.vpngate.net/api/iphone/", ct).ConfigureAwait(false);
            string[] lines = vgCsv.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 2; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.StartsWith('*') || line.Length == 0) continue;
                string[] cols = line.Split(',');
                if (cols.Length > 6)
                {
                    string cc = cols[6].Trim().ToUpperInvariant();
                    if (cc.Length == 2)
                    {
                        counts[cc] = counts.GetValueOrDefault(cc) + 1;
                    }
                }
            }
        }
        catch
        {
            // Best-effort secondary open-source feed.
        }

        if (counts.Count == 0)
        {
            return 0;
        }

        _servers = _servers.Select(s =>
        {
            int liveCount = counts.GetValueOrDefault(s.CountryCode.ToUpperInvariant());
            return s with
            {
                IsVerifiedWorking = liveCount > 0,
                LiveExitRelays = liveCount
            };
        }).ToArray();

        return counts.Count;
    }

    private static string? ResolveIndexPath(string? requestedPath, string fallbackRelativePath)
    {
        if (!string.IsNullOrWhiteSpace(requestedPath) && File.Exists(requestedPath))
        {
            return requestedPath;
        }

        string relative = string.IsNullOrWhiteSpace(requestedPath)
            ? fallbackRelativePath
            : requestedPath;

        string normalizedRelative = relative
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        string? current = AppContext.BaseDirectory;
        for (int depth = 0; depth < 7 && !string.IsNullOrEmpty(current); depth++)
        {
            string candidate = Path.Combine(current, normalizedRelative);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            if (!string.Equals(relative, fallbackRelativePath, StringComparison.OrdinalIgnoreCase))
            {
                string fallbackCandidate = Path.Combine(
                    current,
                    fallbackRelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fallbackCandidate))
                {
                    return fallbackCandidate;
                }
            }

            current = System.IO.Directory.GetParent(current)?.FullName;
        }

        return null;
    }
}
