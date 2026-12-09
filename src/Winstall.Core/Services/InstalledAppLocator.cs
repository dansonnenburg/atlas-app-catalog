using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Winstall.Services;

/// <summary>Finds an installed app's directory from the Windows uninstall registry (the
/// <c>InstallLocation</c> value), by a display-name substring. Used to feed
/// <see cref="FileLockDetector"/> the right directory to scan for lock-holders on an upgrade - e.g.
/// "OBS" -&gt; C:\Program Files\obs-studio, so Restart Manager can find the Brave/ollama processes
/// holding its DLLs. Windows-only; returns empty elsewhere and never throws.</summary>
[SupportedOSPlatform("windows")]
public static class InstalledAppLocator
{
    private static readonly (RegistryKey Hive, string Path)[] UninstallKeys =
    {
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
        (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    };

    /// <summary>Existing install directories whose uninstall entry's DisplayName contains
    /// <paramref name="displayNameQuery"/> (case-insensitive). Distinct; most-specific first.</summary>
    public static IReadOnlyList<string> FindInstallDirs(string? displayNameQuery)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(displayNameQuery))
            return Array.Empty<string>();

        var query = displayNameQuery.Trim();
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, path) in UninstallKeys)
        {
            try
            {
                using var root = hive.OpenSubKey(path);
                if (root is null) continue;

                foreach (var sub in root.GetSubKeyNames())
                {
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        var name = k?.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(name) ||
                            name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        // InstallLocation is the cleanest source but many installers (e.g. OBS) leave
                        // it blank - fall back to the directory of the DisplayIcon / UninstallString exe.
                        var loc = FirstExistingDir(
                            k?.GetValue("InstallLocation") as string,
                            DirOfExe(k?.GetValue("DisplayIcon") as string),
                            DirOfExe(k?.GetValue("UninstallString") as string));

                        if (loc is not null && seen.Add(loc)) dirs.Add(loc);
                    }
                    catch { /* unreadable subkey - skip */ }
                }
            }
            catch { /* unreadable hive - skip */ }
        }

        return dirs;
    }

    private static string? FirstExistingDir(string? installLocation, params string?[] fallbacks)
    {
        var loc = installLocation?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc)) return loc;
        foreach (var f in fallbacks)
            if (!string.IsNullOrWhiteSpace(f) && Directory.Exists(f)) return f;
        return null;
    }

    /// <summary>The directory of the .exe referenced by a DisplayIcon / UninstallString value
    /// (e.g. "C:\Program Files\obs-studio\bin\64bit\obs64.exe,0" -&gt; that dir), or null. Skips
    /// msiexec-style strings (no useful path) and anything under System32.</summary>
    private static string? DirOfExe(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = value.Trim().Trim('"');

        var idx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        var exe = s[..(idx + 4)].Trim('"');

        if (exe.Contains("msiexec", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var dir = Path.GetDirectoryName(exe);
            if (string.IsNullOrWhiteSpace(dir)) return null;
            var sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (dir.StartsWith(sys, StringComparison.OrdinalIgnoreCase)) return null;
            return AppRoot(dir); // the install ROOT, not e.g. ...\bin\64bit (blockers may hold DLLs in sibling dirs)
        }
        catch { return null; }
    }

    /// <summary>If <paramref name="dir"/> sits under a program-files root, return its first-level
    /// directory (the app's root, e.g. ...\obs-studio\bin\64bit -&gt; ...\obs-studio) so a scan covers
    /// all of the app's subdirectories; otherwise return it unchanged.</summary>
    private static string AppRoot(string dir)
    {
        foreach (var baseDir in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        })
        {
            if (string.IsNullOrEmpty(baseDir)) continue;
            var prefix = baseDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var rest = dir[prefix.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
                if (rest.Length > 0) return Path.Combine(baseDir, rest[0]);
            }
        }
        return dir;
    }
}
