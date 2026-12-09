using Winstall.Models;

namespace Winstall.Services;

/// <summary>A package manager the catalog can explore and act on - winget, the Microsoft Store,
/// Chocolatey, Homebrew, or APT. Each source knows how to live-search its catalog and to
/// install/upgrade/uninstall a chosen package on THIS device. Sources whose CLI isn't present on the
/// box report <see cref="IsAvailable"/> = false and are hidden from the explorer, which is what makes
/// the same build degrade cleanly across Windows/macOS/Linux (winget+choco on Windows, brew/apt on
/// Unix). Every result the source returns carries its <see cref="Id"/> in
/// <see cref="PackageSearchResult.Source"/> so the catalog can route actions back to the right one.</summary>
public interface IPackageSource
{
    /// <summary>Stable source id stamped on every result (<c>winget</c>, <c>msstore</c>,
    /// <c>chocolatey</c>, <c>brew</c>, <c>apt</c>).</summary>
    string Id { get; }

    /// <summary>Human label for the source facet (e.g. "Microsoft Store", "Homebrew").</summary>
    string DisplayName { get; }

    /// <summary>True when this manager's CLI exists on the current machine. Evaluated once at
    /// construction via <see cref="Cli.Exists"/>.</summary>
    bool IsAvailable { get; }

    /// <summary>Live-searches the manager's catalog. Returns empty (never throws) when the query has
    /// no matches, the tool is absent, or it errors - a dead source must not break a multi-source
    /// search.</summary>
    Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, CancellationToken ct = default);

    /// <summary>Installs the package on this device, streaming progress to <paramref name="log"/>.</summary>
    Task<ActionResult> InstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default);

    /// <summary>Upgrades the package to the newest available version.</summary>
    Task<ActionResult> UpgradeAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default);

    /// <summary>Uninstalls the package.</summary>
    Task<ActionResult> UninstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default);

    /// <summary>Snapshot of packages this manager reports installed, as a (case-insensitive) id →
    /// version map, so the catalog can badge tiles. Empty when the tool is absent.</summary>
    Task<IReadOnlyDictionary<string, string>> GetInstalledAsync(CancellationToken ct = default);

    /// <summary>What this manager reports installed, with display names, so a caller can LIST
    /// installed apps rather than only badge ids it already knows.
    ///
    /// Defaulted rather than required: every source can answer from
    /// <see cref="GetInstalledAsync"/>, using the id as the display name, and only winget has a
    /// richer table worth parsing. That keeps this additive - an existing IPackageSource
    /// implementation outside this assembly still compiles.</summary>
    async Task<IReadOnlyList<PackageSearchResult>> GetInstalledDetailedAsync(CancellationToken ct = default)
    {
        var installed = await GetInstalledAsync(ct);
        return installed.Select(kv => new PackageSearchResult(kv.Key, kv.Key, kv.Value, Id)).ToList();
    }

    /// <summary>Installed packages this manager has a newer version for, as a (case-insensitive)
    /// id → upgrade map. Empty (never throws) when the tool is absent or errors - without this every
    /// non-winget source could only ever report what was installed, never what was out of date, so
    /// its apps could never badge or join an "update all". Each manager answers in its own id space,
    /// the same one <see cref="GetInstalledAsync"/> and <see cref="SearchAsync"/> use.</summary>
    Task<IReadOnlyDictionary<string, PackageUpgrade>> GetUpgradesAsync(CancellationToken ct = default);
}
