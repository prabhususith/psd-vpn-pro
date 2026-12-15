using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Desktop.Views;

/// <summary>Profile importer, validator, and Curve25519/PQ-PSK keypair generator.</summary>
public partial class ProfileEditorWindow : Window
{
    private readonly App _app;
    private readonly Func<VpnProfile, Task> _onConnectProfile;
    private VpnProfile? _parsedProfile;

    public ProfileEditorWindow(App app, Func<VpnProfile, Task> onConnectProfile)
    {
        InitializeComponent();
        _app = app ?? throw new ArgumentNullException(nameof(app));
        _onConnectProfile = onConnectProfile ?? throw new ArgumentNullException(nameof(onConnectProfile));
    }

    private void OnGenerateKeysClick(object sender, RoutedEventArgs e)
    {
        (string privateKey, string publicKey) = _app.WireGuardManager.GenerateKeyPair();
        string pqPsk = _app.WireGuardManager.GeneratePostQuantumPresharedKey();

        PrivateKeyBox.Text = privateKey;
        PublicKeyBox.Text = publicKey;
        PqPskBox.Text = pqPsk;
    }

    private void OnValidateClick(object sender, RoutedEventArgs e)
    {
        string raw = ConfigTextBox.Text?.Trim() ?? string.Empty;
        string name = string.IsNullOrWhiteSpace(ProfileNameBox.Text)
            ? "Custom Profile"
            : ProfileNameBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(raw) || !_app.ProfileImporter.CanParse(raw))
        {
            _parsedProfile = null;
            ConnectButton.IsEnabled = false;
            SetValidationMessage("Unsupported or empty profile format. Expected WireGuard .conf, OpenVPN .ovpn, ss://, vless://, or Sing-box/Xray JSON.", isError: true);
            return;
        }

        try
        {
            VpnProfile profile = raw.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) ||
                                 raw.StartsWith("vless://", StringComparison.OrdinalIgnoreCase)
                ? _app.ProfileImporter.ImportFromUri(raw)
                : _app.ProfileImporter.ImportFromText(raw, name);

            if (profile.Protocol is VpnProtocol.WireGuard or VpnProtocol.AmneziaWG &&
                !_app.WireGuardManager.ValidateConfig(raw, out IReadOnlyList<string> wgErrors))
            {
                _parsedProfile = null;
                ConnectButton.IsEnabled = false;
                SetValidationMessage($"WireGuard validation failed: {string.Join("; ", wgErrors)}", isError: true);
                return;
            }

            if (profile.Protocol is VpnProtocol.OpenVpnUdp or VpnProtocol.OpenVpnTcp &&
                !_app.OpenVpnManager.ValidateOvpn(raw, out IReadOnlyList<string> ovpnErrors))
            {
                _parsedProfile = null;
                ConnectButton.IsEnabled = false;
                SetValidationMessage($"OpenVPN validation failed: {string.Join("; ", ovpnErrors)}", isError: true);
                return;
            }

            _parsedProfile = profile;
            ConnectButton.IsEnabled = true;
            SetValidationMessage(
                $"Valid {profile.Protocol} profile '{profile.Name}' -> {profile.EndpointHost}:{profile.EndpointPort} (MTU {profile.Mtu}).",
                isError: false);
        }
        catch (Exception ex)
        {
            _parsedProfile = null;
            ConnectButton.IsEnabled = false;
            SetValidationMessage($"Parse error: {ex.Message}", isError: true);
        }
    }

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        if (_parsedProfile is null)
        {
            return;
        }

        await _onConnectProfile(_parsedProfile);
        Close();
    }

    private void SetValidationMessage(string message, bool isError)
    {
        ValidationResultText.Text = message;
        ValidationResultText.SetResourceReference(
            System.Windows.Controls.TextBlock.ForegroundProperty,
            isError ? "DangerBrush" : "SuccessBrush");
    }
}
