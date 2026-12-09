using System.Collections.Generic;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>A package source backed by winget. Two instances exist - one for the winget community
/// repo (<c>winget</c>) and one for the Microsoft Store (<c>msstore</c>, which rides on winget's own
/// msstore source) - so the explorer can offer them as separate facets while a single winget install
/// covers both. Delegates to the existing, unit-tested winget services; the real winget result-code
/// handling (already-current, uninstall-reinstall, files-in-use) lives in <see cref="InstalledPackagesService"/>
/// and is reused verbatim for upgrades.</summary>
public sealed class WingetPackageSource : IPackageSource
{
    private readonly PackageSearchService _search = new();
    private readonly LocalInstallService _install = new();
    private readonly InstalledPackagesService _installed = new();
    private readonly bool _reportsInstalled;

    /// <param name="reportsInstalled">Only the primary winget instance runs <c>winget list</c>;
    /// the Store instance returns an empty installed map because that one list already enumerates
    /// Store apps, so the catalog doesn't shell winget twice for the same data.</param>
    public WingetPackageSource(string id, string displayName, bool reportsInstalled)
    {
        Id = id;
        DisplayName = displayName;
        _reportsInstalled = reportsInstalled;
    }

    public static WingetPackageSource Winget() => new("winget", "winget", reportsInstalled: true);
    public static WingetPackageSource MicrosoftStore() => new("msstore", "Microsoft Store", reportsInstalled: false);

    public string Id { get; }
    public string DisplayName { get; }
    public bool IsAvailable { get; } = Cli.Exists("winget");

    public Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, CancellationToken ct = default) =>
        _search.SearchAsync(query, new[] { Id }, ct);

    public Task<ActionResult> InstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default) =>
        _install.InstallAsync(package, log, ct);

    public Task<ActionResult> UpgradeAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default) =>
        _installed.UpgradeAsync(package, log, ct);

    public Task<ActionResult> UninstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default) =>
        _installed.UninstallAsync(package, log, ct);

    public async Task<IReadOnlyDictionary<string, string>> GetInstalledAsync(CancellationToken ct = default) =>
        _reportsInstalled
            ? await _installed.GetInstalledAsync(ct)
            : new Dictionary<string, string>();

    /// <summary>The one source with a real table to parse: names and the row's own source come
    /// straight from `winget list`. The Microsoft Store facet reports nothing, exactly as it reports
    /// no installed map - `winget list` already covers msstore-sourced packages and listing them
    /// twice would double them in the catalog.</summary>
    public async Task<IReadOnlyList<PackageSearchResult>> GetInstalledDetailedAsync(CancellationToken ct = default) =>
        _reportsInstalled
            ? await _installed.GetInstalledDetailedAsync(ct)
            : System.Array.Empty<PackageSearchResult>();

    /// <summary>winget reports upgrades itself, so this is the one source that needs no version
    /// comparison of its own. The Microsoft Store facet reports nothing: `winget upgrade` already
    /// covers msstore-sourced packages, and reporting them twice would double-badge them.</summary>
    public async Task<IReadOnlyDictionary<string, PackageUpgrade>> GetUpgradesAsync(CancellationToken ct = default) =>
        _reportsInstalled
            ? await _installed.GetUpgradesAsync(ct)
            : new Dictionary<string, PackageUpgrade>();
}
