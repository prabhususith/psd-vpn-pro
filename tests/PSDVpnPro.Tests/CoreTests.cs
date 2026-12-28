using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using PSDVpnPro.Core.Config;
using PSDVpnPro.Core.Directory;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;
using PSDVpnPro.Core.Protocols;
using PSDVpnPro.Core.Routing;
using PSDVpnPro.Core.Security;
using PSDVpnPro.Core.Themes;
using Xunit;

namespace PSDVpnPro.Tests;

public sealed class CoreTests
{
    private static string FindRepoRoot()
    {
        string? current = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(current); i++)
        {
            if (Directory.Exists(Path.Combine(current, "shared", "servers")) &&
                Directory.Exists(Path.Combine(current, "shared", "themes")) &&
                Directory.Exists(Path.Combine(current, "shared", "blocklists")))
            {
                return current;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing shared assets.");
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "PSDVpnProTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup for temp test directories.
        }
    }

    private static ServerLocation CreateSampleServer(
        string id = "ch-zurich-001",
        string countryCode = "CH",
        string countryName = "Switzerland",
        string city = "Zurich",
        int latencyMs = 24,
        int loadPercent = 18,
        string endpointHost = "198.51.100.10",
        int defaultPort = 51820)
    {
        return new ServerLocation(
            Id: id,
            CountryCode: countryCode,
            CountryName: countryName,
            Region: "Europe",
            StateOrProvince: "ZH",
            City: city,
            Latitude: 47.3769,
            Longitude: 8.5417,
            LatencyMs: latencyMs,
            LoadPercent: loadPercent,
            SupportedProtocols: new[]
            {
                VpnProtocol.WireGuard,
                VpnProtocol.AmneziaWG,
                VpnProtocol.OpenVpnUdp,
                VpnProtocol.OpenVpnTcp,
                VpnProtocol.SingBox,
                VpnProtocol.XrayVlessReality,
                VpnProtocol.Shadowsocks
            },
            SupportsMultiHop: true,
            SupportsTorOverVpn: true,
            SupportsP2P: true,
            SupportsStreaming: true,
            EndpointHost: endpointHost,
            DefaultPort: defaultPort);
    }

