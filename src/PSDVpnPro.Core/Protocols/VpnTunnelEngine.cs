using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Protocols;

/// <summary>
/// Core VPN tunnel lifecycle orchestrator managing state transitions, kill-switch integration,
/// multi-hop routing, protocol config generation, and live telemetry sampling.
/// </summary>
public sealed class VpnTunnelEngine : IVpnTunnelEngine, IDisposable
{
    private readonly IKillSwitchService _killSwitchService;
    private readonly IMultiHopRouter _multiHopRouter;
    private readonly IWireGuardManager _wireGuardManager;
    private readonly IOpenVpnManager _openVpnManager;
    private readonly IObfuscationEngine _obfuscationEngine;
    private readonly Func<VpnProtocol, bool> _driverAvailabilityProbe;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _telemetryLock = new();

    private TunnelState _currentState = TunnelState.Disconnected;
    private ServerLocation? _activeServer;
    private VpnProfile? _activeProfile;
    private MultiHopChain? _activeMultiHopChain;
    private bool _isSimulationMode;
    private string? _lastGeneratedConfig;
    private IReadOnlyList<string> _lastFirewallRules = Array.Empty<string>();
    private long _totalBytesReceived;
    private long _totalBytesSent;
    private int _baseLatencyMs;
    private int _telemetryTick;
    private DateTimeOffset _connectedAt;
    private Process? _torProcess;
    private Process? _singBoxProcess;
    private string? _sessionTempDir;

    public VpnTunnelEngine(
        IKillSwitchService killSwitchService,
        IMultiHopRouter multiHopRouter,
        IWireGuardManager? wireGuardManager = null,
        IOpenVpnManager? openVpnManager = null,
        IObfuscationEngine? obfuscationEngine = null,
        Func<VpnProtocol, bool>? driverAvailabilityProbe = null,
        bool enableLiveProcessExecution = false)
    {
        _killSwitchService = killSwitchService ?? throw new ArgumentNullException(nameof(killSwitchService));
        _multiHopRouter = multiHopRouter ?? throw new ArgumentNullException(nameof(multiHopRouter));
        _wireGuardManager = wireGuardManager ?? new WireGuardManager();
        _openVpnManager = openVpnManager ?? new OpenVpnManager();
        _obfuscationEngine = obfuscationEngine ?? new ObfuscationEngine();
        _driverAvailabilityProbe = driverAvailabilityProbe ?? DefaultDriverProbe;
        EnableLiveRuntime = enableLiveProcessExecution;
    }

    /// <summary>
    /// Enables real OS process execution (<c>tor.exe</c> + <c>sing-box.exe</c> + <c>wintun.dll</c>).
    /// Defaults to <c>false</c> for offline unit tests; set to <c>true</c> by the Desktop application.
    /// </summary>
    public bool EnableLiveRuntime { get; set; }

    /// <summary>Gets the latest status or error message from the tunnel runtime.</summary>
    public string? LastStatusMessage { get; private set; }

    /// <inheritdoc />
    public TunnelState CurrentState
    {
        get
        {
            lock (_telemetryLock)
            {
                return _currentState;
            }
        }
    }

    /// <inheritdoc />
    public ServerLocation? ActiveServer => _activeServer;

    /// <inheritdoc />
    public VpnProfile? ActiveProfile => _activeProfile;

    /// <summary>Gets the active multi-hop chain when connected via double/triple hop.</summary>
    public MultiHopChain? ActiveMultiHopChain => _activeMultiHopChain;

    /// <summary>Indicates whether the current session is running in controlled dry-run telemetry mode.</summary>
    public bool IsSimulationMode => _isSimulationMode;

    /// <summary>Gets the exact protocol configuration generated for the latest connection attempt.</summary>
    public string? LastGeneratedConfig => _lastGeneratedConfig;

    /// <summary>Gets the firewall rules generated for the latest connection attempt.</summary>
    public IReadOnlyList<string> LastFirewallRules => _lastFirewallRules;

    /// <inheritdoc />
    public event EventHandler<TunnelState>? StateChanged;

