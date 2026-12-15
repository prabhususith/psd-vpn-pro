using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using PSDVpnPro.Core.Config;
using PSDVpnPro.Core.Directory;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;
using PSDVpnPro.Core.Protocols;
using PSDVpnPro.Core.Routing;
using PSDVpnPro.Core.Security;
using PSDVpnPro.Core.Themes;
using PSDVpnPro.Desktop.Services;
using PSDVpnPro.Desktop.ViewModels;
using PSDVpnPro.Desktop.Views;

namespace PSDVpnPro.Desktop;

/// <summary>
/// Application entry point initializing Portable Mode, Core services, themes, and MainWindow.
/// </summary>
public partial class App : Application
{
    public PortablePathResolver PathResolver { get; private set; } = null!;
    public PreferencesStore PreferencesStore { get; private set; } = null!;
    public VpnPreferences Preferences { get; private set; } = null!;
    public IServerDirectoryService ServerDirectory { get; private set; } = null!;
    public IDnsPrivacyEngine DnsPrivacyEngine { get; private set; } = null!;
    public IThemeRegistry ThemeRegistry { get; private set; } = null!;
    public IExperienceModeService ExperienceModeService { get; private set; } = null!;
    public IKillSwitchService KillSwitchService { get; private set; } = null!;
    public ISplitTunnelService SplitTunnelService { get; private set; } = null!;
    public IMultiHopRouter MultiHopRouter { get; private set; } = null!;
    public ILeakAuditService LeakAuditService { get; private set; } = null!;
    public IWireGuardManager WireGuardManager { get; private set; } = null!;
    public IOpenVpnManager OpenVpnManager { get; private set; } = null!;
    public IObfuscationEngine ObfuscationEngine { get; private set; } = null!;
    public IProfileImporter ProfileImporter { get; private set; } = null!;
    public VpnTunnelEngine TunnelEngine { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        PathResolver = new PortablePathResolver(e.Args, AppContext.BaseDirectory);
        PathResolver.EnsureDirectoriesExist();

        PreferencesStore = new PreferencesStore(PathResolver);
        Preferences = await PreferencesStore.LoadAsync();

        ExperienceModeService = new ExperienceModeService
        {
            CurrentMode = Preferences.ExperienceMode
        };

        ServerDirectory = new ServerDirectoryService();
        DnsPrivacyEngine = new DnsPrivacyEngine();
        ThemeRegistry = new ThemeRegistry();

        KillSwitchService = new KillSwitchService();
        SplitTunnelService = new SplitTunnelService();
        MultiHopRouter = new MultiHopRouter();
        WireGuardManager = new WireGuardManager();
        OpenVpnManager = new OpenVpnManager();
        ObfuscationEngine = new ObfuscationEngine();
        ProfileImporter = new ProfileImporter(WireGuardManager, OpenVpnManager);
        LeakAuditService = new LeakAuditService(KillSwitchService, DnsPrivacyEngine);
        TunnelEngine = new VpnTunnelEngine(
            KillSwitchService,
            MultiHopRouter,
            WireGuardManager,
            OpenVpnManager,
            ObfuscationEngine)
        {
            EnableLiveRuntime = true
        };

        string blocklistsDir = ResolveBlocklistDirectory(PathResolver.BlocklistsDirectory);

        await Task.WhenAll(
            ServerDirectory.LoadAsync(string.Empty),
            ThemeRegistry.LoadAsync(),
            DnsPrivacyEngine.LoadBlocklistsAsync(blocklistsDir));

        ThemeDefinition activeTheme = ThemeRegistry.GetThemeOrDefault(Preferences.ActiveThemeId);
        ThemeApplicationHelper.ApplyTheme(activeTheme);

        var mainVm = new MainViewModel(this);
        var mainWindow = new MainWindow(mainVm);
        MainWindow = mainWindow;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (PreferencesStore is not null && Preferences is not null)
            {
                PreferencesStore.Save(Preferences);
            }
        }
        catch
        {
            // Avoid blocking application exit on disk save error.
        }

        TunnelEngine?.Dispose();
        base.OnExit(e);
    }

    private static string ResolveBlocklistDirectory(string configuredBlocklistDir)
    {
        if (Directory.Exists(configuredBlocklistDir) &&
            Directory.EnumerateFiles(configuredBlocklistDir, "*.json").Any())
        {
            return configuredBlocklistDir;
        }

        string? current = AppContext.BaseDirectory;
        for (int depth = 0; depth < 7 && !string.IsNullOrEmpty(current); depth++)
        {
            string candidate = Path.Combine(current, "shared", "blocklists");
            if (Directory.Exists(candidate) &&
                Directory.EnumerateFiles(candidate, "*.json").Any())
            {
                return candidate;
            }

            current = Directory.GetParent(current)?.FullName;
        }

        return configuredBlocklistDir;
    }
}
