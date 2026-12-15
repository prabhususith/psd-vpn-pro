using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Themes;

/// <summary>
/// Manages the built-in system-default and 120+ programmatic themes, merges external theme indexes,
/// and calculates WCAG 2.1 contrast ratios.
/// </summary>
public sealed class ThemeRegistry : IThemeRegistry
{
    private const string DefaultRelativeIndexPath = "shared/themes/themes.index.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly List<ThemeDefinition> _builtInThemes;
    private IReadOnlyList<ThemeDefinition> _themes;

    /// <summary>Initializes the registry with system-default and 120+ built-in programmatic themes.</summary>
    public ThemeRegistry()
    {
        _builtInThemes = BuildProgrammaticThemes();
        _themes = _builtInThemes.ToArray();
    }

    /// <inheritdoc />
    public IReadOnlyList<ThemeDefinition> Themes => _themes;

    /// <inheritdoc />
    public async Task LoadAsync(string? themesIndexPath = null, CancellationToken ct = default)
    {
        string? resolvedPath = ResolveIndexPath(themesIndexPath);
        if (resolvedPath is null)
        {
            _themes = _builtInThemes.ToArray();
            return;
        }

        string json = await File.ReadAllTextAsync(resolvedPath, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            _themes = _builtInThemes.ToArray();
            return;
        }

        List<ThemeDefinition> external = DeserializeThemes(json);
        if (external.Count == 0)
        {
            _themes = _builtInThemes.ToArray();
            return;
        }

        var merged = new Dictionary<string, ThemeDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (ThemeDefinition theme in _builtInThemes)
        {
            merged[theme.Id] = theme;
        }

        foreach (ThemeDefinition theme in external)
        {
            if (!string.IsNullOrWhiteSpace(theme.Id) &&
                !string.Equals(theme.Id, "system-default", StringComparison.OrdinalIgnoreCase))
            {
                merged[theme.Id] = theme;
            }
        }

        _themes = merged.Values.ToArray();
    }

    /// <inheritdoc />
    public ThemeDefinition GetThemeOrDefault(string themeId)
    {
        if (!string.IsNullOrWhiteSpace(themeId))
        {
            ThemeDefinition? match = _themes.FirstOrDefault(t =>
                string.Equals(t.Id, themeId, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return _builtInThemes[0];
    }

    /// <inheritdoc />
    public double ComputeContrastRatio(string foregroundHex, string backgroundHex)
    {
        double l1 = ComputeRelativeLuminance(foregroundHex);
        double l2 = ComputeRelativeLuminance(backgroundHex);
        double lighter = Math.Max(l1, l2);
        double darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double ComputeRelativeLuminance(string hex)
    {
        (double r, double g, double b) = ParseHexColor(hex);
        return (0.2126 * LinearizeChannel(r)) +
               (0.7152 * LinearizeChannel(g)) +
               (0.0722 * LinearizeChannel(b));
    }

    private static double LinearizeChannel(double channel) =>
        channel <= 0.04045
            ? channel / 12.92
            : Math.Pow((channel + 0.055) / 1.055, 2.4);

    private static (double R, double G, double B) ParseHexColor(string hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hex);

        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 3)
        {
            clean = string.Concat(clean[0], clean[0], clean[1], clean[1], clean[2], clean[2]);
        }
        else if (clean.Length == 8)
        {
            clean = clean[2..];
        }

        if (clean.Length != 6)
        {
            throw new FormatException($"Invalid hex color '{hex}'. Expected #RGB, #RRGGBB, or #AARRGGBB.");
        }

        int r = int.Parse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int g = int.Parse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int b = int.Parse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

        return (r / 255.0, g / 255.0, b / 255.0);
    }

    private static List<ThemeDefinition> DeserializeThemes(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            return root.Deserialize<List<ThemeDefinition>>(JsonOptions) ?? new List<ThemeDefinition>();
        }

        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("themes", out JsonElement themesElement) &&
            themesElement.ValueKind == JsonValueKind.Array)
        {
            return themesElement.Deserialize<List<ThemeDefinition>>(JsonOptions) ?? new List<ThemeDefinition>();
        }

        return new List<ThemeDefinition>();
    }

    private static string? ResolveIndexPath(string? requestedPath)
    {
        if (!string.IsNullOrWhiteSpace(requestedPath) && File.Exists(requestedPath))
        {
            return requestedPath;
        }

        string normalized = (string.IsNullOrWhiteSpace(requestedPath)
                ? DefaultRelativeIndexPath
                : requestedPath)
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        string? current = AppContext.BaseDirectory;
        for (int depth = 0; depth < 7 && !string.IsNullOrEmpty(current); depth++)
        {
            string candidate = Path.Combine(current, normalized);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = System.IO.Directory.GetParent(current)?.FullName;
        }

        return null;
    }

