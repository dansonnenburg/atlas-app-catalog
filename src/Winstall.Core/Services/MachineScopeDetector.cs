using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Winstall.Services;

/// <summary>Whether an installed app is registered for every user (HKLM) rather than just this one
/// (HKCU) - which decides whether winget can update it without administrator rights.
///
/// This exists because of a failure that is invisible from winget's own output. For an MSI whose
/// manifest declares no scope, winget passes <c>MSIINSTALLPERUSER=1</c> and installs per-user. If the
/// app is already installed machine-wide, a well-built MSI refuses that outright - its launch
/// condition fires ("This app is already installed for everyone... pass ALLUSERS=1"), msiexec returns
/// 1603, and winget reports <c>0x8A150049</c> (MSI_INSTALL_FAILED), which mentions none of this.
///
/// Measured on this box 2026-12-09/10, across five machine-scope WiX apps:
/// <list type="bullet">
/// <item>plain <c>winget upgrade</c>, unelevated: 1603.</item>
/// <item><c>--scope machine</c>: still 1603. It only picks a machine-scope installer from the
///   manifest, and these manifests declare one installer with no scope, so there is nothing to pick -
///   the attempt still passed <c>MSIINSTALLPERUSER=1</c>.</item>
/// <item><b>elevated</b>, plain: still 1603, with <c>AdminUser = 1</c> and <c>MSIINSTALLPERUSER = 1</c>
///   both in the log. Elevation alone fixes nothing - that assumption cost a release.</item>
/// <item>elevated, <c>--custom "ALLUSERS=1 MSIINSTALLPERUSER="</c>: all five installed, exit 0.</item>
/// </list>
/// So the override is the fix, and elevation is its precondition (a per-machine MSI install needs
/// admin). Restricted to MSI entries on purpose: <c>ALLUSERS</c> and <c>MSIINSTALLPERUSER</c> are MSI
/// properties, and handing them to an EXE installer as stray arguments could break it.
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

    /// <summary>True when <paramref name="displayName"/> names an MSI-installed app registered for all
    /// users and NOT also installed for this user.
    ///
    /// The "and not also" half matters: with both present, a per-user upgrade has a per-user copy of
    /// its own to update and can legitimately succeed, so treating it as machine-scope would both skip
    /// it and hand it an ALLUSERS override it never needed.</summary>
    public static bool IsMachineScopedMsi(string? displayName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(displayName)) return false;

        var name = displayName.Trim();
        return HasMsiEntry(MachineKeys, name) && !HasMsiEntry(UserKeys, name);
    }

    /// <summary>The winget arguments that let a machine-scope MSI upgrade actually land: install for
    /// everyone, and clear the per-user flag winget sets regardless of elevation. Empty when the app
    /// is not a machine-scope MSI, so a caller can always concatenate it.
    ///
    /// <c>--custom</c> appends to winget's own msiexec arguments rather than replacing them, and the
    /// later value of a repeated MSI property wins - which is what lets this undo
    /// <c>MSIINSTALLPERUSER=1</c> without having to rebuild winget's whole command line.</summary>
    public static IReadOnlyList<string> AllUsersOverrideFor(string? displayName) =>
        IsMachineScopedMsi(displayName)
            ? new[] { "--custom", "ALLUSERS=1 MSIINSTALLPERUSER=" }
            : Array.Empty<string>();

    /// <summary>True when the override this app needs cannot be used yet, because a per-machine MSI
    /// install requires administrator rights this process does not have.</summary>
    public static bool NeedsElevationToUpdate(string? displayName, bool isElevated) =>
        !isElevated && IsMachineScopedMsi(displayName);

    /// <summary>Every MSI app installed for all users and not also for this user, by DisplayName.
    ///
    /// One pass for the whole catalog. <see cref="IsMachineScopedMsi"/> walks several hundred uninstall
    /// subkeys per call, and detection asks about ~85 apps at a time, so calling it per app turned a
    /// recompute into tens of thousands of registry opens.</summary>
    public static ISet<string> MachineOnlyMsiDisplayNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return set;

        foreach (var name in MsiDisplayNames(MachineKeys)) set.Add(name);
        foreach (var name in MsiDisplayNames(UserKeys)) set.Remove(name);
        return set;
    }

    /// <summary>An uninstall entry is an MSI when Windows Installer owns it. <c>WindowsInstaller=1</c>
    /// is the explicit marker; some installers omit it, so an <c>MsiExec</c> uninstall string counts
    /// too.</summary>
    private static bool IsMsiEntry(RegistryKey? key)
    {
        if (key is null) return false;

        try
        {
            if (key.GetValue("WindowsInstaller") is int flag && flag != 0) return true;
            return key.GetValue("UninstallString") is string s &&
                   s.TrimStart('"').StartsWith("msiexec", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Every app registered for all users and NOT also for this user, by DisplayName, of
    /// any installer type - the set an unattended run must leave to the elevated pass.
    ///
    /// Wider than <see cref="MachineOnlyMsiDisplayNames"/> on purpose. That one decides who needs the
    /// ALLUSERS override, which only means anything to an MSI. This one decides who needs
    /// administrator rights at all: an Inno or NSIS app in Program Files asks for elevation just the
    /// same, and in a scheduled task there is nobody to answer that prompt.</summary>
    public static ISet<string> MachineOnlyDisplayNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return set;

        foreach (var name in DisplayNames(MachineKeys, msiOnly: false)) set.Add(name);
        foreach (var name in DisplayNames(UserKeys, msiOnly: false)) set.Remove(name);
        return set;
    }

    private static IEnumerable<string> MsiDisplayNames((RegistryKey Hive, string Path)[] keys) =>
        DisplayNames(keys, msiOnly: true);

    private static IEnumerable<string> DisplayNames((RegistryKey Hive, string Path)[] keys, bool msiOnly)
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
                        if (!msiOnly || IsMsiEntry(k)) name = (k?.GetValue("DisplayName") as string)?.Trim();
                    }
                    catch { /* unreadable subkey - skip */ }

                    if (!string.IsNullOrEmpty(name)) yield return name;
                }
            }
        }
    }

    private static bool HasMsiEntry((RegistryKey Hive, string Path)[] keys, string displayName)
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
                        if (IsMsiEntry(k) && k?.GetValue("DisplayName") is string name &&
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
