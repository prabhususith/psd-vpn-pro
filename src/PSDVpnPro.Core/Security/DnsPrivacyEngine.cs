using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Security;

/// <summary>
/// DNS privacy engine supporting DoH, DoT, DNSCrypt, custom static resolvers, and O(1) category blocklists.
/// </summary>
public sealed class DnsPrivacyEngine : IDnsPrivacyEngine
{
    private const string DefaultDnsIp = "1.1.1.2";

    private readonly object _sync = new();
    private readonly Dictionary<string, HashSet<string>> _categories = new(StringComparer.OrdinalIgnoreCase)
    {
        ["malware"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        ["phishing"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        ["trackers"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        ["ads"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    };

    /// <inheritdoc />
    public int LoadedRuleCount
    {
        get
        {
            lock (_sync)
            {
                var total = 0;
                foreach (var set in _categories.Values)
                {
                    total += set.Count;
                }
                return total;
            }
        }
    }

    /// <inheritdoc />
    public async Task LoadBlocklistsAsync(string blocklistDirectory, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(blocklistDirectory) || !System.IO.Directory.Exists(blocklistDirectory))
        {
            lock (_sync)
            {
                foreach (var set in _categories.Values)
                {
                    set.Clear();
                }
            }
            return;
        }

        var loaded = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in _categories.Keys)
        {
            ct.ThrowIfCancellationRequested();
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var jsonPath = Path.Combine(blocklistDirectory, $"{category}.json");
            var txtPath = Path.Combine(blocklistDirectory, $"{category}.txt");

            if (File.Exists(jsonPath))
            {
                await LoadJsonBlocklistAsync(jsonPath, set, ct).ConfigureAwait(false);
            }
            else if (File.Exists(txtPath))
            {
                await LoadTextBlocklistAsync(txtPath, set, ct).ConfigureAwait(false);
            }

            loaded[category] = set;
        }

        lock (_sync)
        {
            foreach (var pair in loaded)
            {
                _categories[pair.Key] = pair.Value;
            }
        }
    }

    /// <inheritdoc />
    public DnsBlockDecision EvaluateDomain(string domain, VpnPreferences preferences)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return new DnsBlockDecision(string.Empty, false, null, null);
        }

        var normalized = NormalizeDomain(domain);
        if (string.IsNullOrEmpty(normalized))
        {
            return new DnsBlockDecision(string.Empty, false, null, null);
        }

        var prefs = preferences ?? new VpnPreferences();

        if (prefs.CustomDnsAllowlist is { Count: > 0 } &&
            MatchesCustomList(normalized, prefs.CustomDnsAllowlist))
        {
            return new DnsBlockDecision(normalized, false, "Allowlist", normalized);
        }

        if (prefs.CustomDnsDenylist is { Count: > 0 } &&
            MatchesCustomList(normalized, prefs.CustomDnsDenylist))
        {
            return new DnsBlockDecision(normalized, true, "CustomDeny", normalized);
        }

        lock (_sync)
        {
            if (prefs.BlockMalware && TryMatchCategory(normalized, "malware", out var malwareRule))
            {
                return new DnsBlockDecision(normalized, true, "malware", malwareRule);
            }

            if (prefs.BlockPhishing && TryMatchCategory(normalized, "phishing", out var phishingRule))
            {
                return new DnsBlockDecision(normalized, true, "phishing", phishingRule);
            }

            if (prefs.BlockTrackers && TryMatchCategory(normalized, "trackers", out var trackerRule))
            {
                return new DnsBlockDecision(normalized, true, "trackers", trackerRule);
            }

            if (prefs.BlockAds && TryMatchCategory(normalized, "ads", out var adRule))
            {
                return new DnsBlockDecision(normalized, true, "ads", adRule);
            }
        }

        return new DnsBlockDecision(normalized, false, null, null);
    }

    /// <inheritdoc />
    public string GetUpstreamEndpoint(VpnPreferences preferences)
    {
        var prefs = preferences ?? new VpnPreferences();
        var primary = string.IsNullOrWhiteSpace(prefs.PrimaryDns)
            ? DefaultDnsIp
            : prefs.PrimaryDns.Trim();

        return prefs.DnsMode switch
        {
            DnsPrivacyMode.SystemDefault => "system",
            DnsPrivacyMode.DnsOverHttps => primary.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? primary
                : $"https://{primary}/dns-query",
            DnsPrivacyMode.DnsOverTls => primary.StartsWith("tls://", StringComparison.OrdinalIgnoreCase)
                ? primary
                : $"tls://{primary}:853",
            DnsPrivacyMode.DnsCrypt => primary.StartsWith("sdns://", StringComparison.OrdinalIgnoreCase)
                ? primary
                : $"sdns://{primary}",
            DnsPrivacyMode.CustomStatic => primary,
            _ => primary
        };
    }

    private bool TryMatchCategory(string normalizedDomain, string category, out string? matchedRule)
    {
        matchedRule = null;
        if (!_categories.TryGetValue(category, out var domains) || domains.Count == 0)
        {
            return false;
        }

        var candidate = normalizedDomain;
        while (!string.IsNullOrEmpty(candidate))
        {
            if (domains.Contains(candidate))
            {
                matchedRule = candidate;
                return true;
            }

            var dotIndex = candidate.IndexOf('.');
            if (dotIndex < 0 || dotIndex == candidate.Length - 1)
            {
                break;
            }

            candidate = candidate[(dotIndex + 1)..];
        }

        return false;
    }

    private static bool MatchesCustomList(string normalizedDomain, IEnumerable<string> rules)
    {
        foreach (string rawRule in rules)
        {
            string rule = NormalizeDomain(rawRule);
            if (string.IsNullOrEmpty(rule)) continue;
            if (string.Equals(normalizedDomain, rule, StringComparison.OrdinalIgnoreCase) ||
                normalizedDomain.EndsWith($".{rule}", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeDomain(string domain)
    {
        return domain.Trim().TrimEnd('.').ToLowerInvariant();
    }

    private static async Task LoadJsonBlocklistAsync(string filePath, HashSet<string> target, CancellationToken ct)
    {
        await using var stream = File.OpenRead(filePath);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        var root = document.RootElement;

        JsonElement arrayElement;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("domains", out var domainsProp) &&
            domainsProp.ValueKind == JsonValueKind.Array)
        {
            arrayElement = domainsProp;
        }
        else if (root.ValueKind == JsonValueKind.Array)
        {
            arrayElement = root;
        }
        else
        {
            return;
        }

        foreach (var item in arrayElement.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var domain = item.GetString();
                if (!string.IsNullOrWhiteSpace(domain))
                {
                    target.Add(NormalizeDomain(domain));
                }
            }
        }
    }

    private static async Task LoadTextBlocklistAsync(string filePath, HashSet<string> target, CancellationToken ct)
    {
        using var reader = new StreamReader(filePath);
        while (!reader.EndOfStream)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var trimmed = line.Trim();
            if (trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.StartsWith("0.0.0.0 ", StringComparison.Ordinal) ||
                trimmed.StartsWith("127.0.0.1 ", StringComparison.Ordinal))
            {
                var spaceIdx = trimmed.IndexOf(' ');
                trimmed = trimmed[(spaceIdx + 1)..].Trim();
            }

            if (!string.IsNullOrWhiteSpace(trimmed))
            {
                target.Add(NormalizeDomain(trimmed));
            }
        }
    }
}
