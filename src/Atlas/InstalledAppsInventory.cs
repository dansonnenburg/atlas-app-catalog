using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Atlas;

/// <summary>Reads the Windows uninstall registry hives to answer "what is actually installed here".
///
/// The engine's InstalledAppLocator reads the same hives but only to find an app's install
/// directories for blocker detection; it has no inventory call, so this adds one. Everything is
/// guarded by <see cref="OperatingSystem.IsWindows"/> and returns empty elsewhere, keeping the plain
/// net8.0 build working.
///
/// Values read mirror what PatchMyPC's uninstaller shows, including the About-URL precedence
/// (URLInfoAbout, then HelpLink, then URLUpdateInfo) and the ModifyPath fallback when no
/// UninstallString was registered.</summary>
public static class InstalledAppsInventory
{
    private static readonly string[] UninstallPaths =
    {
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    };

    /// <summary>Every installed app Windows knows about, de-duplicated and sorted by name.
    /// Never throws: an unreadable key is skipped rather than failing the whole scan.</summary>
    public static Task<IReadOnlyList<InstalledApp>> GetAllAsync(CancellationToken ct = default) =>
        Task.Run(() => GetAll(ct), ct);

    public static IReadOnlyList<InstalledApp> GetAll(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return Array.Empty<InstalledApp>();
        return ReadWindows(ct);
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<InstalledApp> ReadWindows(CancellationToken ct)
    {
        var found = new List<InstalledApp>();

        foreach (var (hive, scope) in new[]
                 {
                     (Registry.LocalMachine, InstallScope.Machine),
                     (Registry.CurrentUser, InstallScope.User),
                 })
        {
            foreach (var path in UninstallPaths)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var root = hive.OpenSubKey(path);
                    if (root is null) continue;

                    foreach (var name in root.GetSubKeyNames())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            using var key = root.OpenSubKey(name);
                            if (key is null) continue;

                            var app = ReadEntry(key, scope, $@"{hive.Name}\{path}\{name}");
                            if (app is not null) found.Add(app);
                        }
                        catch
                        {
                            // A single unreadable entry must not cost us the whole inventory.
                        }
                    }
                }
                catch
                {
                    // Likewise a whole hive we cannot open (permissions, redirection).
                }
            }
        }

        return Deduplicate(found);
    }

    /// <summary>Project one uninstall key, or null when it isn't a user-facing application.</summary>
    [SupportedOSPlatform("windows")]
    private static InstalledApp? ReadEntry(RegistryKey key, InstallScope scope, string keyPath)
    {
        var displayName = Str(key, "DisplayName");
        // No name means nothing to show; Windows uses these keys for all sorts of bookkeeping.
        if (string.IsNullOrWhiteSpace(displayName)) return null;

        // Hide the things Add/Remove Programs hides: OS components, and patches that belong to a
        // parent product rather than standing on their own.
        if (Num(key, "SystemComponent") == 1) return null;
        if (!string.IsNullOrWhiteSpace(Str(key, "ParentKeyName"))) return null;
        if (Num(key, "WindowsInstaller") == 1 && !string.IsNullOrWhiteSpace(Str(key, "ParentDisplayName"))) return null;
        var releaseType = Str(key, "ReleaseType");
        if (releaseType is "Security Update" or "Update Rollup" or "Hotfix") return null;

        var uninstall = Str(key, "UninstallString");
        if (string.IsNullOrWhiteSpace(uninstall)) uninstall = Str(key, "ModifyPath");

        return new InstalledApp(
            DisplayName: displayName.Trim(),
            Version: Str(key, "DisplayVersion"),
            Publisher: Str(key, "Publisher"),
            UninstallString: uninstall,
            QuietUninstallString: Str(key, "QuietUninstallString"),
            InstallLocation: Str(key, "InstallLocation"),
            InstallDate: UninstallStringParser.ParseInstallDate(Str(key, "InstallDate")),
            EstimatedSizeKb: Num(key, "EstimatedSize") ?? 0,
            Scope: scope,
            RegistryKey: keyPath,
            AboutUrl: FirstNonEmpty(
                Str(key, "URLInfoAbout"), Str(key, "HelpLink"), Str(key, "URLUpdateInfo")));
    }

    /// <summary>The same product often appears in several hives/views. Keep one row per
    /// name+version, preferring the one that knows how to uninstall itself.</summary>
    internal static IReadOnlyList<InstalledApp> Deduplicate(IEnumerable<InstalledApp> apps) =>
        apps.GroupBy(a => (a.DisplayName.ToLowerInvariant(), a.Version))
            .Select(g => g.OrderByDescending(a => a.CanUninstall)
                          .ThenByDescending(a => a.EstimatedSizeKb)
                          .First())
            .OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    [SupportedOSPlatform("windows")]
    private static string Str(RegistryKey key, string name) => key.GetValue(name) as string ?? "";

    [SupportedOSPlatform("windows")]
    private static long? Num(RegistryKey key, string name) => key.GetValue(name) switch
    {
        int i => i,
        long l => l,
        // Some installers write these as text.
        string s when long.TryParse(s, out var parsed) => parsed,
        _ => null,
    };

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";
}
