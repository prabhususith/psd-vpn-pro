using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PSDVpnPro.Core.Interfaces;
using PSDVpnPro.Core.Models;

namespace PSDVpnPro.Core.Config;

/// <summary>
/// Loads and persists <see cref="VpnPreferences"/> as indented JSON,
/// or keeps them strictly in memory when <see cref="VpnPreferences.EphemeralRamOnlyMode"/> is enabled.
/// </summary>
public sealed class PreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IPortablePathResolver _pathResolver;
    private VpnPreferences? _inMemoryPreferences;

    /// <summary>Initializes a new preferences store bound to the given path resolver.</summary>
    public PreferencesStore(IPortablePathResolver pathResolver)
    {
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
    }

    /// <summary>Loads preferences from memory (if ephemeral mode is active) or disk, returning defaults if absent.</summary>
    public VpnPreferences Load()
    {
        if (_inMemoryPreferences is not null)
        {
            return _inMemoryPreferences;
        }

        if (!File.Exists(_pathResolver.PreferencesFilePath))
        {
            return new VpnPreferences();
        }

        try
        {
            string json = File.ReadAllText(_pathResolver.PreferencesFilePath);
            return DeserializeOrDefault(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new VpnPreferences();
        }
    }

    /// <summary>Asynchronously loads preferences from memory or disk, returning defaults if absent.</summary>
    public async Task<VpnPreferences> LoadAsync(CancellationToken ct = default)
    {
        if (_inMemoryPreferences is not null)
        {
            return _inMemoryPreferences;
        }

        if (!File.Exists(_pathResolver.PreferencesFilePath))
        {
            return new VpnPreferences();
        }

        try
        {
            string json = await File.ReadAllTextAsync(_pathResolver.PreferencesFilePath, ct).ConfigureAwait(false);
            return DeserializeOrDefault(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new VpnPreferences();
        }
    }

    /// <summary>Saves preferences to disk, or holds them in RAM only when EphemeralRamOnlyMode is true.</summary>
    public void Save(VpnPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        if (preferences.EphemeralRamOnlyMode)
        {
            _inMemoryPreferences = preferences;
            return;
        }

        _inMemoryPreferences = null;
        string json = Serialize(preferences);
        EnsureParentDirectory();
        File.WriteAllText(_pathResolver.PreferencesFilePath, json);
    }

    /// <summary>Asynchronously saves preferences to disk, or holds them in RAM only when EphemeralRamOnlyMode is true.</summary>
    public async Task SaveAsync(VpnPreferences preferences, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        if (preferences.EphemeralRamOnlyMode)
        {
            _inMemoryPreferences = preferences;
            return;
        }

        _inMemoryPreferences = null;
        string json = Serialize(preferences);
        EnsureParentDirectory();
        await File.WriteAllTextAsync(_pathResolver.PreferencesFilePath, json, ct).ConfigureAwait(false);
    }

    private void EnsureParentDirectory()
    {
        string? directory = Path.GetDirectoryName(_pathResolver.PreferencesFilePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            System.IO.Directory.CreateDirectory(directory);
        }
    }

    private static string Serialize(VpnPreferences preferences) =>
        JsonSerializer.Serialize(preferences, JsonOptions);

    private static VpnPreferences DeserializeOrDefault(string json) =>
        string.IsNullOrWhiteSpace(json)
            ? new VpnPreferences()
            : JsonSerializer.Deserialize<VpnPreferences>(json, JsonOptions) ?? new VpnPreferences();
}
