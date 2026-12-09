namespace Winstall.Models;

/// <summary>One installed app that has a newer version available, whichever package manager
/// reported it. Carries both versions so the UI can say "3.0.21 → 3.0.24", and the
/// <see cref="Source"/> id so the upgrade is routed back to the manager that owns the package.
///
/// Named for winget originally (it was the only source that could report upgrades); now produced by
/// Chocolatey, Homebrew and APT too, which is why the name is no longer winget-specific.</summary>
public sealed record PackageUpgrade(
    string Id,
    string Name,
    string InstalledVersion,
    string AvailableVersion,
    string Source);
