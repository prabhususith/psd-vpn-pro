using System;
using System.IO;
using System.Linq;
using PSDVpnPro.Core.Interfaces;

namespace PSDVpnPro.Core.Config;

/// <summary>
/// Resolves application data paths for Portable Mode (doLocalConf.xml or --portable)
/// and Standard Mode (AppData\Roaming\PSD Technologies\PSDVpnPro).
/// </summary>
public sealed class PortablePathResolver : IPortablePathResolver
{
    private const string PortableMarkerFileName = "doLocalConf.xml";
    private const string PortableFlag = "--portable";

    /// <summary>Initializes a new path resolver using CLI arguments and an optional base directory.</summary>
    public PortablePathResolver(string[]? args = null, string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : Path.GetFullPath(baseDirectory);

        bool hasFlag = args is not null &&
            args.Any(a => string.Equals(a, PortableFlag, StringComparison.OrdinalIgnoreCase));
        bool hasMarker = File.Exists(Path.Combine(BaseDirectory, PortableMarkerFileName));

        IsPortableMode = hasFlag || hasMarker;

        ConfigDirectory = IsPortableMode
            ? Path.Combine(BaseDirectory, "config")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PSD Technologies",
                "PSDVpnPro");

        ProfilesDirectory = Path.Combine(ConfigDirectory, "profiles");
        LogsDirectory = Path.Combine(ConfigDirectory, "logs");
        BlocklistsDirectory = Path.Combine(ConfigDirectory, "blocklists");
        ThemesDirectory = Path.Combine(ConfigDirectory, "themes");
        PreferencesFilePath = Path.Combine(ConfigDirectory, "preferences.json");

        if (IsPortableMode)
        {
            EnsureDirectoriesExist();
        }
    }

    /// <inheritdoc />
    public bool IsPortableMode { get; }

    /// <inheritdoc />
    public string BaseDirectory { get; }

    /// <inheritdoc />
    public string ConfigDirectory { get; }

    /// <inheritdoc />
    public string ProfilesDirectory { get; }

    /// <inheritdoc />
    public string LogsDirectory { get; }

    /// <inheritdoc />
    public string BlocklistsDirectory { get; }

    /// <inheritdoc />
    public string ThemesDirectory { get; }

    /// <inheritdoc />
    public string PreferencesFilePath { get; }

    /// <summary>Ensures the config directory and all standard subdirectories exist on disk.</summary>
    public void EnsureDirectoriesExist()
    {
        System.IO.Directory.CreateDirectory(ConfigDirectory);
        System.IO.Directory.CreateDirectory(ProfilesDirectory);
        System.IO.Directory.CreateDirectory(LogsDirectory);
        System.IO.Directory.CreateDirectory(BlocklistsDirectory);
        System.IO.Directory.CreateDirectory(ThemesDirectory);
    }

    /// <summary>Writes the doLocalConf.xml portable mode marker beside the specified base directory.</summary>
    public static void WritePortableMarker(string baseDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDir);

        System.IO.Directory.CreateDirectory(baseDir);
        string markerPath = Path.Combine(baseDir, PortableMarkerFileName);
        const string markerXml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<portableMode enabled=\"true\" />\n";
        File.WriteAllText(markerPath, markerXml);
    }
}
