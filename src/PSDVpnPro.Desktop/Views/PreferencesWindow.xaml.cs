using System;
using System.Windows;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Desktop.Views;

/// <summary>Modal preferences dialog editing <see cref="VpnPreferences"/>.</summary>
public partial class PreferencesWindow : Window
{
    private readonly App _app;

    public PreferencesWindow(App app)
    {
        InitializeComponent();
        _app = app ?? throw new ArgumentNullException(nameof(app));

        ExperienceModeCombo.ItemsSource = Enum.GetValues<ExperienceMode>();
        ProtocolCombo.ItemsSource = Enum.GetValues<VpnProtocol>();
        DnsModeCombo.ItemsSource = Enum.GetValues<DnsPrivacyMode>();

        VpnPreferences p = _app.Preferences;
        ExperienceModeCombo.SelectedItem = p.ExperienceMode;
        ProtocolCombo.SelectedItem = p.PreferredProtocol;
        AutoConnectStartupCheck.IsChecked = p.AutoConnectOnStartup;
        AutoConnectUntrustedCheck.IsChecked = p.AutoConnectOnUntrustedWifi;
        EphemeralRamOnlyCheck.IsChecked = p.EphemeralRamOnlyMode;
        KillSwitchCheck.IsChecked = p.KillSwitchEnabled;
        PermanentKillSwitchCheck.IsChecked = p.PermanentKillSwitch;
        BlockIpv6Check.IsChecked = p.BlockIpv6Leaks;
        WebRtcGuardCheck.IsChecked = p.WebRtcGuardEnabled;
        DnsModeCombo.SelectedItem = p.DnsMode;
        PrimaryDnsBox.Text = p.PrimaryDns;
        SecondaryDnsBox.Text = p.SecondaryDns;
        MtuBox.Text = p.WireGuardMtu.ToString();
        AllowLanCheck.IsChecked = p.AllowLanBypass;
        EnableSocks5Check.IsChecked = p.EnableLocalSocks5Proxy;
        Socks5PortBox.Text = p.LocalSocks5Port.ToString();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        VpnPreferences p = _app.Preferences;

        if (ExperienceModeCombo.SelectedItem is ExperienceMode mode)
        {
            p.ExperienceMode = mode;
            _app.ExperienceModeService.CurrentMode = mode;
        }

        if (ProtocolCombo.SelectedItem is VpnProtocol proto)
        {
            p.PreferredProtocol = proto;
        }

        p.AutoConnectOnStartup = AutoConnectStartupCheck.IsChecked == true;
        p.AutoConnectOnUntrustedWifi = AutoConnectUntrustedCheck.IsChecked == true;
        p.EphemeralRamOnlyMode = EphemeralRamOnlyCheck.IsChecked == true;
        p.KillSwitchEnabled = KillSwitchCheck.IsChecked == true;
        p.PermanentKillSwitch = PermanentKillSwitchCheck.IsChecked == true;
        p.BlockIpv6Leaks = BlockIpv6Check.IsChecked == true;
        p.WebRtcGuardEnabled = WebRtcGuardCheck.IsChecked == true;

        if (DnsModeCombo.SelectedItem is DnsPrivacyMode dnsMode)
        {
            p.DnsMode = dnsMode;
        }

        p.PrimaryDns = PrimaryDnsBox.Text.Trim();
        p.SecondaryDns = SecondaryDnsBox.Text.Trim();

        if (int.TryParse(MtuBox.Text, out int mtu) && mtu is >= 1280 and <= 1500)
        {
            p.WireGuardMtu = mtu;
        }

        p.AllowLanBypass = AllowLanCheck.IsChecked == true;
        p.EnableLocalSocks5Proxy = EnableSocks5Check.IsChecked == true;

        if (int.TryParse(Socks5PortBox.Text, out int port) && port is >= 1024 and <= 65535)
        {
            p.LocalSocks5Port = port;
        }

        _app.PreferencesStore.Save(p);
        DialogResult = true;
        Close();
    }
}
