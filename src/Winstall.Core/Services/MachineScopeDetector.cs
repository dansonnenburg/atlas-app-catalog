using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Winstall.Services;

/// <summary>Whether an installed app is registered for every user (HKLM) rather than just this one
/// (HKCU) - which decides whether winget can update it without administrator rights.
///
/// This exists because of a failure that is invisible from winget's own output. An unelevated winget
/// can only perform a PER-USER install, so for an MSI it passes <c>MSIINSTALLPERUSER=1</c>. If the
/// app is already installed machine-wide, a well-built MSI refuses that outright - its launch
/// condition fires ("This app is already installed for everyone... pass ALLUSERS=1"), msiexec returns
/// 1603, and winget reports <c>0x8A150049</c> (MSI_INSTALL_FAILED). Nothing in that chain mentions
/// elevation, so the user sees an opaque code and an update that never lands. Verified 2026-12-09
/// against five machine-scope MSI apps; <c>--scope machine</c> does NOT help, because it only picks a
/// machine-scope installer from the manifest and these manifests declare no scope at all - the second
/// attempt still passed <c>MSIINSTALLPERUSER=1</c>.
///
/// Matching is by exact uninstall-entry DisplayName, which is the same string winget reports for an
/// ARP-matched package, so the two line up without guessing. Windows-only; on any failure it reports
/// false, because wrongly claiming an app needs admin would block an update that would have worked.</summary>
[SupportedOSPlatform("windows")]
public static class MachineScopeDetector
{
    private static readonly (RegistryKey Hive, string Path)[] MachineKeys =
    {
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
    };

    private static readonly (RegistryKey Hive, string Path)[] UserKeys =
    {
        (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
    };

    /// <summary>True when <paramref name="displayName"/> names an app installed for all users and NOT
    /// also installed for this user.
    ///
    /// The "and not also" half matters: with both present, an unelevated per-user upgrade has a
    /// per-user copy of its own to update and can legitimately succeed, so claiming it needs admin
    /// would skip an update that works.</summary>
    public static bool IsMachineScoped(string? displayName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(displayName)) return false;

        var name = displayName.Trim();
        return HasEntry(MachineKeys, name) && !HasEntry(UserKeys, name);
    }

    /// <summary>True when this app needs administrator rights that the current process does not have.
    /// The one call sites want: elevated already, or a per-user app, means nothing to warn about.</summary>
    public static bool NeedsElevationToUpdate(string? displayName, bool isElevated) =>
        !isElevated && IsMachineScoped(displayName);

    /// <summary>Every app installed for all users and not also for this user, by DisplayName.
    ///
    /// One pass for the whole catalog. <see cref="IsMachineScoped"/> walks several hundred uninstall
    /// subkeys per call, and detection asks about ~85 apps at a time, so calling it per app turned a
    /// recompute into tens of thousands of registry opens.</summary>
    public static ISet<string> MachineOnlyDisplayNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return set;

        foreach (var name in DisplayNames(MachineKeys)) set.Add(name);
        foreach (var name in DisplayNames(UserKeys)) set.Remove(name);
        return set;
    }

    private static IEnumerable<string> DisplayNames((RegistryKey Hive, string Path)[] keys)
    {
        foreach (var (hive, path) in keys)
        {
            RegistryKey? root = null;
            try { root = hive.OpenSubKey(path); } catch { /* unreadable hive - skip */ }
            if (root is null) continue;

            using (root)
            {
                string[] subs;
                try { subs = root.GetSubKeyNames(); } catch { continue; }

                foreach (var sub in subs)
                {
                    string? name = null;
                    try
                    {
                        using var k = root.OpenSubKey(sub);
                        name = (k?.GetValue("DisplayName") as string)?.Trim();
                    }
                    catch { /* unreadable subkey - skip */ }

                    if (!string.IsNullOrEmpty(name)) yield return name;
                }
            }
        }
    }

    private static bool HasEntry((RegistryKey Hive, string Path)[] keys, string displayName)
    {
        foreach (var (hive, path) in keys)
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
                        if (k?.GetValue("DisplayName") is string name &&
                            name.Trim().Equals(displayName, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { /* unreadable subkey - skip */ }
                }
            }
            catch { /* unreadable hive - skip */ }
        }

        return false;
    }
}
