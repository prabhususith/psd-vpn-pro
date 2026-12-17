using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Desktop.ViewModels;

/// <summary>Display wrapper around <see cref="ServerLocation"/> with observable favorite state.</summary>
public sealed class ServerRowViewModel : ObservableObject
{
    private bool _isFavorite;
    private int _latencyMs;

    public ServerRowViewModel(ServerLocation server, bool isFavorite)
    {
        Server = server;
        _isFavorite = isFavorite;
        _latencyMs = server.LatencyMs;
        ProtocolsSummary = string.Join(", ", server.SupportedProtocols);
        CapabilitiesSummary = BuildCapabilitiesSummary(server);
    }

    public ServerLocation Server { get; }

    public string Id => Server.Id;
    public string CountryCode => Server.CountryCode;
    public string CountryName => Server.CountryName;
    public string Region => Server.Region;
    public string StateOrProvince => Server.StateOrProvince;
    public string City => Server.City;
    public int LatencyMs
    {
        get => _latencyMs;
        set => SetProperty(ref _latencyMs, value);
    }
    public int LoadPercent => Server.LoadPercent;
    public string EndpointHost => Server.EndpointHost;
    public int DefaultPort => Server.DefaultPort;
    public string ProtocolsSummary { get; }
    public string CapabilitiesSummary { get; }
    public bool IsVerifiedWorking => Server.IsVerifiedWorking;
    public int LiveExitRelays => Server.LiveExitRelays;
    public string StatusText => Server.IsVerifiedWorking
        ? $"Working ({Server.LiveExitRelays} exits)"
        : "Standby";

    public bool IsFavorite
    {
        get => _isFavorite;
        set => SetProperty(ref _isFavorite, value);
    }

    private static string BuildCapabilitiesSummary(ServerLocation s)
    {
        var tags = new System.Collections.Generic.List<string>(4);
        if (s.SupportsMultiHop) tags.Add("MultiHop");
        if (s.SupportsStreaming) tags.Add("Stream");
        if (s.SupportsP2P) tags.Add("P2P");
        if (s.SupportsTorOverVpn) tags.Add("Tor");
        return tags.Count == 0 ? "Standard" : string.Join(" | ", tags);
    }
}
