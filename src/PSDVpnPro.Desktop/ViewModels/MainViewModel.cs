using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using PSDVpnPro.Core.Config;
using PSDVpnPro.Core.Directory;
using PSDVpnPro.Core.Models;
using PSDVpnPro.Core.Security;
using PSDVpnPro.Desktop.Services;

namespace PSDVpnPro.Desktop.ViewModels;

/// <summary>
/// Primary view model orchestrating tunnel state, server directory, security controls,
/// multi-hop routing, live telemetry, and adaptive experience modes.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private const int MaxGraphSamples = 40;

    private readonly App _app;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly List<double> _downloadHistory = new(MaxGraphSamples);
    private readonly List<double> _uploadHistory = new(MaxGraphSamples);

    private ExperienceMode _selectedExperienceMode;
    private ThemeDefinition _selectedQuickTheme;
    private VpnProtocol _selectedProtocol;
    private string _serverSearchQuery = string.Empty;
    private string _selectedRegionFilter = "All Regions";
    private string _selectedProtocolFilter = "All Protocols";
    private bool _favoritesOnlyFilter;
    private bool _workingOnlyFilter = true;
    private ServerRowViewModel? _selectedServerRow;
    private ServerLocation? _multiHopEntry;
    private ServerLocation? _multiHopRelay;
    private ServerLocation? _multiHopExit;
    private VpnProtocol _multiHopEntryProtocol = VpnProtocol.WireGuard;
    private VpnProtocol _multiHopExitProtocol = VpnProtocol.WireGuard;
    private string _multiHopStatusMessage = "Select distinct Entry and Exit nodes to build a Multi-Hop chain.";

    private string _statusBadgeText = "Disconnected";
    private string _statusColorKey = "TextSecondaryBrush";
    private string _activeLocationTitle = "Not Connected";
    private string _activeLocationSubtitle = "Select a server or click Connect Fastest";
    private string _downloadSpeedText = "0.00 Mbps";
    private string _uploadSpeedText = "0.00 Mbps";
    private string _latencyText = "-- ms";
    private string _totalTrafficText = "0.0 MB down / 0.0 MB up";
    private string _packetLossText = "0.0%";
    private string _observedPublicIp = "Checking...";
    private string _connectedDuration = "00:00:00";
    private DateTimeOffset? _sessionConnectedAt;
    private int _sampleTick;
    private string _statusBarMessage;

    private string _newAppEntry = string.Empty;
    private string _newCidrEntry = string.Empty;
    private string _generatedPqPsk = string.Empty;
    private string _obfuscationPreview = string.Empty;
    private string _rawInspectorText = "No active tunnel configuration generated yet.";
    private string _leakAuditSummary = "No leak audit run yet. Click Run Leak Self-Test to verify.";
    private string _testDomainInput = string.Empty;
    private string _testDomainResult = "Enter any domain (e.g. ads-0001.blocked-domain.com) to test.";
    private double _peakDownMbps;
    private double _peakUpMbps;
    private string _peakSpeedsText = "Peak: 0.00 Mbps down / 0.00 Mbps up";
    private int _watchdogTicks;
    private int _autoRotateMinutes;
    private int _autoDisconnectMinutes;
    private DateTimeOffset _lastRotationAt = DateTimeOffset.UtcNow;
    private string _postureScoreText = "55 / 100";
    private string _connectionGradeText = "Grade B";
    private readonly LanDiscoveryService _lanDiscovery = new();

    public MainViewModel(App app)
    {
        _app = app ?? throw new ArgumentNullException(nameof(app));

        _selectedExperienceMode = _app.ExperienceModeService.CurrentMode;
        _selectedProtocol = _app.Preferences.PreferredProtocol;

        QuickThemes = new ObservableCollection<ThemeDefinition>(BuildQuickThemes());
        _selectedQuickTheme = QuickThemes.FirstOrDefault(t =>
            string.Equals(t.Id, _app.Preferences.ActiveThemeId, StringComparison.OrdinalIgnoreCase))
            ?? QuickThemes.First();

        ExperienceModes = Enum.GetValues<ExperienceMode>();
        Protocols = Enum.GetValues<VpnProtocol>();
        DnsModes = Enum.GetValues<DnsPrivacyMode>();
        SplitTunnelModes = Enum.GetValues<SplitTunnelMode>();

        FilteredServers = new ObservableCollection<ServerRowViewModel>();
        RegionFilters = new ObservableCollection<string> { "All Regions" };
        ProtocolFilters = new ObservableCollection<string> { "All Protocols" };
        foreach (VpnProtocol p in Protocols)
        {
            ProtocolFilters.Add(p.ToString());
        }

        MultiHopServers = new ObservableCollection<ServerLocation>(_app.ServerDirectory.AllServers);
        SplitTunnelApps = new ObservableCollection<string>(_app.Preferences.SplitTunnelApps);
        SplitTunnelCidrs = new ObservableCollection<string>(_app.Preferences.SplitTunnelCidrs);
        LeakFindings = new ObservableCollection<string>();
        FirewallRules = new ObservableCollection<string>();
        ActivityFeed = new ObservableCollection<string>();
        LocalAdapters = new ObservableCollection<LocalAdapterInfo>();
        RecentConnections = new ObservableCollection<ServerLocation>();
        AutoRotateOptions = new[] { 0, 10, 30 };
        AutoDisconnectOptions = new[] { 0, 15, 30, 60, 240 };

        ConnectFastestCommand = new AsyncRelayCommand(ConnectFastestAsync);
        ConnectSelectedCommand = new AsyncRelayCommand(ConnectSelectedAsync, () => SelectedServerRow is not null);
        ConnectServerRowCommand = new AsyncRelayCommand(async param =>
        {
            if (param is ServerRowViewModel row)
            {
                SelectedServerRow = row;
                await ConnectToServerAsync(row.Server);
            }
        });
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => IsTunnelActive);
        TogglePrimaryConnectionCommand = new AsyncRelayCommand(TogglePrimaryConnectionAsync);
        ToggleFavoriteCommand = new RelayCommand(param =>
        {
            if (param is ServerRowViewModel row)
            {
                ToggleFavorite(row);
            }
        });
        RefreshServersCommand = new AsyncRelayCommand(RefreshServersAsync);
        ToggleKillSwitchCommand = new AsyncRelayCommand(ToggleKillSwitchAsync);
        RunLeakAuditCommand = new AsyncRelayCommand(RunLeakAuditAsync);
        AddSplitAppCommand = new RelayCommand(AddSplitApp);
        RemoveSplitAppCommand = new RelayCommand(param => RemoveSplitApp(param as string));
        AddSplitCidrCommand = new RelayCommand(AddSplitCidr);
        RemoveSplitCidrCommand = new RelayCommand(param => RemoveSplitCidr(param as string));
        ConnectMultiHopCommand = new AsyncRelayCommand(ConnectMultiHopAsync);
        ClearMultiHopRelayCommand = new RelayCommand(() => MultiHopRelay = null);
        GeneratePqPskCommand = new RelayCommand(GeneratePqPsk);
        RefreshInspectorCommand = new RelayCommand(RefreshInspector);
        EnablePortableMarkerCommand = new RelayCommand(EnablePortableMarker);
        NewIdentityCommand = new AsyncRelayCommand(NewIdentityAsync);
        BenchmarkLatenciesCommand = new AsyncRelayCommand(BenchmarkLatenciesAsync);
        ApplyPresetCommand = new RelayCommand(param => ApplyPreset(param as string));
        ExportDiagnosticsCommand = new AsyncRelayCommand(ExportDiagnosticsAsync);
        TestDomainCommand = new RelayCommand(TestDnsDomain);
        AddAllowDomainCommand = new RelayCommand(AddAllowDomain);
        AddDenyDomainCommand = new RelayCommand(AddDenyDomain);
        ScanAdaptersCommand = new RelayCommand(ScanLocalAdapters);
        ExportWireGuardTemplateCommand = new RelayCommand(ExportSelectedWireGuardConfig);
        ConnectRecentCommand = new AsyncRelayCommand(async param =>
        {
            if (param is ServerLocation srv)
            {
                await ConnectToServerAsync(srv);
            }
        });
        RefreshRecentConnections();
        ScanLocalAdapters();
        UpdatePostureScore();

        for (int i = 0; i < MaxGraphSamples; i++)
        {
            _downloadHistory.Add(0);
            _uploadHistory.Add(0);
        }

        _statusBarMessage = _app.PathResolver.IsPortableMode
            ? $"Portable Mode Active | Config: {_app.PathResolver.ConfigDirectory}"
            : $"Standard Mode | Config: {_app.PathResolver.ConfigDirectory}";
        AddActivity($"Application initialized v2.1.0 ({(_app.PathResolver.IsPortableMode ? "Portable" : "Standard")} Mode).");

        PopulateServers();
        InitializeMultiHopDefaults();
        RefreshObfuscationPreview();
        RefreshInspector();

        _app.TunnelEngine.StateChanged += (_, _) =>
            System.Windows.Application.Current?.Dispatcher.Invoke(OnTunnelStateChanged);

        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

        _telemetryTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _telemetryTimer.Tick += (_, _) => PollTelemetry();
        _telemetryTimer.Start();

        _ = RefreshPublicIpAsync();
    }

    // Collections
    public ExperienceMode[] ExperienceModes { get; }
    public VpnProtocol[] Protocols { get; }
    public DnsPrivacyMode[] DnsModes { get; }
    public SplitTunnelMode[] SplitTunnelModes { get; }
    public ObservableCollection<ThemeDefinition> QuickThemes { get; }
    public ObservableCollection<ServerRowViewModel> FilteredServers { get; }
    public ObservableCollection<string> RegionFilters { get; }
    public ObservableCollection<string> ProtocolFilters { get; }
    public ObservableCollection<ServerLocation> MultiHopServers { get; }
    public ObservableCollection<string> SplitTunnelApps { get; }
    public ObservableCollection<string> SplitTunnelCidrs { get; }
    public ObservableCollection<string> LeakFindings { get; }
    public ObservableCollection<string> FirewallRules { get; }
    public ObservableCollection<string> ActivityFeed { get; }
    public ObservableCollection<LocalAdapterInfo> LocalAdapters { get; }
    public ObservableCollection<ServerLocation> RecentConnections { get; }
    public IReadOnlyList<int> AutoRotateOptions { get; }
    public IReadOnlyList<int> AutoDisconnectOptions { get; }

    public IReadOnlyList<double> DownloadSeries => _downloadHistory;
    public IReadOnlyList<double> UploadSeries => _uploadHistory;

    // Commands
    public ICommand ConnectFastestCommand { get; }
    public ICommand ConnectSelectedCommand { get; }
    public ICommand ConnectServerRowCommand { get; }
    public ICommand DisconnectCommand { get; }
    public ICommand TogglePrimaryConnectionCommand { get; }
    public ICommand ToggleFavoriteCommand { get; }
    public ICommand RefreshServersCommand { get; }
    public ICommand ToggleKillSwitchCommand { get; }
    public ICommand RunLeakAuditCommand { get; }
    public ICommand AddSplitAppCommand { get; }
    public ICommand RemoveSplitAppCommand { get; }
    public ICommand AddSplitCidrCommand { get; }
    public ICommand RemoveSplitCidrCommand { get; }
    public ICommand ConnectMultiHopCommand { get; }
    public ICommand ClearMultiHopRelayCommand { get; }
    public ICommand GeneratePqPskCommand { get; }
    public ICommand RefreshInspectorCommand { get; }
    public ICommand EnablePortableMarkerCommand { get; }
    public ICommand NewIdentityCommand { get; }
    public ICommand BenchmarkLatenciesCommand { get; }
    public ICommand ApplyPresetCommand { get; }
    public ICommand ExportDiagnosticsCommand { get; }
    public ICommand TestDomainCommand { get; }
    public ICommand AddAllowDomainCommand { get; }
    public ICommand AddDenyDomainCommand { get; }
    public ICommand ScanAdaptersCommand { get; }
    public ICommand ExportWireGuardTemplateCommand { get; }
    public ICommand ConnectRecentCommand { get; }

    public string ConnectionGradeText
    {
        get => _connectionGradeText;
        private set => SetProperty(ref _connectionGradeText, value);
    }

    public bool AutoConnectOnStartup
    {
        get => _app.Preferences.AutoConnectOnStartup;
        set
        {
            if (_app.Preferences.AutoConnectOnStartup != value)
            {
                _app.Preferences.AutoConnectOnStartup = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public string PostureScoreText
    {
        get => _postureScoreText;
        private set => SetProperty(ref _postureScoreText, value);
    }

    public int AutoRotateMinutes
    {
        get => _autoRotateMinutes;
        set
        {
            if (SetProperty(ref _autoRotateMinutes, value))
            {
                _lastRotationAt = DateTimeOffset.UtcNow;
                AddActivity(value > 0 ? $"Auto-Rotate IP set to every {value} min." : "Auto-Rotate IP disabled.");
            }
        }
    }

    public int AutoDisconnectMinutes
    {
        get => _autoDisconnectMinutes;
        set
        {
            if (SetProperty(ref _autoDisconnectMinutes, value))
            {
                AddActivity(value > 0 ? $"Session Auto-Disconnect set to {value} min." : "Session Auto-Disconnect disabled.");
            }
        }
    }

    public string TestDomainInput
    {
        get => _testDomainInput;
        set => SetProperty(ref _testDomainInput, value);
    }

    public string TestDomainResult
    {
        get => _testDomainResult;
        private set => SetProperty(ref _testDomainResult, value);
    }

    public string PeakSpeedsText
    {
        get => _peakSpeedsText;
        private set => SetProperty(ref _peakSpeedsText, value);
    }

    // Experience Mode & Feature Visibility
    public ExperienceMode SelectedExperienceMode
    {
        get => _selectedExperienceMode;
        set
        {
            if (SetProperty(ref _selectedExperienceMode, value))
            {
                _app.ExperienceModeService.CurrentMode = value;
                _app.Preferences.ExperienceMode = value;
                SavePreferencesSafe();
                RaiseFeatureVisibilityChanged();
                StatusBarMessage = $"Experience Mode changed to {value}.";
            }
        }
    }

    public bool ShowProtocolSelector => _app.ExperienceModeService.IsFeatureVisible("protocol_selector");
    public bool ShowSpeedGraph => _app.ExperienceModeService.IsFeatureVisible("speed_graph");
    public bool ShowDnsBlocker => _app.ExperienceModeService.IsFeatureVisible("dns_blocker");
    public bool ShowSplitTunnel => _app.ExperienceModeService.IsFeatureVisible("split_tunnel");
    public bool ShowCustomDns => _app.ExperienceModeService.IsFeatureVisible("custom_dns");
    public bool ShowStateCityExplorer => _app.ExperienceModeService.IsFeatureVisible("state_city_explorer");
    public bool ShowMultiHop => _app.ExperienceModeService.IsFeatureVisible("multi_hop");
    public bool ShowProfileImporter => _app.ExperienceModeService.IsFeatureVisible("profile_importer");
    public bool ShowLeakTester => _app.ExperienceModeService.IsFeatureVisible("leak_tester");
    public bool ShowObfuscation => _app.ExperienceModeService.IsFeatureVisible("obfuscation");
    public bool ShowPostQuantumPsk => _app.ExperienceModeService.IsFeatureVisible("post_quantum_psk");
    public bool ShowRawRoutingInspector => _app.ExperienceModeService.IsFeatureVisible("raw_routing_inspector");
    public bool ShowSocks5Proxy => _app.ExperienceModeService.IsFeatureVisible("socks5_proxy");

    public bool ShowMultiHopTab => ShowMultiHop || ShowSpeedGraph;
    public bool ShowAdvancedTab => ShowObfuscation || ShowPostQuantumPsk || ShowRawRoutingInspector || ShowSocks5Proxy;

    // Theme Quick-Switch
    public ThemeDefinition SelectedQuickTheme
    {
        get => _selectedQuickTheme;
        set
        {
            if (value is not null && SetProperty(ref _selectedQuickTheme, value))
            {
                ApplyThemeById(value.Id);
            }
        }
    }

    // Hero Card Properties
    public VpnProtocol SelectedProtocol
    {
        get => _selectedProtocol;
        set
        {
            if (SetProperty(ref _selectedProtocol, value))
            {
                _app.Preferences.PreferredProtocol = value;
                SavePreferencesSafe();
                RefreshObfuscationPreview();
            }
        }
    }

    public bool IsTunnelActive =>
        _app.TunnelEngine.CurrentState is TunnelState.Connected or TunnelState.Connecting or TunnelState.Reconnecting;

    public string PrimaryConnectButtonText => IsTunnelActive ? "Disconnect" : "Connect Fastest";

    public string StatusBadgeText
    {
        get => _statusBadgeText;
        private set => SetProperty(ref _statusBadgeText, value);
    }

    public string StatusColorKey
    {
        get => _statusColorKey;
        private set => SetProperty(ref _statusColorKey, value);
    }

    public string ActiveLocationTitle
    {
        get => _activeLocationTitle;
        private set => SetProperty(ref _activeLocationTitle, value);
    }

    public string ActiveLocationSubtitle
    {
        get => _activeLocationSubtitle;
        private set => SetProperty(ref _activeLocationSubtitle, value);
    }

    public string DownloadSpeedText
    {
        get => _downloadSpeedText;
        private set => SetProperty(ref _downloadSpeedText, value);
    }

    public string UploadSpeedText
    {
        get => _uploadSpeedText;
        private set => SetProperty(ref _uploadSpeedText, value);
    }

    public string LatencyText
    {
        get => _latencyText;
        private set => SetProperty(ref _latencyText, value);
    }

    public string TotalTrafficText
    {
        get => _totalTrafficText;
        private set => SetProperty(ref _totalTrafficText, value);
    }

    public string PacketLossText
    {
        get => _packetLossText;
        private set => SetProperty(ref _packetLossText, value);
    }

    public string ObservedPublicIp
    {
        get => _observedPublicIp;
        private set => SetProperty(ref _observedPublicIp, value);
    }

    public string ConnectedDuration
    {
        get => _connectedDuration;
        private set => SetProperty(ref _connectedDuration, value);
    }

    public int SampleTick
    {
        get => _sampleTick;
        private set => SetProperty(ref _sampleTick, value);
    }

    public string StatusBarMessage
    {
        get => _statusBarMessage;
        set => SetProperty(ref _statusBarMessage, value);
    }

    public string PortableModeLabel => _app.PathResolver.IsPortableMode ? "Portable Mode" : "Standard Mode";
    public string ServerDirectoryStats =>
        $"{_app.ServerDirectory.GetDistinctCountries().Count} Countries | {_app.ServerDirectory.AllServers.Count} Locations";
    public string DnsBlocklistStats => $"{_app.DnsPrivacyEngine.LoadedRuleCount:N0} rules loaded";

    // Server Explorer Filters
    public string ServerSearchQuery
    {
        get => _serverSearchQuery;
        set
        {
            if (SetProperty(ref _serverSearchQuery, value))
            {
                ApplyServerFilter();
            }
        }
    }

    public string SelectedRegionFilter
    {
        get => _selectedRegionFilter;
        set
        {
            if (SetProperty(ref _selectedRegionFilter, value))
            {
                ApplyServerFilter();
            }
        }
    }

    public string SelectedProtocolFilter
    {
        get => _selectedProtocolFilter;
        set
        {
            if (SetProperty(ref _selectedProtocolFilter, value))
            {
                ApplyServerFilter();
            }
        }
    }

    public bool FavoritesOnlyFilter
    {
        get => _favoritesOnlyFilter;
        set
        {
            if (SetProperty(ref _favoritesOnlyFilter, value))
            {
                ApplyServerFilter();
            }
        }
    }

    public bool WorkingOnlyFilter
    {
        get => _workingOnlyFilter;
        set
        {
            if (SetProperty(ref _workingOnlyFilter, value))
            {
                ApplyServerFilter();
            }
        }
    }

    public ServerRowViewModel? SelectedServerRow
    {
        get => _selectedServerRow;
        set
        {
            if (SetProperty(ref _selectedServerRow, value))
            {
                (ConnectSelectedCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    // Security & Privacy Bindings (backed by VpnPreferences)
    public bool KillSwitchEnabled
    {
        get => _app.Preferences.KillSwitchEnabled;
        set
        {
            if (_app.Preferences.KillSwitchEnabled != value)
            {
                _app.Preferences.KillSwitchEnabled = value;
                OnPropertyChanged();
                SavePreferencesSafe();
                _ = SyncKillSwitchStateAsync();
            }
        }
    }

    public bool PermanentKillSwitch
    {
        get => _app.Preferences.PermanentKillSwitch;
        set
        {
            if (_app.Preferences.PermanentKillSwitch != value)
            {
                _app.Preferences.PermanentKillSwitch = value;
                OnPropertyChanged();
                SavePreferencesSafe();
                _ = SyncKillSwitchStateAsync();
            }
        }
    }

    public bool BlockIpv6Leaks
    {
        get => _app.Preferences.BlockIpv6Leaks;
        set
        {
            if (_app.Preferences.BlockIpv6Leaks != value)
            {
                _app.Preferences.BlockIpv6Leaks = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public bool WebRtcGuardEnabled
    {
        get => _app.Preferences.WebRtcGuardEnabled;
        set
        {
            if (_app.Preferences.WebRtcGuardEnabled != value)
            {
                _app.Preferences.WebRtcGuardEnabled = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public DnsPrivacyMode DnsMode
    {
        get => _app.Preferences.DnsMode;
        set
        {
            if (_app.Preferences.DnsMode != value)
            {
                _app.Preferences.DnsMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DnsUpstreamEndpoint));
                SavePreferencesSafe();
            }
        }
    }

    public string PrimaryDns
    {
        get => _app.Preferences.PrimaryDns;
        set
        {
            if (_app.Preferences.PrimaryDns != value)
            {
                _app.Preferences.PrimaryDns = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DnsUpstreamEndpoint));
                SavePreferencesSafe();
            }
        }
    }

    public string SecondaryDns
    {
        get => _app.Preferences.SecondaryDns;
        set
        {
            if (_app.Preferences.SecondaryDns != value)
            {
                _app.Preferences.SecondaryDns = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public string DnsUpstreamEndpoint => _app.DnsPrivacyEngine.GetUpstreamEndpoint(_app.Preferences);

    public bool BlockAds
    {
        get => _app.Preferences.BlockAds;
        set { if (_app.Preferences.BlockAds != value) { _app.Preferences.BlockAds = value; OnPropertyChanged(); SavePreferencesSafe(); } }
    }

    public bool BlockTrackers
    {
        get => _app.Preferences.BlockTrackers;
        set { if (_app.Preferences.BlockTrackers != value) { _app.Preferences.BlockTrackers = value; OnPropertyChanged(); SavePreferencesSafe(); } }
    }

    public bool BlockMalware
    {
        get => _app.Preferences.BlockMalware;
        set { if (_app.Preferences.BlockMalware != value) { _app.Preferences.BlockMalware = value; OnPropertyChanged(); SavePreferencesSafe(); } }
    }

    public bool BlockPhishing
    {
        get => _app.Preferences.BlockPhishing;
        set { if (_app.Preferences.BlockPhishing != value) { _app.Preferences.BlockPhishing = value; OnPropertyChanged(); SavePreferencesSafe(); } }
    }

    public SplitTunnelMode SplitTunnelMode
    {
        get => _app.Preferences.SplitTunnelMode;
        set { if (_app.Preferences.SplitTunnelMode != value) { _app.Preferences.SplitTunnelMode = value; OnPropertyChanged(); SavePreferencesSafe(); } }
    }

    public bool AllowLanBypass
    {
        get => _app.Preferences.AllowLanBypass;
        set { if (_app.Preferences.AllowLanBypass != value) { _app.Preferences.AllowLanBypass = value; OnPropertyChanged(); SavePreferencesSafe(); } }
    }

    public string NewAppEntry
    {
        get => _newAppEntry;
        set => SetProperty(ref _newAppEntry, value);
    }

    public string NewCidrEntry
    {
        get => _newCidrEntry;
        set => SetProperty(ref _newCidrEntry, value);
    }

    public string LeakAuditSummary
    {
        get => _leakAuditSummary;
        private set => SetProperty(ref _leakAuditSummary, value);
    }

    // Multi-Hop Chain Properties
    public ServerLocation? MultiHopEntry
    {
        get => _multiHopEntry;
        set
        {
            if (SetProperty(ref _multiHopEntry, value))
            {
                OnPropertyChanged(nameof(EstimatedMultiHopLatency));
                ValidateCurrentMultiHop();
            }
        }
    }

    public ServerLocation? MultiHopRelay
    {
        get => _multiHopRelay;
        set
        {
            if (SetProperty(ref _multiHopRelay, value))
            {
                OnPropertyChanged(nameof(EstimatedMultiHopLatency));
                ValidateCurrentMultiHop();
            }
        }
    }

    public ServerLocation? MultiHopExit
    {
        get => _multiHopExit;
        set
        {
            if (SetProperty(ref _multiHopExit, value))
            {
                OnPropertyChanged(nameof(EstimatedMultiHopLatency));
                ValidateCurrentMultiHop();
            }
        }
    }

    public VpnProtocol MultiHopEntryProtocol
    {
        get => _multiHopEntryProtocol;
        set => SetProperty(ref _multiHopEntryProtocol, value);
    }

    public VpnProtocol MultiHopExitProtocol
    {
        get => _multiHopExitProtocol;
        set => SetProperty(ref _multiHopExitProtocol, value);
    }

    public string EstimatedMultiHopLatency
    {
        get
        {
            if (MultiHopEntry is null || MultiHopExit is null)
            {
                return "-- ms";
            }

            MultiHopChain chain = _app.MultiHopRouter.BuildChain(
                MultiHopEntry, MultiHopExit, MultiHopRelay, MultiHopEntryProtocol, MultiHopExitProtocol);
            return $"{_app.MultiHopRouter.EstimateCombinedLatencyMs(chain)} ms";
        }
    }

    public string MultiHopStatusMessage
    {
        get => _multiHopStatusMessage;
        private set => SetProperty(ref _multiHopStatusMessage, value);
    }

    // Advanced Tab Properties
    public bool ObfuscationEnabled
    {
        get => _app.Preferences.ObfuscationEnabled;
        set
        {
            if (_app.Preferences.ObfuscationEnabled != value)
            {
                _app.Preferences.ObfuscationEnabled = value;
                OnPropertyChanged();
                SavePreferencesSafe();
                RefreshObfuscationPreview();
            }
        }
    }

    public bool PostQuantumPskEnabled
    {
        get => _app.Preferences.PostQuantumPskEnabled;
        set
        {
            if (_app.Preferences.PostQuantumPskEnabled != value)
            {
                _app.Preferences.PostQuantumPskEnabled = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public int WireGuardMtu
    {
        get => _app.Preferences.WireGuardMtu;
        set
        {
            if (_app.Preferences.WireGuardMtu != value && value >= 1280 && value <= 1500)
            {
                _app.Preferences.WireGuardMtu = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public bool EnableLocalSocks5Proxy
    {
        get => _app.Preferences.EnableLocalSocks5Proxy;
        set
        {
            if (_app.Preferences.EnableLocalSocks5Proxy != value)
            {
                _app.Preferences.EnableLocalSocks5Proxy = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public int LocalSocks5Port
    {
        get => _app.Preferences.LocalSocks5Port;
        set
        {
            if (_app.Preferences.LocalSocks5Port != value && value is >= 1024 and <= 65535)
            {
                _app.Preferences.LocalSocks5Port = value;
                OnPropertyChanged();
                SavePreferencesSafe();
            }
        }
    }

    public string GeneratedPqPsk
    {
        get => _generatedPqPsk;
        private set => SetProperty(ref _generatedPqPsk, value);
    }

    public string ObfuscationPreview
    {
        get => _obfuscationPreview;
        private set => SetProperty(ref _obfuscationPreview, value);
    }

    public string RawInspectorText
    {
        get => _rawInspectorText;
        private set => SetProperty(ref _rawInspectorText, value);
    }

    // Public Helpers for Supporting Windows & Menu Actions
    public void ApplyThemeById(string themeId)
    {
        ThemeDefinition theme = _app.ThemeRegistry.GetThemeOrDefault(themeId);
        ThemeApplicationHelper.ApplyTheme(theme);
        _app.Preferences.ActiveThemeId = theme.Id;
        SavePreferencesSafe();

        if (!QuickThemes.Any(t => string.Equals(t.Id, theme.Id, StringComparison.OrdinalIgnoreCase)))
        {
            QuickThemes.Add(theme);
        }

        _selectedQuickTheme = theme;
        OnPropertyChanged(nameof(SelectedQuickTheme));
        StatusBarMessage = $"Applied theme: {theme.Name} ({theme.Category})";
    }

    public void ReloadPreferencesFromStore()
    {
        OnPropertyChanged(nameof(SelectedExperienceMode));
        OnPropertyChanged(nameof(SelectedProtocol));
        OnPropertyChanged(nameof(KillSwitchEnabled));
        OnPropertyChanged(nameof(PermanentKillSwitch));
        OnPropertyChanged(nameof(BlockIpv6Leaks));
        OnPropertyChanged(nameof(WebRtcGuardEnabled));
        OnPropertyChanged(nameof(DnsMode));
        OnPropertyChanged(nameof(PrimaryDns));
        OnPropertyChanged(nameof(SecondaryDns));
        OnPropertyChanged(nameof(DnsUpstreamEndpoint));
        OnPropertyChanged(nameof(BlockAds));
        OnPropertyChanged(nameof(BlockTrackers));
        OnPropertyChanged(nameof(BlockMalware));
        OnPropertyChanged(nameof(BlockPhishing));
        OnPropertyChanged(nameof(SplitTunnelMode));
        OnPropertyChanged(nameof(AllowLanBypass));
        OnPropertyChanged(nameof(ObfuscationEnabled));
        OnPropertyChanged(nameof(PostQuantumPskEnabled));
        OnPropertyChanged(nameof(WireGuardMtu));
        OnPropertyChanged(nameof(EnableLocalSocks5Proxy));
        OnPropertyChanged(nameof(LocalSocks5Port));
    }

    public async Task ConnectWithImportedProfileAsync(VpnProfile profile)
    {
        ServerLocation? targetServer = _app.ServerDirectory.GetFastestServer(profile.Protocol)
            ?? _app.ServerDirectory.AllServers.FirstOrDefault();

        if (targetServer is null)
        {
            targetServer = new ServerLocation(
                Id: profile.Id,
                CountryCode: "XX",
                CountryName: "Custom Profile",
                Region: "Custom",
                StateOrProvince: "Imported",
                City: profile.Name,
                Latitude: 0,
                Longitude: 0,
                LatencyMs: 25,
                LoadPercent: 10,
                SupportedProtocols: new[] { profile.Protocol },
                SupportsMultiHop: false,
                SupportsTorOverVpn: false,
                SupportsP2P: true,
                SupportsStreaming: true,
                EndpointHost: profile.EndpointHost,
                DefaultPort: profile.EndpointPort);
        }

        await _app.TunnelEngine.ConnectAsync(targetServer, profile);
        RefreshInspector();
        StatusBarMessage = $"Connected using imported profile '{profile.Name}' ({profile.Protocol}).";
    }

    private async Task TogglePrimaryConnectionAsync()
    {
        if (IsTunnelActive)
        {
            await DisconnectAsync();
        }
        else
        {
            await ConnectFastestAsync();
        }
    }

    private async Task ConnectFastestAsync()
    {
        ServerLocation? fastest = _app.ServerDirectory.GetFastestServer(SelectedProtocol)
            ?? _app.ServerDirectory.GetFastestServer();

        if (fastest is null)
        {
            StatusBarMessage = "No servers available in the directory.";
            return;
        }

        await ConnectToServerAsync(fastest);
    }

    private async Task ConnectSelectedAsync()
    {
        if (SelectedServerRow is not null)
        {
            await ConnectToServerAsync(SelectedServerRow.Server);
        }
    }

    private async Task ConnectToServerAsync(ServerLocation server)
    {
        VpnProtocol protocol = server.SupportedProtocols.Contains(SelectedProtocol)
            ? SelectedProtocol
            : server.SupportedProtocols.FirstOrDefault();

        var profile = new VpnProfile(
            Id: $"auto-{server.Id}",
            Name: $"{server.CountryName} - {server.City}",
            Protocol: protocol,
            EndpointHost: server.EndpointHost,
            EndpointPort: server.DefaultPort,
            PublicKey: null,
            PrivateKey: null,
            PresharedKey: PostQuantumPskEnabled ? _app.WireGuardManager.GeneratePostQuantumPresharedKey() : null,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: new[] { PrimaryDns, SecondaryDns },
            Mtu: WireGuardMtu,
            RawConfig: string.Empty,
            Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["AllowLanBypass"] = AllowLanBypass.ToString()
            });

        _app.Preferences.LastSelectedServerId = server.Id;
        SavePreferencesSafe();

        bool ok = await _app.TunnelEngine.ConnectAsync(server, profile);
        RefreshInspector();
        if (ok)
        {
            StatusBarMessage = !string.IsNullOrWhiteSpace(_app.TunnelEngine.LastStatusMessage)
                ? _app.TunnelEngine.LastStatusMessage
                : $"Connected to {server.City}, {server.StateOrProvince}, {server.CountryName} ({protocol}).";
            AddActivity($"Connected to {server.City}, {server.CountryName} ({protocol}).");
        }
        else
        {
            StatusBarMessage = !string.IsNullOrWhiteSpace(_app.TunnelEngine.LastStatusMessage)
                ? _app.TunnelEngine.LastStatusMessage
                : $"Failed to connect to {server.City}.";
            AddActivity($"Connection failed for {server.City}, {server.CountryName}.");
        }
    }

    private async Task DisconnectAsync()
    {
        await _app.TunnelEngine.DisconnectAsync();
        RefreshInspector();
        StatusBarMessage = "Tunnel disconnected.";
        AddActivity("Tunnel disconnected.");
    }

    private async Task ConnectMultiHopAsync()
    {
        if (MultiHopEntry is null || MultiHopExit is null)
        {
            MultiHopStatusMessage = "Select both an Entry node and an Exit node.";
            return;
        }

        MultiHopChain chain = _app.MultiHopRouter.BuildChain(
            MultiHopEntry,
            MultiHopExit,
            MultiHopRelay,
            MultiHopEntryProtocol,
            MultiHopExitProtocol);

        if (!_app.MultiHopRouter.ValidateChain(chain, out string? reason))
        {
            MultiHopStatusMessage = reason ?? "Invalid multi-hop chain.";
            return;
        }

        bool ok = await _app.TunnelEngine.ConnectMultiHopAsync(chain);
        RefreshInspector();
        MultiHopStatusMessage = ok
            ? $"Multi-Hop chain active: {chain.ChainId} (Est. {EstimatedMultiHopLatency})"
            : "Multi-Hop connection failed.";
        StatusBarMessage = MultiHopStatusMessage;
    }

    private async Task RefreshServersAsync()
    {
        await _app.ServerDirectory.LoadAsync(string.Empty);
        int syncedCountries = 0;
        if (_app.ServerDirectory is ServerDirectoryService concreteDir)
        {
            syncedCountries = await concreteDir.SyncLiveOpenSourceRelaysAsync();
        }
        PopulateServers();
        StatusBarMessage = syncedCountries > 0
            ? $"Synced {syncedCountries} live open-source countries ({ServerDirectoryStats})."
            : $"Server directory refreshed ({ServerDirectoryStats}).";
        AddActivity(StatusBarMessage);
    }

    private async Task NewIdentityAsync()
    {
        bool ok = await _app.TunnelEngine.RequestNewIdentityAsync();
        StatusBarMessage = _app.TunnelEngine.LastStatusMessage ?? (ok ? "Rotated Tor exit circuit (NEWNYM)." : "Tor ControlPort unavailable for NEWNYM.");
        AddActivity(StatusBarMessage);
        if (ok)
        {
            _ = Task.Delay(1500).ContinueWith(_ => RefreshPublicIpAsync(), TaskScheduler.Default);
        }
    }

    private async Task BenchmarkLatenciesAsync()
    {
        var targets = FilteredServers.Select(r => r.Server).ToList();
        if (targets.Count == 0)
        {
            StatusBarMessage = "No servers in current filter to benchmark.";
            return;
        }

        StatusBarMessage = $"Benchmarking {targets.Count} servers...";
        var service = new LatencyBenchmarkService();
        IReadOnlyDictionary<string, int> measured = await service.ProbeLatenciesAsync(targets, maxConcurrency: 16, timeoutMs: 1200);

        foreach (ServerRowViewModel row in FilteredServers)
        {
            if (measured.TryGetValue(row.Id, out int rtt))
            {
                row.LatencyMs = rtt;
            }
        }

        StatusBarMessage = $"Benchmarked {measured.Count} servers.";
        AddActivity($"Completed latency benchmark for {measured.Count} servers.");
    }

    private void ApplyPreset(string? presetKey)
    {
        switch (presetKey)
        {
            case "MaxAnonymity":
                SelectedProtocol = VpnProtocol.TorOrbotBridge;
                KillSwitchEnabled = true;
                BlockIpv6Leaks = true;
                WebRtcGuardEnabled = true;
                DnsMode = DnsPrivacyMode.DnsOverHttps;
                BlockAds = true;
                BlockTrackers = true;
                BlockMalware = true;
                BlockPhishing = true;
                PostQuantumPskEnabled = true;
                ObfuscationEnabled = true;
                StatusBarMessage = "Applied preset: Max Anonymity.";
                break;

            case "StealthDpiBypass":
                SelectedProtocol = VpnProtocol.XrayVlessReality;
                ObfuscationEnabled = true;
                KillSwitchEnabled = true;
                DnsMode = DnsPrivacyMode.DnsOverHttps;
                BlockTrackers = true;
                BlockMalware = true;
                StatusBarMessage = "Applied preset: Stealth DPI Bypass.";
                break;

            case "LowLatency":
                SelectedProtocol = VpnProtocol.WireGuard;
                ObfuscationEnabled = false;
                KillSwitchEnabled = true;
                DnsMode = DnsPrivacyMode.DnsOverHttps;
                AllowLanBypass = true;
                StatusBarMessage = "Applied preset: Low Latency.";
                break;

            default:
                return;
        }

        SavePreferencesSafe();
        RefreshObfuscationPreview();
        RefreshInspector();
        AddActivity(StatusBarMessage);
    }

    private async Task ExportDiagnosticsAsync()
    {
        try
        {
            _app.PathResolver.EnsureDirectoriesExist();
            string fileName = $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            string filePath = Path.Combine(_app.PathResolver.LogsDirectory, fileName);

            ServerLocation? active = _app.TunnelEngine.ActiveServer;
            var payload = new
            {
                Version = "2.1.0",
                ExportedAtUtc = DateTimeOffset.UtcNow,
                PortableMode = _app.PathResolver.IsPortableMode,
                TunnelState = _app.TunnelEngine.CurrentState.ToString(),
                SelectedProtocol = SelectedProtocol.ToString(),
                ActiveServer = active is null ? null : new
                {
                    active.Id,
                    active.CountryCode,
                    active.CountryName,
                    active.City,
                    active.LatencyMs
                },
                Security = new
                {
                    KillSwitchEnabled,
                    PermanentKillSwitch,
                    BlockIpv6Leaks,
                    WebRtcGuardEnabled,
                    DnsMode = DnsMode.ToString(),
                    ObfuscationEnabled,
                    PostQuantumPskEnabled
                },
                RecentActivity = ActivityFeed.Take(50).ToArray(),
                FirewallRules = FirewallRules.Take(50).ToArray()
            };

            string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(filePath, json);

            StatusBarMessage = $"Diagnostics exported to {filePath}";
            AddActivity($"Exported sanitized diagnostics to {fileName}.");
        }
        catch (Exception ex)
        {
            StatusBarMessage = $"Diagnostics export failed: {ex.Message}";
            AddActivity($"Diagnostics export failed: {ex.Message}");
        }
    }

    private void AddActivity(string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        Action append = () =>
        {
            ActivityFeed.Insert(0, entry);
            while (ActivityFeed.Count > 200)
            {
                ActivityFeed.RemoveAt(ActivityFeed.Count - 1);
            }
        };

        if (System.Windows.Application.Current?.Dispatcher is Dispatcher dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(append);
        }
        else
        {
            append();
        }
    }

    private async Task ToggleKillSwitchAsync()
    {
        if (_app.KillSwitchService.IsEngaged)
        {
            await _app.KillSwitchService.DisengageAsync();
            _app.Preferences.KillSwitchEnabled = false;
            StatusBarMessage = "Kill Switch disengaged.";
        }
        else
        {
            ServerLocation? active = _app.TunnelEngine.ActiveServer;
            await _app.KillSwitchService.EngageAsync(
                active?.EndpointHost,
                active?.DefaultPort ?? 51820,
                PermanentKillSwitch,
                AllowLanBypass);
            _app.Preferences.KillSwitchEnabled = true;
            StatusBarMessage = "Kill Switch engaged.";
        }

        OnPropertyChanged(nameof(KillSwitchEnabled));
        SavePreferencesSafe();
        RefreshInspector();
    }

    private async Task SyncKillSwitchStateAsync()
    {
        if (KillSwitchEnabled)
        {
            ServerLocation? active = _app.TunnelEngine.ActiveServer;
            await _app.KillSwitchService.EngageAsync(
                active?.EndpointHost,
                active?.DefaultPort ?? 51820,
                PermanentKillSwitch,
                AllowLanBypass);
        }
        else if (_app.KillSwitchService.IsEngaged)
        {
            await _app.KillSwitchService.DisengageAsync();
        }

        RefreshInspector();
    }

    private async Task RunLeakAuditAsync()
    {
        LeakAuditReport report = await _app.LeakAuditService.RunAuditAsync(
            _app.Preferences,
            _app.TunnelEngine.CurrentState,
            _app.TunnelEngine.ActiveServer,
            queryLivePublicIp: true);

        ObservedPublicIp = report.ObservedPublicIp;

        LeakFindings.Clear();
        foreach (string finding in report.Findings)
        {
            LeakFindings.Add(finding);
        }

        LeakAuditSummary =
            $"Audited {report.AuditedAt.LocalDateTime:HH:mm:ss} | IP: {report.ObservedPublicIp} ({report.ObservedCountryCode}) | " +
            $"VPN Active: {report.IsVpnIpActive} | DNS Leak: {report.DnsLeakDetected} | IPv6 Leak: {report.Ipv6LeakDetected} | " +
            $"WebRTC Guard: {report.WebRtcGuardActive} | Kill Switch: {report.KillSwitchVerified}";

        StatusBarMessage = "Leak audit completed.";
    }

    private void AddSplitApp()
    {
        string value = NewAppEntry.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!SplitTunnelApps.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            SplitTunnelApps.Add(value);
            _app.Preferences.SplitTunnelApps.Add(value);
            SavePreferencesSafe();
        }

        NewAppEntry = string.Empty;
    }

    private void RemoveSplitApp(string? app)
    {
        if (string.IsNullOrWhiteSpace(app))
        {
            return;
        }

        SplitTunnelApps.Remove(app);
        _app.Preferences.SplitTunnelApps.RemoveAll(a => string.Equals(a, app, StringComparison.OrdinalIgnoreCase));
        SavePreferencesSafe();
    }

    private void AddSplitCidr()
    {
        string value = NewCidrEntry.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        IReadOnlyList<string> valid = _app.SplitTunnelService.ValidateCidrs(new[] { value });
        if (valid.Count == 0)
        {
            StatusBarMessage = $"Invalid CIDR notation: {value}";
            return;
        }

        string normalized = valid[0];
        if (!SplitTunnelCidrs.Contains(normalized, StringComparer.OrdinalIgnoreCase))
        {
            SplitTunnelCidrs.Add(normalized);
            _app.Preferences.SplitTunnelCidrs.Add(normalized);
            SavePreferencesSafe();
        }

        NewCidrEntry = string.Empty;
    }

    private void RemoveSplitCidr(string? cidr)
    {
        if (string.IsNullOrWhiteSpace(cidr))
        {
            return;
        }

        SplitTunnelCidrs.Remove(cidr);
        _app.Preferences.SplitTunnelCidrs.RemoveAll(c => string.Equals(c, cidr, StringComparison.OrdinalIgnoreCase));
        SavePreferencesSafe();
    }

    private void GeneratePqPsk()
    {
        GeneratedPqPsk = _app.WireGuardManager.GeneratePostQuantumPresharedKey();
        StatusBarMessage = "Generated new Post-Quantum 256-bit Preshared Key.";
    }

    private void RefreshObfuscationPreview()
    {
        ObfuscationProfile profile = _app.ObfuscationEngine.BuildProfile(SelectedProtocol, ObfuscationEnabled);
        ObfuscationPreview = _app.ObfuscationEngine.GenerateAmneziaWgParameters(profile);
    }

    private void RefreshInspector()
    {
        FirewallRules.Clear();
        IReadOnlyList<string> rules = _app.TunnelEngine.LastFirewallRules;
        if (rules.Count == 0)
        {
            ServerLocation? active = _app.TunnelEngine.ActiveServer;
            rules = _app.KillSwitchService.BuildFirewallRules(
                "PSDVpnProTun",
                active?.EndpointHost,
                active?.DefaultPort ?? 51820,
                AllowLanBypass);
        }

        foreach (string rule in rules)
        {
            FirewallRules.Add(rule);
        }

        RawInspectorText = string.IsNullOrWhiteSpace(_app.TunnelEngine.LastGeneratedConfig)
            ? "Connect to a server or multi-hop chain to inspect the generated protocol configuration."
            : _app.TunnelEngine.LastGeneratedConfig!;
    }

    private void EnablePortableMarker()
    {
        PortablePathResolver.WritePortableMarker(_app.PathResolver.BaseDirectory);
        StatusBarMessage = $"Created doLocalConf.xml in {_app.PathResolver.BaseDirectory}. Restart to lock Portable Mode.";
    }

    private void PopulateServers()
    {
        string? currentRegion = SelectedRegionFilter;
        RegionFilters.Clear();
        RegionFilters.Add("All Regions");
        foreach (string region in _app.ServerDirectory.AllServers
            .Select(s => s.Region)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase))
        {
            RegionFilters.Add(region);
        }

        if (!string.IsNullOrWhiteSpace(currentRegion) && RegionFilters.Contains(currentRegion))
        {
            _selectedRegionFilter = currentRegion;
        }
        else
        {
            _selectedRegionFilter = "All Regions";
        }
        OnPropertyChanged(nameof(SelectedRegionFilter));

        MultiHopServers.Clear();
        foreach (ServerLocation s in _app.ServerDirectory.AllServers)
        {
            MultiHopServers.Add(s);
        }

        ApplyServerFilter();
        OnPropertyChanged(nameof(ServerDirectoryStats));
    }

    private void ApplyServerFilter()
    {
        string? region = string.Equals(SelectedRegionFilter, "All Regions", StringComparison.OrdinalIgnoreCase)
            ? null
            : SelectedRegionFilter;

        VpnProtocol? protocol = Enum.TryParse<VpnProtocol>(SelectedProtocolFilter, out VpnProtocol parsed)
            ? parsed
            : null;

        IReadOnlyList<ServerLocation> matches = _app.ServerDirectory.Search(
            query: ServerSearchQuery,
            region: region,
            protocol: protocol);

        var favSet = new HashSet<string>(_app.Preferences.FavoriteServerIds, StringComparer.OrdinalIgnoreCase);

        FilteredServers.Clear();
        foreach (ServerLocation server in matches.OrderByDescending(s => s.IsVerifiedWorking).ThenBy(s => s.LatencyMs))
        {
            if (WorkingOnlyFilter && !server.IsVerifiedWorking)
            {
                continue;
            }

            bool isFav = favSet.Contains(server.Id);
            if (FavoritesOnlyFilter && !isFav)
            {
                continue;
            }

            FilteredServers.Add(new ServerRowViewModel(server, isFav));
        }
    }

    private void ToggleFavorite(ServerRowViewModel row)
    {
        row.IsFavorite = !row.IsFavorite;
        if (row.IsFavorite)
        {
            if (!_app.Preferences.FavoriteServerIds.Contains(row.Id, StringComparer.OrdinalIgnoreCase))
            {
                _app.Preferences.FavoriteServerIds.Add(row.Id);
            }
        }
        else
        {
            _app.Preferences.FavoriteServerIds.RemoveAll(id =>
                string.Equals(id, row.Id, StringComparison.OrdinalIgnoreCase));
        }

        SavePreferencesSafe();
        if (FavoritesOnlyFilter)
        {
            ApplyServerFilter();
        }
    }

    private void InitializeMultiHopDefaults()
    {
        if (MultiHopServers.Count >= 2)
        {
            MultiHopEntry = MultiHopServers[0];
            MultiHopExit = MultiHopServers[1];
        }
    }

    private void ValidateCurrentMultiHop()
    {
        if (MultiHopEntry is null || MultiHopExit is null)
        {
            MultiHopStatusMessage = "Select Entry and Exit nodes.";
            return;
        }

        MultiHopChain chain = _app.MultiHopRouter.BuildChain(
            MultiHopEntry, MultiHopExit, MultiHopRelay, MultiHopEntryProtocol, MultiHopExitProtocol);

        MultiHopStatusMessage = _app.MultiHopRouter.ValidateChain(chain, out string? reason)
            ? $"Valid chain: {chain.ChainId}"
            : reason ?? "Invalid chain.";
    }

    private void OnTunnelStateChanged()
    {
        TunnelState state = _app.TunnelEngine.CurrentState;
        ServerLocation? active = _app.TunnelEngine.ActiveServer;
        VpnProfile? profile = _app.TunnelEngine.ActiveProfile;

        StatusBadgeText = state.ToString();
        StatusColorKey = state switch
        {
            TunnelState.Connected => "SuccessBrush",
            TunnelState.Connecting or TunnelState.Reconnecting => "WarningBrush",
            TunnelState.KillSwitchEngaged or TunnelState.Error => "DangerBrush",
            _ => "TextSecondaryBrush"
        };

        if (active is not null && state != TunnelState.Disconnected)
        {
            ActiveLocationTitle = $"{active.City}, {active.CountryName}";
            string proto = profile?.Protocol.ToString() ?? SelectedProtocol.ToString();
            ActiveLocationSubtitle = $"{active.StateOrProvince} ({active.CountryCode}) | {proto} | {active.EndpointHost}:{active.DefaultPort}";
        }
        else
        {
            ActiveLocationTitle = "Not Connected";
            ActiveLocationSubtitle = "Select a server or click Connect Fastest";
        }

        if (state == TunnelState.Connected)
        {
            _sessionConnectedAt ??= DateTimeOffset.UtcNow;
            _ = Task.Delay(2000).ContinueWith(_ => RefreshPublicIpAsync(), TaskScheduler.Default);
        }
        else if (state is TunnelState.Disconnected or TunnelState.Error or TunnelState.KillSwitchEngaged)
        {
            _sessionConnectedAt = null;
            ConnectedDuration = "00:00:00";
            if (state == TunnelState.Disconnected)
            {
                _ = RefreshPublicIpAsync();
            }
        }

        if (!string.IsNullOrWhiteSpace(_app.TunnelEngine.LastStatusMessage))
        {
            StatusBarMessage = _app.TunnelEngine.LastStatusMessage;
        }

        OnPropertyChanged(nameof(IsTunnelActive));
        OnPropertyChanged(nameof(PrimaryConnectButtonText));
        (DisconnectCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
    }

    private void PollTelemetry()
    {
        TelemetrySample sample = _app.TunnelEngine.GetLatestTelemetry();
        double downMbps = sample.BytesReceivedPerSec * 8.0 / 1_000_000.0;
        double upMbps = sample.BytesSentPerSec * 8.0 / 1_000_000.0;

        DownloadSpeedText = $"{downMbps:0.00} Mbps";
        UploadSpeedText = $"{upMbps:0.00} Mbps";
        if (downMbps > _peakDownMbps) _peakDownMbps = downMbps;
        if (upMbps > _peakUpMbps) _peakUpMbps = upMbps;
        PeakSpeedsText = $"Peak: {_peakDownMbps:0.00} Mbps down / {_peakUpMbps:0.00} Mbps up";
        LatencyText = sample.LatencyMs > 0 ? $"{sample.LatencyMs} ms" : "-- ms";
        TotalTrafficText = $"{sample.TotalBytesReceived / 1_048_576.0:0.0} MB down / {sample.TotalBytesSent / 1_048_576.0:0.0} MB up";
        PacketLossText = $"{sample.PacketLossPercent:0.0}%";

        if (_app.TunnelEngine.CurrentState == TunnelState.Connected && _sessionConnectedAt.HasValue)
        {
            TimeSpan elapsed = DateTimeOffset.UtcNow - _sessionConnectedAt.Value;
            if (elapsed < TimeSpan.Zero)
            {
                elapsed = TimeSpan.Zero;
            }
            ConnectedDuration = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
        }
        else
        {
            ConnectedDuration = "00:00:00";
        }

        _downloadHistory.Add(downMbps);
        if (_downloadHistory.Count > MaxGraphSamples) _downloadHistory.RemoveAt(0);
        _uploadHistory.Add(upMbps);
        if (_uploadHistory.Count > MaxGraphSamples) _uploadHistory.RemoveAt(0);

        SampleTick++;

        if (_app.TunnelEngine.CurrentState == TunnelState.Connected && ++_watchdogTicks >= 10)
        {
            _watchdogTicks = 0;
            if (!_app.TunnelEngine.CheckLiveProcessesHealthy())
            {
                AddActivity("Watchdog detected unexpected tunnel exit; attempting recovery.");
                _ = _app.TunnelEngine.CheckAndRecoverWatchdogAsync();
            }
        }

        if (_app.TunnelEngine.CurrentState == TunnelState.Connected && _sessionConnectedAt.HasValue)
        {
            if (AutoRotateMinutes > 0 && (DateTimeOffset.UtcNow - _lastRotationAt).TotalMinutes >= AutoRotateMinutes)
            {
                _lastRotationAt = DateTimeOffset.UtcNow;
                AddActivity($"Auto-Rotate timer ({AutoRotateMinutes}m): rotating Tor circuit (NEWNYM).");
                _ = _app.TunnelEngine.RequestNewIdentityAsync();
            }

            if (AutoDisconnectMinutes > 0 && (DateTimeOffset.UtcNow - _sessionConnectedAt.Value).TotalMinutes >= AutoDisconnectMinutes)
            {
                AddActivity($"Session Auto-Disconnect timer ({AutoDisconnectMinutes}m) reached; disconnecting.");
                _ = DisconnectAsync();
            }
        }

        UpdatePostureScore();
    }

    private void UpdatePostureScore()
    {
        int score = LanDiscoveryService.ComputePostureScore(
            _app.Preferences,
            _app.TunnelEngine.CurrentState,
            _app.TunnelEngine.ActiveServer);
        PostureScoreText = $"{score} / 100";
        int latency = _app.TunnelEngine.ActiveServer?.LatencyMs ?? 0;
        ConnectionGradeText = LanDiscoveryService.ComputeHealthGrade(score, latency);
    }

    private void RefreshRecentConnections()
    {
        RecentConnections.Clear();
        foreach (string id in _app.Preferences.RecentServerIds.Take(5))
        {
            ServerLocation? srv = _app.ServerDirectory.AllServers.FirstOrDefault(
                s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (srv is not null)
            {
                RecentConnections.Add(srv);
            }
        }
    }

    private void ScanLocalAdapters()
    {
        LocalAdapters.Clear();
        foreach (LocalAdapterInfo adapter in _lanDiscovery.GetActiveAdapters())
        {
            LocalAdapters.Add(adapter);
        }
        AddActivity($"Scanned {LocalAdapters.Count} active local network adapter(s).");
    }

    private void ExportSelectedWireGuardConfig()
    {
        ServerLocation? target = SelectedServerRow?.Server ?? _app.TunnelEngine.ActiveServer ?? _app.ServerDirectory.GetFastestServer();
        if (target is null)
        {
            StatusBarMessage = "Select a server to generate a WireGuard .conf template.";
            return;
        }

        (string privKey, string pubKey) = _app.WireGuardManager.GenerateKeyPair();
        string pqPsk = _app.WireGuardManager.GeneratePostQuantumPresharedKey();
        var profile = new VpnProfile(
            Id: target.Id,
            Name: $"{target.CountryCode}-{target.City}",
            Protocol: VpnProtocol.WireGuard,
            EndpointHost: target.EndpointHost,
            EndpointPort: target.DefaultPort,
            PublicKey: pubKey,
            PrivateKey: privKey,
            PresharedKey: pqPsk,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: new[] { _app.Preferences.PrimaryDns },
            Mtu: _app.Preferences.WireGuardMtu,
            RawConfig: string.Empty,
            Metadata: new Dictionary<string, string>());

        string conf = _app.WireGuardManager.SerializeConfig(profile);
        string outPath = Path.Combine(_app.PathResolver.ProfilesDirectory, $"{target.Id}-wireguard.conf");
        File.WriteAllText(outPath, conf);
        RawInspectorText = conf;
        StatusBarMessage = $"Exported WireGuard .conf template to {outPath}";
        AddActivity($"Exported WireGuard .conf template for {target.City} ({target.CountryCode}).");
    }

    private void TestDnsDomain()
    {
        string domain = TestDomainInput?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(domain))
        {
            TestDomainResult = "Enter a domain name to test.";
            return;
        }

        DnsBlockDecision decision = _app.DnsPrivacyEngine.EvaluateDomain(domain, _app.Preferences);
        TestDomainResult = decision.Blocked
            ? $"BLOCKED ({decision.Category}) -> matched '{decision.MatchedRule}'"
            : $"ALLOWED ({decision.Category ?? "Clean"}) -> '{decision.Domain}'";
        AddActivity($"DNS Test '{decision.Domain}': {TestDomainResult}");
    }

    private void AddAllowDomain()
    {
        string domain = TestDomainInput?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(domain)) return;
        _app.Preferences.CustomDnsDenylist.RemoveAll(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase));
        if (!_app.Preferences.CustomDnsAllowlist.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            _app.Preferences.CustomDnsAllowlist.Add(domain);
            SavePreferencesSafe();
        }
        TestDnsDomain();
    }

    private void AddDenyDomain()
    {
        string domain = TestDomainInput?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(domain)) return;
        _app.Preferences.CustomDnsAllowlist.RemoveAll(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase));
        if (!_app.Preferences.CustomDnsDenylist.Contains(domain, StringComparer.OrdinalIgnoreCase))
        {
            _app.Preferences.CustomDnsDenylist.Add(domain);
            SavePreferencesSafe();
        }
        TestDnsDomain();
    }

    private async Task RefreshPublicIpAsync()
    {
        string? liveIp = await LeakAuditService.QueryLivePublicIpAsync();
        string resolved = !string.IsNullOrWhiteSpace(liveIp)
            ? liveIp
            : (_app.TunnelEngine.CurrentState == TunnelState.Connected && _app.TunnelEngine.ActiveServer is not null
                ? _app.TunnelEngine.ActiveServer.EndpointHost
                : "Unavailable");

        System.Windows.Application.Current?.Dispatcher.Invoke(() => ObservedPublicIp = resolved);
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable || !_app.Preferences.AutoConnectOnUntrustedWifi || IsTunnelActive)
        {
            return;
        }

        System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () =>
        {
            if (!IsTunnelActive && _app.Preferences.AutoConnectOnUntrustedWifi)
            {
                StatusBarMessage = "Network change detected; auto-connecting...";
                await ConnectFastestAsync();
            }
        });
    }

    private IEnumerable<ThemeDefinition> BuildQuickThemes()
    {
        var list = _app.ThemeRegistry.Themes.Take(12).ToList();
        ThemeDefinition active = _app.ThemeRegistry.GetThemeOrDefault(_app.Preferences.ActiveThemeId);
        if (!list.Any(t => string.Equals(t.Id, active.Id, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(active);
        }
        return list;
    }

    private void RaiseFeatureVisibilityChanged()
    {
        OnPropertyChanged(nameof(ShowProtocolSelector));
        OnPropertyChanged(nameof(ShowSpeedGraph));
        OnPropertyChanged(nameof(ShowDnsBlocker));
        OnPropertyChanged(nameof(ShowSplitTunnel));
        OnPropertyChanged(nameof(ShowCustomDns));
        OnPropertyChanged(nameof(ShowStateCityExplorer));
        OnPropertyChanged(nameof(ShowMultiHop));
        OnPropertyChanged(nameof(ShowProfileImporter));
        OnPropertyChanged(nameof(ShowLeakTester));
        OnPropertyChanged(nameof(ShowObfuscation));
        OnPropertyChanged(nameof(ShowPostQuantumPsk));
        OnPropertyChanged(nameof(ShowRawRoutingInspector));
        OnPropertyChanged(nameof(ShowSocks5Proxy));
        OnPropertyChanged(nameof(ShowMultiHopTab));
        OnPropertyChanged(nameof(ShowAdvancedTab));
    }

    private void SavePreferencesSafe()
    {
        try
        {
            _app.PreferencesStore.Save(_app.Preferences);
        }
        catch
        {
            // Ignore transient disk write errors during rapid UI toggles.
        }
    }
}