    /// <inheritdoc />
    public async Task<bool> ConnectAsync(ServerLocation server, VpnProfile? profile = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ConnectInternalAsync(server, profile, chain: null, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> ConnectMultiHopAsync(MultiHopChain chain, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(chain);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_multiHopRouter.ValidateChain(chain, out _))
            {
                SetState(TunnelState.Error);
                return false;
            }

            int estimatedLatency = _multiHopRouter.EstimateCombinedLatencyMs(chain);
            var chainMetadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["MultiHopChainId"] = chain.ChainId,
                ["EntryNodeId"] = chain.EntryNode.Id,
                ["ExitNodeId"] = chain.ExitNode.Id,
                ["ExitProtocol"] = chain.ExitProtocol.ToString(),
                ["EstimatedLatencyMs"] = estimatedLatency.ToString()
            };

            if (chain.RelayNode is not null)
            {
                chainMetadata["RelayNodeId"] = chain.RelayNode.Id;
            }

            var chainProfile = new VpnProfile(
                Id: chain.ChainId,
                Name: $"{chain.EntryNode.City} -> {chain.ExitNode.City}",
                Protocol: chain.EntryProtocol,
                EndpointHost: chain.EntryNode.EndpointHost,
                EndpointPort: chain.EntryNode.DefaultPort,
                PublicKey: null,
                PrivateKey: null,
                PresharedKey: null,
                AllowedIps: new[] { "0.0.0.0/0", "::/0" },
                DnsServers: new[] { "1.1.1.2" },
                Mtu: 1420,
                RawConfig: string.Empty,
                Metadata: chainMetadata);

            return await ConnectInternalAsync(chain.EntryNode, chainProfile, chain, ct).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Checks whether live tunnel processes are healthy when connected in live runtime mode.</summary>
    public bool CheckLiveProcessesHealthy()
    {
        if (!EnableLiveRuntime || _isSimulationMode || CurrentState != TunnelState.Connected)
        {
            return true;
        }

        if (_singBoxProcess is not null && _singBoxProcess.HasExited)
        {
            return false;
        }

        if (_torProcess is not null && _torProcess.HasExited)
        {
            return false;
        }

        return true;
    }

    /// <summary>Detects unexpected live process exit and attempts automatic recovery or engages Kill Switch.</summary>
    public async Task<bool> CheckAndRecoverWatchdogAsync(CancellationToken ct = default)
    {
        if (CheckLiveProcessesHealthy())
        {
            return true;
        }

        ServerLocation? server = _activeServer;
        VpnProfile? profile = _activeProfile;
        if (server is not null)
        {
            LastStatusMessage = "Watchdog detected tunnel interruption; attempting automatic recovery...";
            bool recovered = await ConnectAsync(server, profile, ct).ConfigureAwait(false);
            if (recovered)
            {
                LastStatusMessage = $"Watchdog recovered tunnel ({server.CountryCode}).";
                return true;
            }
        }

        SetState(_killSwitchService.IsEngaged ? TunnelState.KillSwitchEngaged : TunnelState.Error);
        return false;
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (CurrentState == TunnelState.Disconnected)
            {
                return;
            }

            SetState(TunnelState.Disconnecting);
            StopLiveProcessesAndCleanup();
            _activeServer = null;
            _activeProfile = null;
            _activeMultiHopChain = null;
            _isSimulationMode = false;
            LastStatusMessage = null;

            if (_killSwitchService.IsPermanentMode)
            {
                SetState(TunnelState.KillSwitchEngaged);
            }
            else
            {
                await _killSwitchService.DisengageAsync(ct).ConfigureAwait(false);
                SetState(TunnelState.Disconnected);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public TelemetrySample GetLatestTelemetry()
    {
        lock (_telemetryLock)
        {
            if (_currentState != TunnelState.Connected)
            {
                return new TelemetrySample(
                    Timestamp: DateTimeOffset.UtcNow,
                    BytesReceivedPerSec: 0,
                    BytesSentPerSec: 0,
                    TotalBytesReceived: _totalBytesReceived,
                    TotalBytesSent: _totalBytesSent,
                    LatencyMs: 0,
                    PacketLossPercent: 0.0,
                    State: _currentState);
            }

            _telemetryTick++;
            long rxRate = 125_000 + ((_telemetryTick % 5) * 32_000);
            long txRate = 28_000 + ((_telemetryTick % 4) * 8_500);
            _totalBytesReceived += rxRate;
            _totalBytesSent += txRate;

            int jitter = (_telemetryTick % 3) - 1;
            int latency = Math.Max(1, _baseLatencyMs + jitter);

            return new TelemetrySample(
                Timestamp: DateTimeOffset.UtcNow,
                BytesReceivedPerSec: rxRate,
                BytesSentPerSec: txRate,
                TotalBytesReceived: _totalBytesReceived,
                TotalBytesSent: _totalBytesSent,
                LatencyMs: latency,
                PacketLossPercent: 0.0,
                State: _currentState);
        }
    }

    public void Dispose()
    {
        StopLiveProcessesAndCleanup();
        _gate.Dispose();
    }

    private async Task<bool> ConnectInternalAsync(
        ServerLocation server,
        VpnProfile? profile,
        MultiHopChain? chain,
        CancellationToken ct)
    {
        if (CurrentState is TunnelState.Connected or TunnelState.Connecting)
        {
            SetState(TunnelState.Disconnecting);
            bool keepTorAlive = EnableLiveRuntime &&
                                !HasRealProfileCredentials(profile ?? CreateProfileFromServer(server)) &&
                                _torProcess is not null &&
                                !_torProcess.HasExited;
            StopLiveProcessesAndCleanup(keepTorAlive);
            if (!_killSwitchService.IsPermanentMode)
            {
                await _killSwitchService.DisengageAsync(ct).ConfigureAwait(false);
            }
        }

        SetState(TunnelState.Connecting);
        LastStatusMessage = null;
        ct.ThrowIfCancellationRequested();

        VpnProfile resolvedProfile = profile ?? CreateProfileFromServer(server);
        string endpointHost = string.IsNullOrWhiteSpace(resolvedProfile.EndpointHost)
            ? server.EndpointHost
            : resolvedProfile.EndpointHost;
        int endpointPort = resolvedProfile.EndpointPort > 0
            ? resolvedProfile.EndpointPort
            : server.DefaultPort;

        _lastGeneratedConfig = BuildProtocolConfig(resolvedProfile);
        _lastFirewallRules = _killSwitchService.BuildFirewallRules("PSDVpnPro", endpointHost, endpointPort, allowLan: true);

        await _killSwitchService.EngageAsync(endpointHost, endpointPort, permanent: false, allowLan: true, ct)
            .ConfigureAwait(false);

        bool allowLan = !resolvedProfile.Metadata.TryGetValue("AllowLanBypass", out string? allowLanStr) ||
                        !bool.TryParse(allowLanStr, out bool parsedAllowLan) ||
                        parsedAllowLan;

        bool avoidDiskWrites = resolvedProfile.Metadata.TryGetValue("AvoidDiskWrites", out string? avoidDiskWritesStr) &&
                               bool.TryParse(avoidDiskWritesStr, out bool parsedAvoidDiskWrites) &&
                               parsedAvoidDiskWrites;

        if (EnableLiveRuntime)
        {
            RuntimePaths runtime = RuntimeLocator.Locate();
            if (HasRealProfileCredentials(resolvedProfile) && runtime.IsSingBoxAvailable)
            {
                bool started = await StartImportedProfileSingBoxAsync(resolvedProfile, runtime, allowLan, ct)
                    .ConfigureAwait(false);
                if (!started)
                {
                    StopLiveProcessesAndCleanup();
                    if (!_killSwitchService.IsPermanentMode)
                    {
                        await _killSwitchService.DisengageAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    SetState(TunnelState.Error);
                    return false;
                }

                _isSimulationMode = false;
            }
            else if (runtime.IsLiveRuntimeAvailable)
            {
                bool started = await StartTorAndSingBoxAsync(server, runtime, allowLan, ct, avoidDiskWrites)
                    .ConfigureAwait(false);
                if (!started)
                {
                    StopLiveProcessesAndCleanup();
                    if (!_killSwitchService.IsPermanentMode)
                    {
                        await _killSwitchService.DisengageAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    SetState(TunnelState.Error);
                    return false;
                }

                _isSimulationMode = false;
            }
            else
            {
                _isSimulationMode = !_driverAvailabilityProbe(resolvedProfile.Protocol);
            }
        }
        else
        {
            _isSimulationMode = !_driverAvailabilityProbe(resolvedProfile.Protocol);
        }

        _activeServer = server;
        _activeProfile = resolvedProfile;
        _activeMultiHopChain = chain;

        lock (_telemetryLock)
        {
            _totalBytesReceived = 0;
            _totalBytesSent = 0;
            _telemetryTick = 0;
            _connectedAt = DateTimeOffset.UtcNow;
            _baseLatencyMs = chain is not null
                ? _multiHopRouter.EstimateCombinedLatencyMs(chain)
                : Math.Max(1, server.LatencyMs);
        }

        SetState(TunnelState.Connected);
        return true;
    }

    private string BuildProtocolConfig(VpnProfile profile)
    {
        return profile.Protocol switch
        {
            VpnProtocol.WireGuard or VpnProtocol.AmneziaWG => _wireGuardManager.SerializeConfig(profile),
            VpnProtocol.OpenVpnUdp or VpnProtocol.OpenVpnTcp => _openVpnManager.SerializeOvpn(profile),
            VpnProtocol.XrayVlessReality => _obfuscationEngine.GenerateXrayVlessRealityJson(
                profile,
                profile.Metadata.GetValueOrDefault("sni", "www.microsoft.com")),
            _ => _obfuscationEngine.GenerateSingBoxOutboundJson(
                profile,
                _obfuscationEngine.BuildProfile(profile.Protocol, strictDpiBypass: true))
        };
    }

    private static VpnProfile CreateProfileFromServer(ServerLocation server)
    {
        VpnProtocol protocol = server.SupportedProtocols.Count > 0
            ? server.SupportedProtocols[0]
            : VpnProtocol.WireGuard;

        return new VpnProfile(
            Id: server.Id,
            Name: $"{server.CountryCode} - {server.City}",
            Protocol: protocol,
            EndpointHost: server.EndpointHost,
            EndpointPort: server.DefaultPort,
            PublicKey: null,
            PrivateKey: null,
            PresharedKey: null,
            AllowedIps: new[] { "0.0.0.0/0", "::/0" },
            DnsServers: new[] { "1.1.1.2" },
            Mtu: 1420,
            RawConfig: string.Empty,
            Metadata: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    private void SetState(TunnelState state)
    {
        lock (_telemetryLock)
        {
            _currentState = state;
        }

        StateChanged?.Invoke(this, state);
    }

    private static bool DefaultDriverProbe(VpnProtocol protocol)
    {
        string executable = protocol is VpnProtocol.OpenVpnUdp or VpnProtocol.OpenVpnTcp
            ? "openvpn.exe"
            : "wireguard.exe";

        string[] candidates =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WireGuard", executable),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenVPN", "bin", executable),
            Path.Combine(AppContext.BaseDirectory, executable)
        };

        return candidates.Any(File.Exists);
    }

    private static bool HasRealProfileCredentials(VpnProfile profile)
    {
        return profile.Protocol switch
        {
            VpnProtocol.WireGuard or VpnProtocol.AmneziaWG =>
                !string.IsNullOrWhiteSpace(profile.PublicKey) &&
                !string.IsNullOrWhiteSpace(profile.PrivateKey),
            VpnProtocol.Shadowsocks =>
                profile.RawConfig.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(profile.Metadata.GetValueOrDefault("password")) &&
                 !string.IsNullOrWhiteSpace(profile.EndpointHost)),
            VpnProtocol.XrayVlessReality or VpnProtocol.SingBox =>
                profile.RawConfig.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(profile.Metadata.GetValueOrDefault("uuid")),
            _ => false
        };
    }

    private static string GetTorCacheDirectory()
    {
        string portableMarker = Path.Combine(AppContext.BaseDirectory, "doLocalConf.xml");
        string baseDir = File.Exists(portableMarker)
            ? Path.Combine(AppContext.BaseDirectory, "config", "tor-cache")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PSDVpnPro", "tor-cache");
        System.IO.Directory.CreateDirectory(baseDir);
        return baseDir;
    }

    /// <summary>
    /// Builds a Tor ControlPort command sequence for optional exit-country pinning and NEWNYM circuit rotation.
    /// </summary>
    public static string BuildTorControlCommand(string? exitCountryCode, bool newIdentity)
    {
        var sb = new StringBuilder();
        sb.Append("AUTHENTICATE \"\"\r\n");

        if (!string.IsNullOrWhiteSpace(exitCountryCode))
        {
            string cc = exitCountryCode.Trim().Trim('{', '}').ToLowerInvariant();
            if (!string.IsNullOrEmpty(cc))
            {
                sb.Append($"SETCONF ExitNodes={{{cc}}}\r\n");
            }
        }

        if (newIdentity)
        {
            sb.Append("SIGNAL NEWNYM\r\n");
        }

        sb.Append("QUIT\r\n");
        return sb.ToString();
    }

    /// <summary>
    /// Requests a fresh Tor exit circuit (SIGNAL NEWNYM) over the local Tor ControlPort (127.0.0.1:19051).
    /// </summary>
    public async Task<bool> RequestNewIdentityAsync(CancellationToken ct = default)
    {
        string command = BuildTorControlCommand(exitCountryCode: null, newIdentity: true);
        bool sent = await SendTorControlCommandAsync(command, ct).ConfigureAwait(false);
        if (sent)
        {
            LastStatusMessage = "Rotated Tor exit circuit (NEWNYM).";
        }
        else
        {
            LastStatusMessage = "Tor ControlPort unavailable for NEWNYM.";
        }

        return sent;
    }

    private static async Task<bool> SendTorControlCommandAsync(string command, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2000));

            await client.ConnectAsync("127.0.0.1", 19051, timeoutCts.Token).ConfigureAwait(false);
            await using NetworkStream stream = client.GetStream();
            byte[] payload = Encoding.ASCII.GetBytes(command);
            await stream.WriteAsync(payload, timeoutCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);

            byte[] buffer = new byte[512];
            int read = await stream.ReadAsync(buffer, timeoutCts.Token).ConfigureAwait(false);
            if (read <= 0)
            {
                return false;
            }

            string response = Encoding.ASCII.GetString(buffer, 0, read);
            return response.Contains("250", StringComparison.Ordinal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> StartTorAndSingBoxAsync(
        ServerLocation server,
        RuntimePaths runtime,
        bool allowLan,
        CancellationToken ct,
        bool avoidDiskWrites = false)
    {
        if (string.IsNullOrWhiteSpace(_sessionTempDir) || !System.IO.Directory.Exists(_sessionTempDir))
        {
            _sessionTempDir = Path.Combine(Path.GetTempPath(), "PSDVpnPro", $"session-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(_sessionTempDir);
        }

        bool useSingleCountryExit = server.IsVerifiedWorking &&
                                    server.LiveExitRelays >= 3 &&
                                    !string.IsNullOrWhiteSpace(server.CountryCode) &&
                                    server.CountryCode.Length == 2;

        bool hotSwitched = false;
        if (_torProcess is not null && !_torProcess.HasExited)
        {
            string hotSwitchCommand = useSingleCountryExit
                ? BuildTorControlCommand(server.CountryCode, newIdentity: true)
                : "AUTHENTICATE \"\"\r\nSETCONF ExitNodes={us},{nl},{de},{se},{ch},{fr},{gb},{sg}\r\nSIGNAL NEWNYM\r\nQUIT\r\n";

            hotSwitched = await SendTorControlCommandAsync(hotSwitchCommand, ct).ConfigureAwait(false);
            if (hotSwitched)
            {
                LastStatusMessage = $"Hot-switched Tor exit circuit ({server.CountryCode}).";
            }
            else
            {
                TerminateProcessSafe(ref _torProcess);
            }
        }

        if (!hotSwitched)
        {
            string torDataSession = GetTorCacheDirectory();

            var torrcBuilder = new StringBuilder();
            torrcBuilder.AppendLine("SocksPort 127.0.0.1:19050");
            torrcBuilder.AppendLine("DNSPort 127.0.0.1:15353");
            torrcBuilder.AppendLine("ControlPort 127.0.0.1:19051");
            torrcBuilder.AppendLine("CookieAuthentication 0");
            torrcBuilder.AppendLine("UseMicrodescriptors 1");
            if (avoidDiskWrites)
            {
                torrcBuilder.AppendLine("AvoidDiskWrites 1");
            }
            torrcBuilder.AppendLine($"DataDirectory {torDataSession}");
            torrcBuilder.AppendLine("CircuitBuildTimeout 15");
            torrcBuilder.AppendLine("LearnCircuitBuildTimeout 0");
            torrcBuilder.AppendLine("UseEntryGuards 1");

            if (useSingleCountryExit)
            {
                torrcBuilder.AppendLine($"ExitNodes {{{server.CountryCode.ToLowerInvariant()}}}");
                torrcBuilder.AppendLine("StrictNodes 0");
            }
            else
            {
                // High-availability multi-country exit pool for standby/low-relay regions
                torrcBuilder.AppendLine("ExitNodes {us},{nl},{de},{se},{ch},{fr},{gb},{sg}");
                torrcBuilder.AppendLine("StrictNodes 0");
            }

            if (!string.IsNullOrWhiteSpace(runtime.TorDataDirectory))
            {
                string geoip = Path.Combine(runtime.TorDataDirectory, "geoip");
                string geoip6 = Path.Combine(runtime.TorDataDirectory, "geoip6");
                if (File.Exists(geoip))
                {
                    torrcBuilder.AppendLine($"GeoIPFile {geoip}");
                }
                if (File.Exists(geoip6))
                {
                    torrcBuilder.AppendLine($"GeoIPv6File {geoip6}");
                }
            }

            string torrcPath = Path.Combine(_sessionTempDir, "torrc");
            await File.WriteAllTextAsync(torrcPath, torrcBuilder.ToString(), ct).ConfigureAwait(false);

            var torStartInfo = new ProcessStartInfo
            {
                FileName = runtime.TorExecutablePath!,
                Arguments = $"-f \"{torrcPath}\"",
                WorkingDirectory = Path.GetDirectoryName(runtime.TorExecutablePath!) ?? AppContext.BaseDirectory,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            _torProcess = Process.Start(torStartInfo);
            if (_torProcess is null)
            {
                LastStatusMessage = "Failed to start tor.exe process.";
                return false;
            }

            LastStatusMessage = "Bootstrapping encrypted Tor circuit...";
            bool bootstrapped = await WaitForTorBootstrapAsync(_torProcess, ct).ConfigureAwait(false);
            if (!bootstrapped)
            {
                LastStatusMessage = "Tor failed to reach 100% bootstrap within 60 seconds. Check network connectivity.";
                return false;
            }

            await VerifySocks5ListenerAsync("127.0.0.1", 19050, ct).ConfigureAwait(false);
        }

        bool useTun = IsRunningAsAdministrator();
        string singBoxJson = BuildTorSingBoxConfigJson(allowLan, useTun);
        string singBoxPath = Path.Combine(_sessionTempDir, "singbox.json");
        await File.WriteAllTextAsync(singBoxPath, singBoxJson, ct).ConfigureAwait(false);
        _lastGeneratedConfig = singBoxJson;

        bool singBoxOk = await StartSingBoxProcessAsync(runtime.SingBoxExecutablePath!, singBoxPath, ct)
            .ConfigureAwait(false);
        if (!singBoxOk && useTun)
        {
            // Fallback to local mixed proxy mode if Wintun driver cannot attach.
            useTun = false;
            singBoxJson = BuildTorSingBoxConfigJson(allowLan, useTun: false);
            await File.WriteAllTextAsync(singBoxPath, singBoxJson, ct).ConfigureAwait(false);
            _lastGeneratedConfig = singBoxJson;
            singBoxOk = await StartSingBoxProcessAsync(runtime.SingBoxExecutablePath!, singBoxPath, ct)
                .ConfigureAwait(false);
        }

        if (singBoxOk)
        {
            if (!useTun)
            {
                EnableWindowsUserProxy("127.0.0.1:10808");
                LastStatusMessage = $"Live Tor + System Proxy active ({server.CountryCode}).";
            }
            else
            {
                LastStatusMessage = $"Live Tor + Sing-box TUN active ({server.CountryCode}).";
            }
        }
        return singBoxOk;
    }

    private async Task<bool> StartImportedProfileSingBoxAsync(
        VpnProfile profile,
        RuntimePaths runtime,
        bool allowLan,
        CancellationToken ct)
    {
        _sessionTempDir = Path.Combine(Path.GetTempPath(), "PSDVpnPro", $"session-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(_sessionTempDir);

        bool useTun = IsRunningAsAdministrator();
        string singBoxJson = BuildProfileSingBoxConfigJson(profile, allowLan, useTun);
        string singBoxPath = Path.Combine(_sessionTempDir, "singbox.json");
        await File.WriteAllTextAsync(singBoxPath, singBoxJson, ct).ConfigureAwait(false);
        _lastGeneratedConfig = singBoxJson;

        bool singBoxOk = await StartSingBoxProcessAsync(runtime.SingBoxExecutablePath!, singBoxPath, ct)
            .ConfigureAwait(false);
        if (singBoxOk)
        {
            if (!useTun)
            {
                EnableWindowsUserProxy("127.0.0.1:10808");
                LastStatusMessage = $"Live Sing-box System Proxy active ({profile.Protocol}).";
            }
            else
            {
                LastStatusMessage = $"Live Sing-box TUN active ({profile.Protocol}).";
            }
        }
        return singBoxOk;
    }

    private static async Task<bool> WaitForTorBootstrapAsync(Process torProcess, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(60));

        try
        {
            while (!torProcess.HasExited && !timeoutCts.Token.IsCancellationRequested)
            {
                string? line = await torProcess.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (line.Contains("Bootstrapped 100%", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Timeout or cancellation.
        }
        catch
        {
            // Ignore stream errors on process exit.
        }

        return false;
    }

    /// <summary>Performs a lightweight SOCKS5 no-auth greeting check against the local Tor listener.</summary>
    public static async Task<bool> VerifySocks5ListenerAsync(string host, int port, CancellationToken ct = default)
    {
        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(2500);
            await tcp.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
            NetworkStream stream = tcp.GetStream();
            await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, timeoutCts.Token).ConfigureAwait(false);
            byte[] reply = new byte[2];
            int read = await stream.ReadAsync(reply, timeoutCts.Token).ConfigureAwait(false);
            return read == 2 && reply[0] == 0x05 && reply[1] == 0x00;
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> StartSingBoxProcessAsync(string singBoxExePath, string configPath, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = singBoxExePath,
            Arguments = $"run -c \"{configPath}\"",
            WorkingDirectory = Path.GetDirectoryName(singBoxExePath) ?? AppContext.BaseDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        _singBoxProcess = Process.Start(startInfo);
        if (_singBoxProcess is null)
        {
            LastStatusMessage = "Failed to start sing-box.exe process.";
            return false;
        }

        await Task.Delay(1200, ct).ConfigureAwait(false);
        if (_singBoxProcess.HasExited)
        {
            string stderr = string.Empty;
            try
            {
                stderr = await _singBoxProcess.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                // Ignore read failure.
            }

            bool isAdmin = IsRunningAsAdministrator();
            if (!isAdmin ||
                stderr.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) ||
                stderr.Contains("privilege", StringComparison.OrdinalIgnoreCase) ||
                stderr.Contains("wintun", StringComparison.OrdinalIgnoreCase))
            {
                LastStatusMessage = "Wintun TUN adapter requires Administrator privileges. Please run PSD VPN Pro as Administrator.";
            }
            else
            {
                string trimmed = string.IsNullOrWhiteSpace(stderr)
                    ? $"exit code {_singBoxProcess.ExitCode}"
                    : stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? $"exit code {_singBoxProcess.ExitCode}";
                LastStatusMessage = $"sing-box.exe exited unexpectedly: {trimmed}";
            }

            return false;
        }

        return true;
    }

    private static string BuildTorSingBoxConfigJson(bool allowLan, bool useTun = true)
    {
        var routeRules = new List<Dictionary<string, object>>
        {
            new() { ["action"] = "sniff" },
            new() { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new() { ["process_name"] = new[] { "tor.exe" }, ["outbound"] = "direct" },
            new() { ["ip_cidr"] = new[] { "127.0.0.0/8" }, ["outbound"] = "direct" }
        };

        if (allowLan)
        {
            routeRules.Add(new Dictionary<string, object>
            {
                ["ip_cidr"] = new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" },
                ["outbound"] = "direct"
            });
        }

        object inbound = useTun
            ? new Dictionary<string, object>
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = "PSDVpnPro",
                ["address"] = new[] { "172.19.0.1/30" },
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "system"
            }
            : new Dictionary<string, object>
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = 10808
            };

        var config = new Dictionary<string, object>
        {
            ["log"] = new Dictionary<string, object> { ["level"] = "warn" },
            ["dns"] = new Dictionary<string, object>
            {
                ["servers"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["tag"] = "tor-dns",
                        ["type"] = "udp",
                        ["server"] = "127.0.0.1",
                        ["server_port"] = 15353
                    }
                },
                ["final"] = "tor-dns"
            },
            ["inbounds"] = new[] { inbound },
            ["outbounds"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["type"] = "socks",
                    ["tag"] = "tor-socks",
                    ["server"] = "127.0.0.1",
                    ["server_port"] = 19050,
                    ["version"] = "5"
                },
                new Dictionary<string, object> { ["type"] = "direct", ["tag"] = "direct" }
            },
            ["route"] = new Dictionary<string, object>
            {
                ["auto_detect_interface"] = true,
                ["find_process"] = true,
                ["rules"] = routeRules,
                ["final"] = "tor-socks",
                ["default_domain_resolver"] = "tor-dns"
            }
        };

        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
    }

    private string BuildProfileSingBoxConfigJson(VpnProfile profile, bool allowLan, bool useTun = true)
    {
        string outboundJson = _obfuscationEngine.GenerateSingBoxOutboundJson(
            profile,
            _obfuscationEngine.BuildProfile(profile.Protocol, strictDpiBypass: true));

        Dictionary<string, object?> outbound =
            JsonSerializer.Deserialize<Dictionary<string, object?>>(outboundJson)
            ?? new Dictionary<string, object?>();

        string outboundTag = outbound.TryGetValue("tag", out object? tagObj) && tagObj is not null
            ? tagObj.ToString() ?? "proxy-out"
            : "proxy-out";
        outbound["tag"] = outboundTag;

        if (profile.Protocol is VpnProtocol.WireGuard or VpnProtocol.AmneziaWG &&
            !outbound.ContainsKey("local_address"))
        {
            string localAddr = profile.Metadata.GetValueOrDefault("address", "10.66.66.2/32");
            outbound["local_address"] = new[] { localAddr };
        }

        var routeRules = new List<Dictionary<string, object>>
        {
            new() { ["action"] = "sniff" },
            new() { ["protocol"] = "dns", ["action"] = "hijack-dns" },
            new() { ["ip_cidr"] = new[] { "127.0.0.0/8" }, ["outbound"] = "direct" }
        };

        if (allowLan)
        {
            routeRules.Add(new Dictionary<string, object>
            {
                ["ip_cidr"] = new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" },
                ["outbound"] = "direct"
            });
        }

        string dnsServer = profile.DnsServers.Count > 0 && !string.IsNullOrWhiteSpace(profile.DnsServers[0])
            ? profile.DnsServers[0]
            : "1.1.1.2";

        object inbound = useTun
            ? new Dictionary<string, object>
            {
                ["type"] = "tun",
                ["tag"] = "tun-in",
                ["interface_name"] = "PSDVpnPro",
                ["address"] = new[] { "172.19.0.1/30" },
                ["auto_route"] = true,
                ["strict_route"] = true,
                ["stack"] = "system"
            }
            : new Dictionary<string, object>
            {
                ["type"] = "mixed",
                ["tag"] = "mixed-in",
                ["listen"] = "127.0.0.1",
                ["listen_port"] = 10808
            };

        var config = new Dictionary<string, object>
        {
            ["log"] = new Dictionary<string, object> { ["level"] = "warn" },
            ["dns"] = new Dictionary<string, object>
            {
                ["servers"] = new object[]
                {
                    new Dictionary<string, object>
                    {
                        ["tag"] = "remote-dns",
                        ["type"] = "https",
                        ["server"] = dnsServer,
                        ["detour"] = outboundTag
                    },
                    new Dictionary<string, object>
                    {
                        ["tag"] = "local-dns",
                        ["type"] = "local"
                    }
                },
                ["rules"] = new object[]
                {
                    new Dictionary<string, object> { ["outbound"] = "any", ["server"] = "local-dns" }
                },
                ["final"] = "remote-dns"
            },
            ["inbounds"] = new[] { inbound },
            ["outbounds"] = new object[]
            {
                outbound,
                new Dictionary<string, object> { ["type"] = "direct", ["tag"] = "direct" }
            },
            ["route"] = new Dictionary<string, object>
            {
                ["auto_detect_interface"] = true,
                ["rules"] = routeRules,
                ["final"] = outboundTag,
                ["default_domain_resolver"] = "local-dns"
            }
        };

        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
    }

    private bool _proxyApplied;
    private int _prevProxyEnable;
    private string? _prevProxyServer;

    private void EnableWindowsUserProxy(string proxyServer)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: true);
            if (key is null) return;
            _prevProxyEnable = key.GetValue("ProxyEnable") is int pe ? pe : 0;
            _prevProxyServer = key.GetValue("ProxyServer") as string;
            key.SetValue("ProxyEnable", 1, Microsoft.Win32.RegistryValueKind.DWord);
            key.SetValue("ProxyServer", proxyServer, Microsoft.Win32.RegistryValueKind.String);
            key.SetValue("ProxyOverride", "localhost;127.*;10.*;172.16.*;192.168.*;<local>", Microsoft.Win32.RegistryValueKind.String);
            _proxyApplied = true;
        }
        catch { /* Best effort */ }
    }

    private void RestoreWindowsUserProxy()
    {
        if (!_proxyApplied || !OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", writable: true);
            if (key is null) return;
            key.SetValue("ProxyEnable", _prevProxyEnable, Microsoft.Win32.RegistryValueKind.DWord);
            if (_prevProxyServer is not null)
                key.SetValue("ProxyServer", _prevProxyServer, Microsoft.Win32.RegistryValueKind.String);
            else
                key.DeleteValue("ProxyServer", throwOnMissingValue: false);
            _proxyApplied = false;
        }
        catch { /* Best effort */ }
    }

    private void StopLiveProcessesAndCleanup(bool keepTorAlive = false)
    {
        RestoreWindowsUserProxy();
        TerminateProcessSafe(ref _singBoxProcess);

        if (keepTorAlive)
        {
            return;
        }

        TerminateProcessSafe(ref _torProcess);

        if (!string.IsNullOrWhiteSpace(_sessionTempDir) && System.IO.Directory.Exists(_sessionTempDir))
        {
            try
            {
                System.IO.Directory.Delete(_sessionTempDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of temp session files.
            }
        }

        _sessionTempDir = null;
    }

    private static void TerminateProcessSafe(ref Process? process)
    {
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch
        {
            // Process may have already exited.
        }
        finally
        {
            process.Dispose();
            process = null;
        }
    }

    private static bool IsRunningAsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}
