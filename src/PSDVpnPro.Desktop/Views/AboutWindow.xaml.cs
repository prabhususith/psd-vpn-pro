using System;
using System.Windows;
using PSDVpnPro.Core.Interfaces;

namespace PSDVpnPro.Desktop.Views;

/// <summary>About dialog displaying version, author, license, and Portable Mode status.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow(IPortablePathResolver pathResolver)
    {
        InitializeComponent();
        ArgumentNullException.ThrowIfNull(pathResolver);

        PortableStatusText.Text = pathResolver.IsPortableMode
            ? "Portable Mode: ENABLED (doLocalConf.xml / --portable)"
            : "Portable Mode: DISABLED (Standard AppData Mode)";

        ConfigPathText.Text = $"Config Directory: {pathResolver.ConfigDirectory}";
    }
}
