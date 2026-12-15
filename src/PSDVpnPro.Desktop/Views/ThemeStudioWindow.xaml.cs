using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Desktop.Views;

/// <summary>Theme browser for 1,000+ themes with live WCAG 2.1 contrast inspection.</summary>
public partial class ThemeStudioWindow : Window
{
    private readonly App _app;
    private readonly Action<string> _onApplyTheme;
    private readonly IReadOnlyList<ThemeDefinition> _allThemes;

    public ThemeStudioWindow(App app, Action<string> onApplyTheme)
    {
        InitializeComponent();
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _onApplyTheme = onApplyTheme ?? throw new ArgumentNullException(nameof(onApplyTheme));
        _allThemes = _app.ThemeRegistry.Themes;

        ApplyFilter();

        ThemeDefinition current = _app.ThemeRegistry.GetThemeOrDefault(_app.Preferences.ActiveThemeId);
        ThemeListBox.SelectedItem = current;
        if (ThemeListBox.SelectedItem is null && ThemeListBox.Items.Count > 0)
        {
            ThemeListBox.SelectedIndex = 0;
        }
    }

    private void OnFilterChanged(object sender, EventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string query = SearchBox.Text?.Trim() ?? string.Empty;
        int modeIndex = ModeFilterCombo.SelectedIndex;

        IEnumerable<ThemeDefinition> filtered = _allThemes;

        if (modeIndex == 1)
        {
            filtered = filtered.Where(t => t.IsDark);
        }
        else if (modeIndex == 2)
        {
            filtered = filtered.Where(t => !t.IsDark);
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(t =>
                t.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        List<ThemeDefinition> results = filtered.ToList();
        ThemeListBox.ItemsSource = results;
        ThemeCountText.Text = $"Showing {results.Count:N0} of {_allThemes.Count:N0} themes";
    }

    private void OnThemeSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeListBox.SelectedItem is not ThemeDefinition theme)
        {
            return;
        }

        SelectedThemeName.Text = theme.Name;
        SelectedThemeMeta.Text = $"ID: {theme.Id} | Category: {theme.Category} | {(theme.IsDark ? "Dark" : "Light")}";

        PreviewCard.Background = BrushFromHex(theme.BackgroundHex, Colors.Black);
        PreviewCard.BorderBrush = BrushFromHex(theme.BorderHex, Colors.Gray);
        PreviewTitle.Foreground = BrushFromHex(theme.TextPrimaryHex, Colors.White);
        PreviewSubtitle.Foreground = BrushFromHex(theme.TextSecondaryHex, Colors.LightGray);

        SwatchBg.Background = BrushFromHex(theme.BackgroundHex, Colors.Black);
        SwatchSurface.Background = BrushFromHex(theme.SurfaceHex, Colors.DarkSlateGray);
        SwatchAccent.Background = BrushFromHex(theme.AccentHex, Colors.DeepSkyBlue);
        SwatchSuccess.Background = BrushFromHex(theme.SuccessHex, Colors.LimeGreen);
        SwatchWarning.Background = BrushFromHex(theme.WarningHex, Colors.Orange);
        SwatchDanger.Background = BrushFromHex(theme.DangerHex, Colors.Red);

        ContrastBox.Background = BrushFromHex(theme.SurfaceHex, Colors.DarkSlateGray);
        ContrastBox.BorderBrush = BrushFromHex(theme.BorderHex, Colors.Gray);

        double textRatio = _app.ThemeRegistry.ComputeContrastRatio(theme.TextPrimaryHex, theme.BackgroundHex);
        double accentRatio = _app.ThemeRegistry.ComputeContrastRatio(theme.AccentHex, theme.BackgroundHex);

        string textGrade = textRatio >= 7.0 ? "WCAG AAA" : textRatio >= 4.5 ? "WCAG AA" : "Below AA";
        string accentGrade = accentRatio >= 4.5 ? "WCAG AA" : accentRatio >= 3.0 ? "AA Large" : "Low Contrast";

        TextContrastLabel.Foreground = BrushFromHex(theme.TextPrimaryHex, Colors.White);
        TextContrastLabel.Text = $"Primary Text vs Background: {textRatio:0.00}:1 ({textGrade})";
        AccentContrastLabel.Foreground = BrushFromHex(theme.TextSecondaryHex, Colors.LightGray);
        AccentContrastLabel.Text = $"Accent vs Background: {accentRatio:0.00}:1 ({accentGrade})";
    }

    private void OnApplyClick(object sender, RoutedEventArgs e)
    {
        if (ThemeListBox.SelectedItem is ThemeDefinition theme)
        {
            _onApplyTheme(theme.Id);
            Close();
        }
    }

    private static SolidColorBrush BrushFromHex(string hex, Color fallback)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                return b;
            }
        }
        catch
        {
            // Fallback below.
        }

        var fb = new SolidColorBrush(fallback);
        fb.Freeze();
        return fb;
    }
}