    // 1. PortablePathResolver
    [Fact]
    public void PortablePathResolver_PortableFlag_EnablesPortableModeAndCreatesDirs()
    {
        string tempDir = CreateTempDir();
        try
        {
            IPortablePathResolver resolver = new PortablePathResolver(new[] { "--portable" }, tempDir);
            Assert.True(resolver.IsPortableMode);
            Assert.Equal(Path.Combine(Path.GetFullPath(tempDir), "config"), resolver.ConfigDirectory);
            Assert.True(Directory.Exists(resolver.ConfigDirectory));
            Assert.True(Directory.Exists(resolver.ProfilesDirectory));
            Assert.True(Directory.Exists(resolver.LogsDirectory));
            Assert.True(Directory.Exists(resolver.BlocklistsDirectory));
            Assert.True(Directory.Exists(resolver.ThemesDirectory));
            Assert.Equal(Path.Combine(resolver.ConfigDirectory, "preferences.json"), resolver.PreferencesFilePath);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void PortablePathResolver_DoLocalConfMarker_EnablesPortableModeAndEnsureDirs()
    {
        string tempDir = CreateTempDir();
        try
        {
            PortablePathResolver.WritePortableMarker(tempDir);
            Assert.True(File.Exists(Path.Combine(tempDir, "doLocalConf.xml")));

            var resolver = new PortablePathResolver(args: null, baseDirectory: tempDir);
            Assert.True(resolver.IsPortableMode);
            resolver.EnsureDirectoriesExist();
            Assert.True(Directory.Exists(resolver.ProfilesDirectory));
            Assert.True(Directory.Exists(resolver.LogsDirectory));
            Assert.True(Directory.Exists(resolver.BlocklistsDirectory));
            Assert.True(Directory.Exists(resolver.ThemesDirectory));
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public void PortablePathResolver_StandardFallback_UsesAppData()
    {
        string tempDir = CreateTempDir();
        try
        {
            var resolver = new PortablePathResolver(Array.Empty<string>(), tempDir);
            Assert.False(resolver.IsPortableMode);
            string expectedAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PSD Technologies",
                "PSDVpnPro");
            Assert.Equal(expectedAppData, resolver.ConfigDirectory);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    // 2. PreferencesStore
    [Fact]
    public async Task PreferencesStore_SaveAndLoad_RoundTripsToDisk()
    {
        string tempDir = CreateTempDir();
        try
        {
            var resolver = new PortablePathResolver(new[] { "--portable" }, tempDir);
            var store = new PreferencesStore(resolver);

            var prefs = new VpnPreferences
            {
                ExperienceMode = ExperienceMode.Advanced,
                ActiveThemeId = "theme-0001",
                PreferredProtocol = VpnProtocol.AmneziaWG,
                KillSwitchEnabled = true,
                PermanentKillSwitch = true,
                EphemeralRamOnlyMode = false,
                DnsMode = DnsPrivacyMode.DnsOverTls,
                PrimaryDns = "9.9.9.9",
                WireGuardMtu = 1380
            };

            store.Save(prefs);
            Assert.True(File.Exists(resolver.PreferencesFilePath));

            var reloadedStore = new PreferencesStore(resolver);
            VpnPreferences loaded = await reloadedStore.LoadAsync();
            Assert.Equal(ExperienceMode.Advanced, loaded.ExperienceMode);
            Assert.Equal("theme-0001", loaded.ActiveThemeId);
            Assert.Equal(VpnProtocol.AmneziaWG, loaded.PreferredProtocol);
            Assert.True(loaded.PermanentKillSwitch);
            Assert.Equal(DnsPrivacyMode.DnsOverTls, loaded.DnsMode);
            Assert.Equal("9.9.9.9", loaded.PrimaryDns);
            Assert.Equal(1380, loaded.WireGuardMtu);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    [Fact]
    public async Task PreferencesStore_EphemeralRamOnlyMode_DoesNotWriteToDisk()
    {
        string tempDir = CreateTempDir();
        try
        {
            var resolver = new PortablePathResolver(new[] { "--portable" }, tempDir);
            var store = new PreferencesStore(resolver);
            var ramPrefs = new VpnPreferences
            {
                EphemeralRamOnlyMode = true,
                PrimaryDns = "1.1.1.1",
                ExperienceMode = ExperienceMode.Basic
            };

            await store.SaveAsync(ramPrefs);
            Assert.False(File.Exists(resolver.PreferencesFilePath));

            VpnPreferences ramLoaded = store.Load();
            Assert.True(ramLoaded.EphemeralRamOnlyMode);
            Assert.Equal("1.1.1.1", ramLoaded.PrimaryDns);
            Assert.Equal(ExperienceMode.Basic, ramLoaded.ExperienceMode);
        }
        finally
        {
            TryDeleteDir(tempDir);
        }
    }

    // 3. ExperienceModeService
    [Theory]
    [InlineData(ExperienceMode.Basic, "quick_connect", true)]
    [InlineData(ExperienceMode.Basic, "dns_blocker", false)]
    [InlineData(ExperienceMode.Basic, "obfuscation", false)]
    [InlineData(ExperienceMode.Moderate, "dns_blocker", true)]
    [InlineData(ExperienceMode.Moderate, "split_tunnel", true)]
    [InlineData(ExperienceMode.Moderate, "multi_hop", false)]
    [InlineData(ExperienceMode.Recommended, "state_city_explorer", true)]
    [InlineData(ExperienceMode.Recommended, "multi_hop", true)]
    [InlineData(ExperienceMode.Recommended, "obfuscation", false)]
    [InlineData(ExperienceMode.Advanced, "obfuscation", true)]
    [InlineData(ExperienceMode.Advanced, "post_quantum_psk", true)]
    [InlineData(ExperienceMode.Advanced, "nonexistent_feature", false)]
    public void ExperienceModeService_FeatureVisibility_MatchesTierMatrix(
        ExperienceMode mode,
        string featureKey,
        bool expectedVisible)
    {
        IExperienceModeService service = new ExperienceModeService
        {
            CurrentMode = mode
        };

        Assert.Equal(expectedVisible, service.IsFeatureVisible(featureKey));
    }

    [Fact]
    public void ExperienceModeService_GetEnabledFeatures_ScalesMonotonicallyAcrossTiers()
    {
        IExperienceModeService service = new ExperienceModeService();
        int basicCount = service.GetEnabledFeatures(ExperienceMode.Basic).Count;
        int moderateCount = service.GetEnabledFeatures(ExperienceMode.Moderate).Count;
        int recommendedCount = service.GetEnabledFeatures(ExperienceMode.Recommended).Count;
        int advancedCount = service.GetEnabledFeatures(ExperienceMode.Advanced).Count;

        Assert.Equal(3, basicCount);
        Assert.True(moderateCount > basicCount);
        Assert.True(recommendedCount > moderateCount);
        Assert.True(advancedCount > recommendedCount);
        Assert.Equal(18, advancedCount);
    }

    // 4. ServerDirectoryService
    [Fact]
    public async Task ServerDirectoryService_LoadsIndex_Has100PlusCountriesAnd300PlusLocations()
    {
        string repoRoot = FindRepoRoot();
        string indexPath = Path.Combine(repoRoot, "shared", "servers", "locations.index.json");

        IServerDirectoryService directory = new ServerDirectoryService();
        await directory.LoadAsync(indexPath);

        Assert.True(directory.AllServers.Count >= 300, $"Expected >= 300 locations, found {directory.AllServers.Count}");
        IReadOnlyList<string> countries = directory.GetDistinctCountries();
        Assert.True(countries.Count >= 100, $"Expected >= 100 countries, found {countries.Count}");
    }

    [Fact]
    public async Task ServerDirectoryService_SearchAndGetFastestServer_FilterAccurately()
    {
        string repoRoot = FindRepoRoot();
        string indexPath = Path.Combine(repoRoot, "shared", "servers", "locations.index.json");

        IServerDirectoryService directory = new ServerDirectoryService();
        await directory.LoadAsync(indexPath);

        IReadOnlyList<ServerLocation> usResults = directory.Search(query: "United States", protocol: VpnProtocol.WireGuard);
        Assert.NotEmpty(usResults);
        Assert.All(usResults, s => Assert.Contains(VpnProtocol.WireGuard, s.SupportedProtocols));

        IReadOnlyList<ServerLocation> multiHopStreaming = directory.Search(multiHopOnly: true, streamingOnly: true);
        Assert.NotEmpty(multiHopStreaming);
        Assert.All(multiHopStreaming, s =>
        {
            Assert.True(s.SupportsMultiHop);
            Assert.True(s.SupportsStreaming);
        });

        ServerLocation? fastest = directory.GetFastestServer(VpnProtocol.WireGuard);
        Assert.NotNull(fastest);
        Assert.Contains(VpnProtocol.WireGuard, fastest!.SupportedProtocols);
    }

    // 5. ThemeRegistry
    [Fact]
    public async Task ThemeRegistry_LoadsIndex_HasSystemDefaultAndOver1000Themes()
    {
        string repoRoot = FindRepoRoot();
        string themesPath = Path.Combine(repoRoot, "shared", "themes", "themes.index.json");

        IThemeRegistry registry = new ThemeRegistry();
        await registry.LoadAsync(themesPath);

        Assert.True(registry.Themes.Count >= 1000, $"Expected >= 1000 themes, found {registry.Themes.Count}");

        ThemeDefinition systemDefault = registry.GetThemeOrDefault("system-default");
        Assert.Equal("system-default", systemDefault.Id);
        Assert.True(systemDefault.IsSystemDefault);

        ThemeDefinition fallback = registry.GetThemeOrDefault("does-not-exist");
        Assert.Equal("system-default", fallback.Id);
    }

    [Theory]
    [InlineData("#FFFFFF", "#000000", 21.0)]
    [InlineData("#336699", "#336699", 1.0)]
    [InlineData("#F8FAFC", "#0F172A", 17.0)]
    public void ThemeRegistry_ComputeContrastRatio_CalculatesWcagLuminance(string fg, string bg, double minExpected)
    {
        IThemeRegistry registry = new ThemeRegistry();
        double ratio = registry.ComputeContrastRatio(fg, bg);
        Assert.True(ratio >= minExpected - 0.5, $"Expected contrast >= {minExpected}, got {ratio}");
    }

    // 6. WireGuardManager
    [Fact]
    public void WireGuardManager_GenerateKeyPairAndPqPsk_ProduceValidClamped32ByteKeys()
    {
        IWireGuardManager wg = new WireGuardManager();

        (string privKey, string pubKey) = wg.GenerateKeyPair();
        byte[] privBytes = Convert.FromBase64String(privKey);
        byte[] pubBytes = Convert.FromBase64String(pubKey);
        Assert.Equal(32, privBytes.Length);
        Assert.Equal(32, pubBytes.Length);
        Assert.Equal(0, privBytes[0] & 7);
        Assert.Equal(64, privBytes[31] & 192);
        Assert.NotEqual(privKey, pubKey);

        string pqPsk = wg.GeneratePostQuantumPresharedKey();
        Assert.Equal(32, Convert.FromBase64String(pqPsk).Length);
    }

    [Fact]
    public void WireGuardManager_ParseSerializeValidate_HandlesAmneziaWgExtensions()
    {
        IWireGuardManager wg = new WireGuardManager();
        (string privKey, string pubKey) = wg.GenerateKeyPair();
        string pqPsk = wg.GeneratePostQuantumPresharedKey();

        string amneziaConf = $"""
            [Interface]
            PrivateKey = {privKey}
            Address = 10.66.66.2/32
            DNS = 1.1.1.2, 9.9.9.9
            MTU = 1380
            Jc = 6
            Jmin = 48
            Jmax = 256
            S1 = 64
            S2 = 96
            H1 = 1001
            H2 = 2002
            H3 = 3003
            H4 = 4004

            [Peer]
            PublicKey = {pubKey}
            PresharedKey = {pqPsk}
            Endpoint = 198.51.100.10:51820
            AllowedIPs = 0.0.0.0/0, ::/0
            PersistentKeepalive = 25
            """;

        Assert.True(wg.ValidateConfig(amneziaConf, out IReadOnlyList<string> errors));
        Assert.Empty(errors);

        VpnProfile parsed = wg.ParseConfig(amneziaConf, "AmneziaTest");
        Assert.Equal(VpnProtocol.AmneziaWG, parsed.Protocol);
        Assert.Equal("198.51.100.10", parsed.EndpointHost);
        Assert.Equal(51820, parsed.EndpointPort);
        Assert.Equal(1380, parsed.Mtu);
        Assert.Equal("6", parsed.Metadata["Jc"]);
        Assert.Equal("4004", parsed.Metadata["H4"]);
        Assert.Equal(2, parsed.DnsServers.Count);

        string serialized = wg.SerializeConfig(parsed);
        Assert.Contains("Jc = 6", serialized);
        Assert.Contains("H4 = 4004", serialized);
        Assert.True(wg.ValidateConfig(serialized, out IReadOnlyList<string> roundTripErrors));
        Assert.Empty(roundTripErrors);

        Assert.False(wg.ValidateConfig("[Interface]\nAddress = 10.0.0.2/32", out IReadOnlyList<string> invalidErrors));
        Assert.NotEmpty(invalidErrors);
    }

    // 7. OpenVpnManager
    [Fact]
    public void OpenVpnManager_ParseSerializeValidate_HandlesTcpAndInlineBlocks()
    {
        IOpenVpnManager ovpn = new OpenVpnManager();

        const string sampleOvpn = """
            client
            dev tun
            proto tcp
            remote vpn.example.com 443
            resolv-retry infinite
            nobind
            persist-key
            persist-tun
            cipher AES-256-GCM
            auth SHA256
            tun-mtu 1400
            dhcp-option DNS 1.1.1.2
            <ca>
            -----BEGIN CERTIFICATE-----
            MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8A
            -----END CERTIFICATE-----
            </ca>
            """;

        Assert.True(ovpn.ValidateOvpn(sampleOvpn, out IReadOnlyList<string> errors));
        Assert.Empty(errors);

        VpnProfile profile = ovpn.ParseOvpn(sampleOvpn, "OpenVpnTcpTest");
        Assert.Equal(VpnProtocol.OpenVpnTcp, profile.Protocol);
        Assert.Equal("vpn.example.com", profile.EndpointHost);
        Assert.Equal(443, profile.EndpointPort);
        Assert.Equal(1400, profile.Mtu);
        Assert.Contains("1.1.1.2", profile.DnsServers);

        string serialized = ovpn.SerializeOvpn(profile);
        Assert.Contains("remote vpn.example.com 443", serialized);
        Assert.Contains("proto tcp", serialized);
        Assert.True(ovpn.ValidateOvpn(serialized, out IReadOnlyList<string> rtErrors));
        Assert.Empty(rtErrors);

        const string invalidOvpn = "client\ndev tun\n<ca>\nunclosed";
        Assert.False(ovpn.ValidateOvpn(invalidOvpn, out IReadOnlyList<string> badErrors));
        Assert.NotEmpty(badErrors);
    }

    // 8. ObfuscationEngine
    [Fact]
    public void ObfuscationEngine_GeneratesAmneziaWgParameters()
    {
        IObfuscationEngine engine = new ObfuscationEngine();
        ObfuscationProfile profile = engine.BuildProfile(VpnProtocol.AmneziaWG, strictDpiBypass: true);
        string amneziaParams = engine.GenerateAmneziaWgParameters(profile);

        Assert.Contains("Jc = 8", amneziaParams);
        Assert.Contains("Jmin = 64", amneziaParams);
        Assert.Contains("Jmax = 512", amneziaParams);
        Assert.Contains("H1 = ", amneziaParams);
        Assert.Contains("H4 = ", amneziaParams);
    }

    [Fact]
    public void ObfuscationEngine_GeneratesSingBoxAndXrayRealityJson()
    {
        IObfuscationEngine engine = new ObfuscationEngine();
        ObfuscationProfile realityProfile = engine.BuildProfile(VpnProtocol.XrayVlessReality, strictDpiBypass: true);

        var vlessProfile = new VpnProfile(
            Id: "vless-1",
            Name: "RealityNode",
            Protocol: VpnProtocol.XrayVlessReality,
            EndpointHost: "203.0.113.50",
            EndpointPort: 443,
            PublicKey: "test-reality-pbk",
            PrivateKey: null,
            PresharedKey: null,
            AllowedIps: new[] { "0.0.0.0/0" },
            DnsServers: new[] { "1.1.1.2" },
            Mtu: 1420,
            RawConfig: string.Empty,
            Metadata: new Dictionary<string, string>
            {
                ["uuid"] = "11111111-2222-3333-4444-555555555555",
                ["sid"] = "a1b2c3d4",
                ["fp"] = "chrome"
            });

        string singBoxJson = engine.GenerateSingBoxOutboundJson(vlessProfile, realityProfile);
        using (JsonDocument sbDoc = JsonDocument.Parse(singBoxJson))
        {
            Assert.Equal("vless", sbDoc.RootElement.GetProperty("type").GetString());
            Assert.Equal("203.0.113.50", sbDoc.RootElement.GetProperty("server").GetString());
            Assert.Equal(443, sbDoc.RootElement.GetProperty("server_port").GetInt32());
            Assert.True(sbDoc.RootElement.TryGetProperty("tls", out _));
        }

        string xrayJson = engine.GenerateXrayVlessRealityJson(vlessProfile, "www.cloudflare.com");
        using (JsonDocument xrDoc = JsonDocument.Parse(xrayJson))
        {
            Assert.Equal("vless", xrDoc.RootElement.GetProperty("protocol").GetString());
            JsonElement realitySettings = xrDoc.RootElement
                .GetProperty("streamSettings")
                .GetProperty("realitySettings");
            Assert.Equal("www.cloudflare.com", realitySettings.GetProperty("serverName").GetString());
            Assert.Equal("test-reality-pbk", realitySettings.GetProperty("publicKey").GetString());
        }
    }

    // 9. ProfileImporter
    [Fact]
    public void ProfileImporter_ImportsWireGuardConf()
    {
        IWireGuardManager wg = new WireGuardManager();
        (string priv, string pub) = wg.GenerateKeyPair();
        IProfileImporter importer = new ProfileImporter(wg, new OpenVpnManager());

        string wgConf = $"""
            [Interface]
            PrivateKey = {priv}
            Address = 10.0.0.2/32

            [Peer]
            PublicKey = {pub}
            Endpoint = 198.51.100.2:51820
            AllowedIPs = 0.0.0.0/0
            """;

        Assert.True(importer.CanParse(wgConf));
        VpnProfile wgProfile = importer.ImportFromText(wgConf, "WG Import");
        Assert.Equal(VpnProtocol.WireGuard, wgProfile.Protocol);
        Assert.Equal("198.51.100.2", wgProfile.EndpointHost);
        Assert.Equal(51820, wgProfile.EndpointPort);
    }

    [Fact]
    public void ProfileImporter_ImportsOpenVpnOvpn()
    {
        IProfileImporter importer = new ProfileImporter();
        const string ovpnText = "client\ndev tun\nproto udp\nremote 198.51.100.3 1194\n";

        Assert.True(importer.CanParse(ovpnText));
        VpnProfile ovpnProfile = importer.ImportFromText(ovpnText, "OVPN Import");
        Assert.Equal(VpnProtocol.OpenVpnUdp, ovpnProfile.Protocol);
        Assert.Equal("198.51.100.3", ovpnProfile.EndpointHost);
        Assert.Equal(1194, ovpnProfile.EndpointPort);
    }

    [Fact]
    public void ProfileImporter_ImportsShadowsocksUri()
    {
        IProfileImporter importer = new ProfileImporter();
        string ssCreds = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:secretpass"));
        string ssUri = $"ss://{ssCreds}@198.51.100.4:8388#SS-Node";

        Assert.True(importer.CanParse(ssUri));
        VpnProfile ssProfile = importer.ImportFromUri(ssUri);
        Assert.Equal(VpnProtocol.Shadowsocks, ssProfile.Protocol);
        Assert.Equal("198.51.100.4", ssProfile.EndpointHost);
        Assert.Equal(8388, ssProfile.EndpointPort);
    }

    [Fact]
    public void ProfileImporter_ImportsVlessUriAndSingBoxJson()
    {
        IProfileImporter importer = new ProfileImporter();

        const string vlessUri = "vless://11111111-2222-3333-4444-555555555555@198.51.100.5:443?security=reality&sni=www.microsoft.com&pbk=pub123#VLESS-Node";
        Assert.True(importer.CanParse(vlessUri));
        VpnProfile vlessProfile = importer.ImportFromUri(vlessUri);
        Assert.Equal(VpnProtocol.XrayVlessReality, vlessProfile.Protocol);
        Assert.Equal("198.51.100.5", vlessProfile.EndpointHost);
        Assert.Equal(443, vlessProfile.EndpointPort);

        const string singBoxJson = """
            {
              "outbounds": [
                {
                  "type": "vless",
                  "tag": "SB-Out",
                  "server": "198.51.100.6",
                  "server_port": 8443,
                  "uuid": "11111111-2222-3333-4444-555555555555"
                }
              ]
            }
            """;
        Assert.True(importer.CanParse(singBoxJson));
        VpnProfile sbProfile = importer.ImportFromText(singBoxJson);
        Assert.Equal("SB-Out", sbProfile.Name);
        Assert.Equal("198.51.100.6", sbProfile.EndpointHost);
        Assert.Equal(8443, sbProfile.EndpointPort);
    }

    // 10. KillSwitchService
    [Fact]
    public void KillSwitchService_BuildFirewallRules_IncludesLoopbackLanEndpointAndBlockAll()
    {
        IKillSwitchService ks = new KillSwitchService(applySystemFirewallRules: false);

        IReadOnlyList<string> rules = ks.BuildFirewallRules("PSDVpnProTun", "198.51.100.10", 51820, allowLan: true);
        Assert.Contains(rules, r => r.Contains("127.0.0.0/8"));
        Assert.Contains(rules, r => r.Contains("remoteip=::1"));
        Assert.Contains(rules, r => r.Contains("192.168.0.0/16"));
        Assert.Contains(rules, r => r.Contains("remoteip=198.51.100.10") && r.Contains("remoteport=51820"));
        Assert.Contains(rules, r => r.Contains("action=block") && r.Contains("remoteip=any"));
    }

    [Fact]
    public async Task KillSwitchService_EngageAndDisengage_UpdatesState()
    {
        IKillSwitchService ks = new KillSwitchService(applySystemFirewallRules: false);

        await ks.EngageAsync("198.51.100.10", 51820, permanent: true, allowLan: false);
        Assert.True(ks.IsEngaged);
        Assert.True(ks.IsPermanentMode);

        await ks.DisengageAsync();
        Assert.False(ks.IsEngaged);
        Assert.False(ks.IsPermanentMode);
    }

    // 11. SplitTunnelService
    [Theory]
    [InlineData("10.12.34.56", "10.0.0.0/8", true)]
    [InlineData("11.12.34.56", "10.0.0.0/8", false)]
    [InlineData("2001:db8:abcd::42", "2001:db8::/32", true)]
    [InlineData("2001:db9::1", "2001:db8::/32", false)]
    public void SplitTunnelService_IsIpInCidr_SupportsIpv4AndIpv6(string ip, string cidr, bool expected)
    {
        ISplitTunnelService split = new SplitTunnelService();
        Assert.Equal(expected, split.IsIpInCidr(ip, cidr));
    }

    [Fact]
    public void SplitTunnelService_ExcludeIncludeAllowLanAndAppMatching_WorkAsExpected()
    {
        ISplitTunnelService split = new SplitTunnelService();
        var cidrs = new[] { "203.0.113.0/24" };

        Assert.True(split.ShouldBypassTunnelForIp("192.168.1.50", SplitTunnelMode.ExcludeSelected, cidrs, allowLan: true));
        Assert.True(split.ShouldBypassTunnelForIp("203.0.113.42", SplitTunnelMode.ExcludeSelected, cidrs, allowLan: false));
        Assert.False(split.ShouldBypassTunnelForIp("1.1.1.1", SplitTunnelMode.ExcludeSelected, cidrs, allowLan: false));

        Assert.False(split.ShouldBypassTunnelForIp("203.0.113.42", SplitTunnelMode.IncludeOnlySelected, cidrs, allowLan: false));
        Assert.True(split.ShouldBypassTunnelForIp("1.1.1.1", SplitTunnelMode.IncludeOnlySelected, cidrs, allowLan: false));

        var apps = new[] { @"C:\Games\steam.exe", "discord.exe" };
        Assert.True(split.ShouldBypassTunnelForApp(@"D:\Apps\steam.exe", SplitTunnelMode.ExcludeSelected, apps));
        Assert.False(split.ShouldBypassTunnelForApp("firefox.exe", SplitTunnelMode.ExcludeSelected, apps));
        Assert.False(split.ShouldBypassTunnelForApp("discord.exe", SplitTunnelMode.IncludeOnlySelected, apps));
        Assert.True(split.ShouldBypassTunnelForApp("firefox.exe", SplitTunnelMode.IncludeOnlySelected, apps));

        IReadOnlyList<string> validated = split.ValidateCidrs(new[] { "10.0.0.5/8", "invalid-cidr", "10.0.0.1/8" });
        Assert.Single(validated);
        Assert.Equal("10.0.0.0/8", validated[0]);
    }

    // 12. DnsPrivacyEngine
    [Fact]
    public async Task DnsPrivacyEngine_LoadsBlocklists_BlocksAllCategories_AndSuffixMatches()
    {
        string repoRoot = FindRepoRoot();
        string blocklistDir = Path.Combine(repoRoot, "shared", "blocklists");

        IDnsPrivacyEngine dns = new DnsPrivacyEngine();
        await dns.LoadBlocklistsAsync(blocklistDir);

        Assert.True(dns.LoadedRuleCount >= 10000, $"Expected >= 10,000 rules, found {dns.LoadedRuleCount}");

        var prefs = new VpnPreferences
        {
            BlockAds = true,
            BlockTrackers = true,
            BlockMalware = true,
            BlockPhishing = true
        };

        Assert.Equal("ads", dns.EvaluateDomain("adservice-0000.blocked-domain.com", prefs).Category);
        Assert.Equal("ads", dns.EvaluateDomain("sub.adservice-0000.blocked-domain.com", prefs).Category);
        Assert.Equal("trackers", dns.EvaluateDomain("telemetry-0000.blocked-domain.com", prefs).Category);
        Assert.Equal("malware", dns.EvaluateDomain("dropper-0000.blocked-domain.com", prefs).Category);
        Assert.Equal("phishing", dns.EvaluateDomain("verify-login-0000.blocked-domain.com", prefs).Category);
        Assert.False(dns.EvaluateDomain("example.org", prefs).Blocked);
    }

    [Theory]
    [InlineData(DnsPrivacyMode.DnsOverHttps, "1.1.1.2", "https://1.1.1.2/dns-query")]
    [InlineData(DnsPrivacyMode.DnsOverTls, "9.9.9.9", "tls://9.9.9.9:853")]
    [InlineData(DnsPrivacyMode.DnsCrypt, "9.9.9.9", "sdns://9.9.9.9")]
    [InlineData(DnsPrivacyMode.CustomStatic, "8.8.8.8", "8.8.8.8")]
    [InlineData(DnsPrivacyMode.SystemDefault, "1.1.1.2", "system")]
    public void DnsPrivacyEngine_GetUpstreamEndpoint_FormatsProtocolCorrectly(
        DnsPrivacyMode mode,
        string primaryDns,
        string expectedEndpoint)
    {
        IDnsPrivacyEngine dns = new DnsPrivacyEngine();
        string actual = dns.GetUpstreamEndpoint(new VpnPreferences
        {
            DnsMode = mode,
            PrimaryDns = primaryDns
        });
        Assert.Equal(expectedEndpoint, actual);
    }

    // 13. MultiHopRouter
    [Fact]
    public void MultiHopRouter_BuildValidateAndEstimateLatency_WorksFor2HopAnd3Hop()
    {
        IMultiHopRouter router = new MultiHopRouter();
        ServerLocation entry = CreateSampleServer(id: "ch-zurich-001", city: "Zurich", latencyMs: 20);
        ServerLocation relay = CreateSampleServer(id: "de-frankfurt-001", countryCode: "DE", countryName: "Germany", city: "Frankfurt", latencyMs: 15);
        ServerLocation exit = CreateSampleServer(id: "is-reykjavik-001", countryCode: "IS", countryName: "Iceland", city: "Reykjavik", latencyMs: 35);

        MultiHopChain twoHop = router.BuildChain(entry, exit);
        Assert.True(router.ValidateChain(twoHop, out string? okReason));
        Assert.Null(okReason);
        Assert.Equal(20 + 35 + 12, router.EstimateCombinedLatencyMs(twoHop));

        MultiHopChain threeHop = router.BuildChain(entry, exit, relay, VpnProtocol.AmneziaWG, VpnProtocol.WireGuard);
        Assert.True(router.ValidateChain(threeHop, out _));
        Assert.Equal(20 + 15 + 35 + 12, router.EstimateCombinedLatencyMs(threeHop));

        MultiHopChain invalidSameEntryExit = router.BuildChain(entry, entry);
        Assert.False(router.ValidateChain(invalidSameEntryExit, out string? failReason));
        Assert.False(string.IsNullOrWhiteSpace(failReason));
    }

    // 14. LeakAuditService & VpnTunnelEngine
    [Fact]
    public async Task VpnTunnelEngine_ConnectDisconnectTelemetryAndLeakAudit_PassFullLifecycle()
    {
        IKillSwitchService killSwitch = new KillSwitchService(applySystemFirewallRules: false);
        IMultiHopRouter multiHop = new MultiHopRouter();
        IDnsPrivacyEngine dns = new DnsPrivacyEngine();
        IVpnTunnelEngine engine = new VpnTunnelEngine(killSwitch, multiHop, driverAvailabilityProbe: _ => false);
        ILeakAuditService audit = new LeakAuditService(killSwitch, dns);

        var observedStates = new List<TunnelState>();
        engine.StateChanged += (_, state) => observedStates.Add(state);

        ServerLocation entry = CreateSampleServer(id: "ch-zurich-001", city: "Zurich", endpointHost: "198.51.100.10");
        bool connected = await engine.ConnectAsync(entry);
        Assert.True(connected);
        Assert.Equal(TunnelState.Connected, engine.CurrentState);
        Assert.Equal(entry, engine.ActiveServer);
        Assert.Contains(TunnelState.Connecting, observedStates);
        Assert.Contains(TunnelState.Connected, observedStates);

        TelemetrySample sample = engine.GetLatestTelemetry();
        Assert.Equal(TunnelState.Connected, sample.State);
        Assert.True(sample.TotalBytesReceived > 0);
        Assert.True(sample.TotalBytesSent > 0);

        var securePrefs = new VpnPreferences
        {
            DnsMode = DnsPrivacyMode.DnsOverHttps,
            PrimaryDns = "1.1.1.2",
            BlockIpv6Leaks = true,
            WebRtcGuardEnabled = true,
            KillSwitchEnabled = true
        };

        LeakAuditReport cleanReport = await audit.RunAuditAsync(securePrefs, engine.CurrentState, engine.ActiveServer);
        Assert.True(cleanReport.IsVpnIpActive);
        Assert.Equal("198.51.100.10", cleanReport.ObservedPublicIp);
        Assert.False(cleanReport.DnsLeakDetected);
        Assert.False(cleanReport.Ipv6LeakDetected);
        Assert.True(cleanReport.WebRtcGuardActive);
        Assert.True(cleanReport.KillSwitchVerified);

        await engine.DisconnectAsync();
        Assert.Equal(TunnelState.Disconnected, engine.CurrentState);
        Assert.Null(engine.ActiveServer);

        var leakyPrefs = new VpnPreferences
        {
            DnsMode = DnsPrivacyMode.SystemDefault,
            BlockIpv6Leaks = false,
            WebRtcGuardEnabled = false,
            KillSwitchEnabled = false
        };

        LeakAuditReport leakyReport = await audit.RunAuditAsync(leakyPrefs, engine.CurrentState, engine.ActiveServer);
        Assert.False(leakyReport.IsVpnIpActive);
        Assert.True(leakyReport.DnsLeakDetected);
        Assert.True(leakyReport.Ipv6LeakDetected);
        Assert.False(leakyReport.WebRtcGuardActive);
        Assert.False(leakyReport.KillSwitchVerified);
    }

    [Fact]
    public async Task VpnTunnelEngine_ConnectMultiHopAsync_ConnectsValidChainAndRejectsInvalidChain()
    {
        IKillSwitchService killSwitch = new KillSwitchService(applySystemFirewallRules: false);
        IMultiHopRouter multiHop = new MultiHopRouter();
        IVpnTunnelEngine engine = new VpnTunnelEngine(killSwitch, multiHop, driverAvailabilityProbe: _ => false);

        ServerLocation entry = CreateSampleServer(id: "ch-zurich-001", city: "Zurich");
        ServerLocation exit = CreateSampleServer(id: "is-reykjavik-001", countryCode: "IS", countryName: "Iceland", city: "Reykjavik");

        MultiHopChain validChain = multiHop.BuildChain(entry, exit);
        Assert.True(await engine.ConnectMultiHopAsync(validChain));
        Assert.Equal(TunnelState.Connected, engine.CurrentState);
        await engine.DisconnectAsync();

        MultiHopChain invalidChain = multiHop.BuildChain(entry, entry);
        Assert.False(await engine.ConnectMultiHopAsync(invalidChain));
        Assert.Equal(TunnelState.Error, engine.CurrentState);
    }

    [Fact]
    public void RuntimeLocator_Locate_FindsBundledWinX64Runtimes()
    {
        RuntimePaths paths = RuntimeLocator.Locate(AppContext.BaseDirectory);

        Assert.True(paths.IsLiveRuntimeAvailable);
        Assert.True(paths.IsSingBoxAvailable);
        Assert.True(File.Exists(paths.TorExecutablePath));
        Assert.True(File.Exists(paths.SingBoxExecutablePath));
        Assert.True(File.Exists(paths.WintunDllPath));
        Assert.True(Directory.Exists(paths.TorDataDirectory));
    }

    [Fact]
    public void VpnTunnelEngine_DefaultsEnableLiveRuntimeToFalse()
    {
        IKillSwitchService killSwitch = new KillSwitchService(applySystemFirewallRules: false);
        IMultiHopRouter multiHop = new MultiHopRouter();
        using var engine = new VpnTunnelEngine(killSwitch, multiHop);

        Assert.False(engine.EnableLiveRuntime);
        engine.EnableLiveRuntime = true;
        Assert.True(engine.EnableLiveRuntime);
    }

    [Fact]
    public void VpnTunnelEngine_BuildTorControlCommand_FormatsExitNodesAndNewnym()
    {
        string newnymOnly = VpnTunnelEngine.BuildTorControlCommand(null, newIdentity: true);
        Assert.Equal("AUTHENTICATE \"\"\r\nSIGNAL NEWNYM\r\nQUIT\r\n", newnymOnly);

        string switchAndNewnym = VpnTunnelEngine.BuildTorControlCommand("DE", newIdentity: true);
        Assert.Equal("AUTHENTICATE \"\"\r\nSETCONF ExitNodes={de}\r\nSIGNAL NEWNYM\r\nQUIT\r\n", switchAndNewnym);

        string switchOnly = VpnTunnelEngine.BuildTorControlCommand("{CH}", newIdentity: false);
        Assert.Equal("AUTHENTICATE \"\"\r\nSETCONF ExitNodes={ch}\r\nQUIT\r\n", switchOnly);
    }

    [Fact]
    public async Task VpnTunnelEngine_RequestNewIdentityAsync_WhenControlPortUnavailable_ReturnsFalseSafely()
    {
        IKillSwitchService killSwitch = new KillSwitchService(applySystemFirewallRules: false);
        IMultiHopRouter multiHop = new MultiHopRouter();
        using var engine = new VpnTunnelEngine(killSwitch, multiHop);

        bool result = await engine.RequestNewIdentityAsync();
        Assert.False(result);
        Assert.False(string.IsNullOrWhiteSpace(engine.LastStatusMessage));
    }

    [Fact]
    public async Task LatencyBenchmarkService_ProbeLatenciesAsync_MeasuresLiveTcpAndFallsBackSafely()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync();
        });

        ServerLocation localReachable = CreateSampleServer(
            id: "local-test-001",
            latencyMs: 99,
            endpointHost: "127.0.0.1",
            defaultPort: port);

        ServerLocation offlineFallback = CreateSampleServer(
            id: "offline-test-002",
            latencyMs: 42,
            endpointHost: "198.51.100.250",
            defaultPort: 65432);

        var service = new LatencyBenchmarkService();
        IReadOnlyDictionary<string, int> results = await service.ProbeLatenciesAsync(
            new[] { localReachable, offlineFallback },
            maxConcurrency: 4,
            timeoutMs: 250);

        await acceptTask;

        Assert.Equal(2, results.Count);
        Assert.InRange(results["local-test-001"], 1, 1000);
        Assert.Equal(42, results["offline-test-002"]);
    }

    [Fact]
    public void DnsPrivacyEngine_CustomAllowlistAndDenylist_OverrideBlocklists()
    {
        var engine = new DnsPrivacyEngine();
        var prefs = new VpnPreferences
        {
            CustomDnsAllowlist = new List<string> { "allowed-partner.com" },
            CustomDnsDenylist = new List<string> { "blocked-custom.net" }
        };

        DnsBlockDecision allowed = engine.EvaluateDomain("sub.allowed-partner.com", prefs);
        Assert.False(allowed.Blocked);
        Assert.Equal("Allowlist", allowed.Category);

        DnsBlockDecision denied = engine.EvaluateDomain("tracker.blocked-custom.net", prefs);
        Assert.True(denied.Blocked);
        Assert.Equal("CustomDeny", denied.Category);
    }

    [Fact]
    public void QrCodeMatrix_EncodeText_ProducesSquareFinderMatrix()
    {
        bool[,] matrix = QrCodeMatrix.EncodeText("ss://YWVzLTI1Ni1nY206cGFzc3dvcmQ=@198.51.100.1:8388#TestNode");
        int size = matrix.GetLength(0);
        Assert.Equal(size, matrix.GetLength(1));
        Assert.True(size >= 25);
        // Top-left finder pattern corner and center
        Assert.True(matrix[0, 0]);
        Assert.True(matrix[3, 3]);
    }

    [Fact]
    public void VpnTunnelEngine_CheckLiveProcessesHealthy_ReturnsTrueInSimulationMode()
    {
        using var engine = new VpnTunnelEngine(new KillSwitchService(), new MultiHopRouter());
        Assert.True(engine.CheckLiveProcessesHealthy());
    }

    [Fact]
    public void LanDiscoveryService_ComputePostureScore_And_GetActiveAdapters_WorkCorrectly()
    {
        var prefs = new VpnPreferences
        {
            KillSwitchEnabled = true,
            DnsMode = DnsPrivacyMode.DnsOverHttps,
            BlockAds = true,
            BlockIpv6Leaks = true,
            WebRtcGuardEnabled = true,
            EphemeralRamOnlyMode = true
        };

        int disconnectedScore = LanDiscoveryService.ComputePostureScore(prefs, TunnelState.Disconnected, null);
        int connectedScore = LanDiscoveryService.ComputePostureScore(prefs, TunnelState.Connected, null);
        Assert.Equal(65, disconnectedScore);
        Assert.Equal(100, connectedScore);

        var lan = new LanDiscoveryService();
        IReadOnlyList<LocalAdapterInfo> adapters = lan.GetActiveAdapters();
        Assert.NotNull(adapters);

        Assert.Equal("Grade A+", LanDiscoveryService.ComputeHealthGrade(95, 45));
        Assert.Equal("Grade A", LanDiscoveryService.ComputeHealthGrade(80, 150));
        Assert.Equal("Grade B", LanDiscoveryService.ComputeHealthGrade(60, 80));
        Assert.Equal("Grade C", LanDiscoveryService.ComputeHealthGrade(35, 100));
    }

    [Fact]
    public async Task VpnTunnelEngine_VerifySocks5ListenerAsync_DetectsMockSocks5Greeting()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            byte[] buf = new byte[3];
            _ = await stream.ReadAsync(buf);
            await stream.WriteAsync(new byte[] { 0x05, 0x00 });
        });

        bool ok = await VpnTunnelEngine.VerifySocks5ListenerAsync("127.0.0.1", port);
        await serverTask;
        Assert.True(ok);
    }
}
