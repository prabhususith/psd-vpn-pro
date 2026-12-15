using System;
using System.IO;

namespace PSDVpnPro.Core.Protocols;

/// <summary>
/// Resolved paths to the bundled Windows VPN runtime binaries (Tor, Sing-box, Wintun, and Tor GeoIP data).
/// </summary>
public sealed record RuntimePaths(
    string? TorExecutablePath,
    string? SingBoxExecutablePath,
    string? WintunDllPath,
    string? TorDataDirectory)
{
    /// <summary>True when tor.exe, sing-box.exe, and wintun.dll are all available.</summary>
    public bool IsLiveRuntimeAvailable =>
        !string.IsNullOrEmpty(TorExecutablePath) &&
        !string.IsNullOrEmpty(SingBoxExecutablePath) &&
        !string.IsNullOrEmpty(WintunDllPath);

    /// <summary>True when sing-box.exe and wintun.dll are available for direct profile tunnels.</summary>
    public bool IsSingBoxAvailable =>
        !string.IsNullOrEmpty(SingBoxExecutablePath) &&
        !string.IsNullOrEmpty(WintunDllPath);
}

/// <summary>
/// Locates <c>tor.exe</c>, <c>sing-box.exe</c>, <c>wintun.dll</c>, and <c>tor-data/</c>
/// in <c>runtimes/win-x64</c>, <see cref="AppContext.BaseDirectory"/>, or parent directories.
/// </summary>
public static class RuntimeLocator
{
    private const int MaxParentTraversalDepth = 8;

    /// <summary>
    /// Searches for the bundled Windows VPN runtime binaries starting from <paramref name="baseDirectory"/>
    /// (defaults to <see cref="AppContext.BaseDirectory"/>).
    /// </summary>
    public static RuntimePaths Locate(string? baseDirectory = null)
    {
        string startDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        string? torExe = FindFile(startDir, "tor.exe") ?? (string.IsNullOrWhiteSpace(baseDirectory) ? FindFile(Environment.CurrentDirectory, "tor.exe") : null);
        string? singBoxExe = FindFile(startDir, "sing-box.exe") ?? (string.IsNullOrWhiteSpace(baseDirectory) ? FindFile(Environment.CurrentDirectory, "sing-box.exe") : null);
        string? wintunDll = FindFile(startDir, "wintun.dll") ?? (string.IsNullOrWhiteSpace(baseDirectory) ? FindFile(Environment.CurrentDirectory, "wintun.dll") : null);
        string? torDataDir = FindDirectory(startDir, "tor-data") ?? (string.IsNullOrWhiteSpace(baseDirectory) ? FindDirectory(Environment.CurrentDirectory, "tor-data") : null);

        return new RuntimePaths(torExe, singBoxExe, wintunDll, torDataDir);
    }

    private static string? FindFile(string startDirectory, string fileName)
    {
        string directRuntime = Path.Combine(startDirectory, "runtimes", "win-x64", fileName);
        if (File.Exists(directRuntime))
        {
            return Path.GetFullPath(directRuntime);
        }

        string directBase = Path.Combine(startDirectory, fileName);
        if (File.Exists(directBase))
        {
            return Path.GetFullPath(directBase);
        }

        string? current = startDirectory;
        for (int depth = 0; depth < MaxParentTraversalDepth && !string.IsNullOrEmpty(current); depth++)
        {
            string candidate = Path.Combine(current, "runtimes", "win-x64", fileName);
            if (File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            current = System.IO.Directory.GetParent(current)?.FullName;
        }

        return null;
    }

    private static string? FindDirectory(string startDirectory, string dirName)
    {
        string directRuntime = Path.Combine(startDirectory, "runtimes", "win-x64", dirName);
        if (System.IO.Directory.Exists(directRuntime))
        {
            return Path.GetFullPath(directRuntime);
        }

        string directBase = Path.Combine(startDirectory, dirName);
        if (System.IO.Directory.Exists(directBase))
        {
            return Path.GetFullPath(directBase);
        }

        string? current = startDirectory;
        for (int depth = 0; depth < MaxParentTraversalDepth && !string.IsNullOrEmpty(current); depth++)
        {
            string candidate = Path.Combine(current, "runtimes", "win-x64", dirName);
            if (System.IO.Directory.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            current = System.IO.Directory.GetParent(current)?.FullName;
        }

        return null;
    }
}
