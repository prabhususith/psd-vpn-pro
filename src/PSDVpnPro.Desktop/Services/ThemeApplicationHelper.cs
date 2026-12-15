using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Desktop.Services;

/// <summary>
/// Applies a <see cref="ThemeDefinition"/> to WPF Application SolidColorBrush resources
/// for live dynamic theming across all open windows.
/// </summary>
public static class ThemeApplicationHelper
{
    public static void ApplyTheme(ThemeDefinition theme, ResourceDictionary? targetResources = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ResourceDictionary resources = targetResources ?? Application.Current.Resources;

        ThemeDefinition effective = theme.IsSystemDefault
            ? ResolveWindowsSystemTheme(theme)
            : theme;

        SetBrush(resources, "BgBrush", effective.BackgroundHex, "#0F172A");
        SetBrush(resources, "SurfaceBrush", effective.SurfaceHex, "#1E293B");
        SetBrush(resources, "SurfaceAltBrush", effective.SurfaceAltHex, "#273549");
        SetBrush(resources, "AccentBrush", effective.AccentHex, "#38BDF8");
        SetBrush(resources, "TextPrimaryBrush", effective.TextPrimaryHex, "#F8FAFC");
        SetBrush(resources, "TextSecondaryBrush", effective.TextSecondaryHex, "#94A3B8");
        SetBrush(resources, "BorderBrush", effective.BorderHex, "#334155");
        SetBrush(resources, "SuccessBrush", effective.SuccessHex, "#22C55E");
        SetBrush(resources, "WarningBrush", effective.WarningHex, "#F59E0B");
        SetBrush(resources, "DangerBrush", effective.DangerHex, "#EF4444");
    }

    private static ThemeDefinition ResolveWindowsSystemTheme(ThemeDefinition fallback)
    {
        bool isLight = false;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? value = key?.GetValue("AppsUseLightTheme");
            if (value is int intVal)
            {
                isLight = intVal == 1;
            }
        }
        catch
        {
            // Fall back to default dark/light values if registry read is unavailable.
        }

        string accentHex = fallback.AccentHex;
        try
        {
            Color glass = SystemParameters.WindowGlassColor;
            accentHex = $"#{glass.R:X2}{glass.G:X2}{glass.B:X2}";
        }
        catch
        {
            // Keep fallback accent hex.
        }

        if (isLight)
        {
            return fallback with
            {
                IsDark = false,
                BackgroundHex = "#F8FAFC",
                SurfaceHex = "#FFFFFF",
                SurfaceAltHex = "#F1F5F9",
                AccentHex = accentHex,
                TextPrimaryHex = "#0F172A",
                TextSecondaryHex = "#475569",
                BorderHex = "#CBD5E1",
                SuccessHex = "#16A34A",
                WarningHex = "#D97706",
                DangerHex = "#DC2626"
            };
        }

        return fallback with
        {
            IsDark = true,
            BackgroundHex = "#0B1120",
            SurfaceHex = "#131C31",
            SurfaceAltHex = "#1E293B",
            AccentHex = accentHex,
            TextPrimaryHex = "#F8FAFC",
            TextSecondaryHex = "#94A3B8",
            BorderHex = "#334155",
            SuccessHex = "#22C55E",
            WarningHex = "#F59E0B",
            DangerHex = "#EF4444"
        };
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex, string fallbackHex)
    {
        Color color = ParseColorOrDefault(hex, fallbackHex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[key] = brush;
    }

    private static Color ParseColorOrDefault(string hex, string fallbackHex)
    {
        if (TryParseHexColor(hex, out Color parsed))
        {
            return parsed;
        }

        if (TryParseHexColor(fallbackHex, out Color fallback))
        {
            return fallback;
        }

        return Colors.Transparent;
    }

    private static bool TryParseHexColor(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        try
        {
            object converted = ColorConverter.ConvertFromString(hex.Trim());
            if (converted is Color c)
            {
                color = c;
                return true;
            }
        }
        catch
        {
            // Ignore malformed color strings.
        }

        return false;
    }
}
