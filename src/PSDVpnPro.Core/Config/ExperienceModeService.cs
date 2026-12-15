using System;
using System.Collections.Generic;
using System.Linq;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Config;

/// <summary>
/// Evaluates feature visibility across the 4-tier Adaptive UI Experience Mode matrix.
/// </summary>
public sealed class ExperienceModeService : IExperienceModeService
{
    private static readonly IReadOnlyDictionary<string, ExperienceMode> FeatureMinimumTier =
        new Dictionary<string, ExperienceMode>(StringComparer.OrdinalIgnoreCase)
        {
            ["quick_connect"] = ExperienceMode.Basic,
            ["country_picker"] = ExperienceMode.Basic,
            ["kill_switch"] = ExperienceMode.Basic,

            ["dns_blocker"] = ExperienceMode.Moderate,
            ["split_tunnel"] = ExperienceMode.Moderate,
            ["speed_graph"] = ExperienceMode.Moderate,
            ["protocol_selector"] = ExperienceMode.Moderate,

            ["state_city_explorer"] = ExperienceMode.Recommended,
            ["multi_hop"] = ExperienceMode.Recommended,
            ["custom_dns"] = ExperienceMode.Recommended,
            ["profile_importer"] = ExperienceMode.Recommended,
            ["leak_tester"] = ExperienceMode.Recommended,

            ["obfuscation"] = ExperienceMode.Advanced,
            ["post_quantum_psk"] = ExperienceMode.Advanced,
            ["raw_routing_inspector"] = ExperienceMode.Advanced,
            ["config_editor"] = ExperienceMode.Advanced,
            ["port_forwarding"] = ExperienceMode.Advanced,
            ["socks5_proxy"] = ExperienceMode.Advanced
        };

    /// <inheritdoc />
    public ExperienceMode CurrentMode { get; set; } = ExperienceMode.Recommended;

    /// <inheritdoc />
    public bool IsFeatureVisible(string featureKey)
    {
        if (string.IsNullOrWhiteSpace(featureKey))
        {
            return false;
        }

        return FeatureMinimumTier.TryGetValue(featureKey, out ExperienceMode minimumTier)
            && CurrentMode >= minimumTier;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetEnabledFeatures(ExperienceMode mode)
    {
        return FeatureMinimumTier
            .Where(kvp => mode >= kvp.Value)
            .Select(kvp => kvp.Key)
            .ToArray();
    }
}