    private static List<ThemeDefinition> BuildProgrammaticThemes()
    {
        var themes = new List<ThemeDefinition>(130)
        {
            new(
                Id: "system-default",
                Name: "System Default",
                Category: "System",
                IsDark: true,
                IsSystemDefault: true,
                BackgroundHex: "#121417",
                SurfaceHex: "#1B1F24",
                SurfaceAltHex: "#242A31",
                AccentHex: "#3B82F6",
                TextPrimaryHex: "#F3F4F6",
                TextSecondaryHex: "#9CA3AF",
                BorderHex: "#30363D",
                SuccessHex: "#22C55E",
                WarningHex: "#F59E0B",
                DangerHex: "#EF4444")
        };

        var bases = new (string Key, string Name, string Category, bool IsDark, string Bg, string Surface, string SurfaceAlt, string TextPrimary, string TextSecondary, string Border)[]
        {
            ("nordic", "Nordic", "Nordic", true, "#2E3440", "#3B4252", "#434C5E", "#ECEFF4", "#D8DEE9", "#4C566A"),
            ("nordic-light", "Nordic Frost", "Nordic", false, "#ECEFF4", "#E5E9F0", "#D8DEE9", "#2E3440", "#4C566A", "#C8D0DF"),
            ("obsidian", "Obsidian", "Obsidian", true, "#0B0D10", "#13161B", "#1C2027", "#F8FAFC", "#94A3B8", "#272C35"),
            ("solarized-dark", "Solarized Dark", "Solarized", true, "#002B36", "#073642", "#0B4654", "#EEE8D5", "#93A1A1", "#1B5260"),
            ("solarized-light", "Solarized Light", "Solarized", false, "#FDF6E3", "#EEE8D5", "#E4DEC9", "#073642", "#586E75", "#D3CBB8"),
            ("gruvbox-dark", "Gruvbox Dark", "Gruvbox", true, "#282828", "#32302F", "#3C3836", "#EBDBB2", "#BDAE93", "#504945"),
            ("gruvbox-light", "Gruvbox Light", "Gruvbox", false, "#FBF1C7", "#F2E5BC", "#EBDBB2", "#3C3836", "#665C54", "#D5C4A1"),
            ("catppuccin-mocha", "Catppuccin Mocha", "Catppuccin", true, "#1E1E2E", "#26263A", "#313244", "#CDD6F4", "#A6ADC8", "#45475A"),
            ("catppuccin-latte", "Catppuccin Latte", "Catppuccin", false, "#EFF1F5", "#E6E9EF", "#DCE0E8", "#4C4F69", "#6C6F85", "#BCC0CC"),
            ("dracula", "Dracula", "Dracula", true, "#282A36", "#313442", "#3B3E50", "#F8F8F2", "#BD93F9", "#44475A"),
            ("tokyo-night", "Tokyo Night", "Tokyo Night", true, "#1A1B26", "#24283B", "#2F3549", "#C0CAF5", "#9AA5CE", "#414868"),
            ("emerald-night", "Emerald Night", "Emerald", true, "#0A1914", "#10241D", "#173329", "#ECFDF5", "#A7F3D0", "#224B3C"),
            ("amber-forge", "Amber Forge", "Amber", true, "#1A140B", "#261D10", "#332716", "#FEF3C7", "#FCD34D", "#4D3B22"),
            ("slate-pro", "Slate Pro", "Slate", true, "#0F172A", "#1E293B", "#334155", "#F8FAFC", "#CBD5E1", "#475569"),
            ("slate-day", "Slate Day", "Slate", false, "#F8FAFC", "#F1F5F9", "#E2E8F0", "#0F172A", "#475569", "#CBD5E1"),
            ("high-contrast-dark", "High Contrast Dark", "High Contrast", true, "#000000", "#0D0D0D", "#1A1A1A", "#FFFFFF", "#E5E5E5", "#FFFFFF"),
            ("high-contrast-light", "High Contrast Light", "High Contrast", false, "#FFFFFF", "#F5F5F5", "#E5E5E5", "#000000", "#1F1F1F", "#000000"),
            ("rose-pine", "Rose Pine", "Rose Pine", true, "#191724", "#1F1D2E", "#26233A", "#E0DEF4", "#908CAA", "#403D52"),
            ("everforest", "Everforest", "Everforest", true, "#2D353B", "#343F44", "#3D484D", "#D3C6AA", "#9DA9A0", "#4F585E"),
            ("kanagawa", "Kanagawa", "Kanagawa", true, "#1F1F28", "#2A2A37", "#363646", "#DCD7BA", "#C8C093", "#54546D"),
            ("monokai-pro", "Monokai Pro", "Monokai", true, "#2D2A2E", "#383539", "#444046", "#FCFCFA", "#C1C0C0", "#5B595C")
        };

        var accents = new (string Key, string Name, string Accent, string Success, string Warning, string Danger)[]
        {
            ("frost", "Frost", "#38BDF8", "#22C55E", "#F59E0B", "#EF4444"),
            ("cobalt", "Cobalt", "#3B82F6", "#10B981", "#F59E0B", "#EF4444"),
            ("emerald", "Emerald", "#10B981", "#22C55E", "#FBBF24", "#F43F5E"),
            ("amber", "Amber", "#F59E0B", "#22C55E", "#FB923C", "#EF4444"),
            ("violet", "Violet", "#8B5CF6", "#34D399", "#FBBF24", "#F87171"),
            ("crimson", "Crimson", "#E11D48", "#22C55E", "#F59E0B", "#EF4444")
        };

        foreach (var b in bases)
        {
            foreach (var a in accents)
            {
                themes.Add(new ThemeDefinition(
                    Id: $"{b.Key}-{a.Key}",
                    Name: $"{b.Name} {a.Name}",
                    Category: b.Category,
                    IsDark: b.IsDark,
                    IsSystemDefault: false,
                    BackgroundHex: b.Bg,
                    SurfaceHex: b.Surface,
                    SurfaceAltHex: b.SurfaceAlt,
                    AccentHex: a.Accent,
                    TextPrimaryHex: b.TextPrimary,
                    TextSecondaryHex: b.TextSecondary,
                    BorderHex: b.Border,
                    SuccessHex: a.Success,
                    WarningHex: a.Warning,
                    DangerHex: a.Danger));
            }
        }

        return themes;
    }
}
