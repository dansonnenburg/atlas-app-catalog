using Winstall.Models;

namespace Winstall.Services;

/// <summary>Orchestrates "check for updates" and "update everything that's outdated" across every
/// package manager present on the box, on top of <see cref="PackageSourceRegistry"/>. Shared by the
/// App Catalog's in-app "Update all" button and its headless scheduled check so both run one code
/// path. Per the app-updater-design skill, a single app's failure never aborts the batch - it's
/// recorded and the loop continues.
///
/// Was winget-only: upgrades came from <see cref="InstalledPackagesService"/>, so a Chocolatey,
/// Homebrew or APT package could never be reported outdated or updated here. Each upgrade now
/// carries the id of the source that reported it, and the update is routed back to that source.</summary>
public sealed class UpdateRunner
{
    private readonly PackageSourceRegistry _registry;
    private readonly InstallerWait? _wait;

    /// <param name="wait">When given, every update first waits for any other installer on the box
    /// (an ansible run, Windows Update) to finish, and is retried if it still reports one busy. Null
    /// keeps the old fire-straight-away behaviour.</param>
    public UpdateRunner(PackageSourceRegistry? registry = null, InstallerWait? wait = null)
    {
        _registry = registry ?? new();
        _wait = wait;
    }

    /// <summary>The <see cref="PackageSearchResult"/> that <see cref="IPackageSource.UpgradeAsync"/>
    /// needs from a <see cref="PackageUpgrade"/> (id + name + source are what the upgrade uses). Pure +
    /// static so the projection is unit-testable without any package manager installed.</summary>
    public static PackageSearchResult ToInstallTarget(PackageUpgrade u) =>
        new(u.Id, u.Name, u.InstalledVersion, u.Source);

    /// <summary>Apps with a newer version available, name-sorted, across every available source.
    /// Empty when no manager is installed or none reports anything outdated.</summary>
    public Task<IReadOnlyList<PackageUpgrade>> CheckAsync(CancellationToken ct = default) =>
        CheckAsync(null, ct);

    /// <summary>As above, keeping only the upgrades <paramref name="include"/> accepts.
    ///
    /// The filter lives here, rather than in each caller, because <see cref="UpdateAllAsync"/> does
    /// its own <see cref="CheckAsync"/> internally - so a caller that filtered the list it got back
    /// would have no way to stop the apply loop from picking the skipped apps straight back up.
    /// Policy (which apps a given product holds or ignores) still belongs to the caller; this is
    /// only the seam that lets the policy reach the loop. Null means "everything", so every
    /// existing caller is unaffected.</summary>
    public async Task<IReadOnlyList<PackageUpgrade>> CheckAsync(
        Func<PackageUpgrade, bool>? include, CancellationToken ct = default)
    {
        var map = await _registry.GetUpgradesAsync(ct);
        return map.Values
            .Where(u => include is null || include(u))
            .OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Updates every outdated app silently, streaming progress to <paramref name="log"/>.
    /// Continues past a per-app failure (bad exit code / thrown) and reports the tally.</summary>
    public Task<UpdateAllResult> UpdateAllAsync(Action<string> log, CancellationToken ct = default) =>
        UpdateAllAsync(log, null, ct);

    /// <summary>As above, but only for the upgrades <paramref name="include"/> accepts. Anything it
    /// rejects is reported in <see cref="UpdateAllResult.SkippedNames"/> rather than silently
    /// dropped, so an unattended run can say what it deliberately left alone.</summary>
    public Task<UpdateAllResult> UpdateAllAsync(
        Action<string> log, Func<PackageUpgrade, bool>? include, CancellationToken ct = default) =>
        UpdateAllAsync(log, include, null, ct);

    /// <summary>As above, considering only the upgrades <paramref name="inScope"/> accepts at all.
    ///
    /// Separate from <paramref name="include"/> because the two mean different things in the log. An
    /// app <paramref name="include"/> rejects is HELD - a choice worth reporting. An app outside
    /// <paramref name="inScope"/> belongs to the other unattended pass (the elevated one, or the
    /// normal-rights one) and is simply none of this run's business; listing it as "held back" every
    /// night would be noise that reads like a problem.</summary>
    public async Task<UpdateAllResult> UpdateAllAsync(
        Action<string> log, Func<PackageUpgrade, bool>? include, Func<PackageUpgrade, bool>? inScope,
        CancellationToken ct = default)
    {
        var all = (await CheckAsync(ct)).Where(u => inScope is null || inScope(u)).ToList();
        var upgrades = all.Where(u => include is null || include(u)).ToList();
        var skipped = all.Where(u => include is not null && !include(u)).Select(u => u.Name).ToList();

        if (skipped.Count > 0)
            log($"Held back {skipped.Count} app(s): {string.Join(", ", skipped)}.");

        if (upgrades.Count == 0)
        {
            log("No updates available.");
            return new UpdateAllResult(0, 0, Array.Empty<string>(), Array.Empty<string>(), skipped);
        }

        log($"Updating {upgrades.Count} app(s)...");
        var updated = new List<string>();
        var failed = new List<string>();

        foreach (var u in upgrades)
        {
            ct.ThrowIfCancellationRequested();
            log($"Updating {u.Name} ({u.InstalledVersion} -> {u.AvailableVersion})...");

            ActionResult result;
            try
            {
                var source = _registry.ById(u.Source);
                result = source is null
                    // The manager that reported this upgrade has gone away mid-run (uninstalled, or
                    // off PATH). Nothing to route to, so record it and carry on.
                    ? ActionResult.Fail($"{u.Name}: {u.Source} is no longer available on this device.")
                    : _wait is null
                        ? await source.UpgradeAsync(ToInstallTarget(u), log, ct)
                        : await _wait.RunAsync(
                            () => source.UpgradeAsync(ToInstallTarget(u), log, ct),
                            r => !r.Success && WingetExitCodes.IsInstallerBusyMessage(r.Message), log, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = ActionResult.Fail($"{u.Name}: update threw - {ex.Message}");
            }

            if (result.Success) { updated.Add(u.Name); }
            else { failed.Add(u.Name); log($"  FAILED: {result.Message}"); }
        }

        log($"Done: {updated.Count} updated, {failed.Count} failed.");
        return new UpdateAllResult(updated.Count, failed.Count, updated, failed, skipped);
    }
}

/// <summary>Tally of an "update all" run. <paramref name="SkippedNames"/> is optional and defaults
/// to null so the record stays source-compatible with callers written before held-back apps
/// existed.</summary>
public sealed record UpdateAllResult(
    int Updated, int Failed, IReadOnlyList<string> UpdatedNames, IReadOnlyList<string> FailedNames,
    IReadOnlyList<string>? SkippedNames = null)
{
    public bool AnyFailed => Failed > 0;

    /// <summary>Apps deliberately left alone, never null.</summary>
    public IReadOnlyList<string> Skipped => SkippedNames ?? Array.Empty<string>();

    public string Summary
    {
        get
        {
            var held = Skipped.Count == 0 ? "" : $" {Skipped.Count} held ({string.Join(", ", Skipped)}).";
            return (Updated + Failed == 0
                ? Skipped.Count == 0 ? "Everything is already up to date." : "Nothing to update."
                : Failed == 0
                    ? $"Updated {Updated} app(s)."
                    : $"Updated {Updated} app(s); {Failed} failed ({string.Join(", ", FailedNames)}).") + held;
        }
    }
}
