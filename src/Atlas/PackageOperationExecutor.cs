using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Winstall.Models;
using Winstall.Services;

namespace Atlas;

/// <summary>Runs a queued op against the package manager that produced the app. winget and the
/// Microsoft Store go through Atlas.Deploy (which brings the close-blocking-apps / defer UX),
/// falling back to a direct call when the deploy exe isn't alongside; the other managers
/// (Chocolatey / Homebrew / APT) install directly through their own source.</summary>
public sealed class PackageOperationExecutor : IAppOperationExecutor
{
    private readonly PackageSourceRegistry _registry;
    private readonly DeployToolLauncher _deploy;
    private readonly Action<string> _log;
    private readonly IElevatedRunner? _elevated;
    private readonly Func<string, string, CancellationToken, Task<string?>> _installerType;
    private readonly InstallerWait _wait;

    public PackageOperationExecutor(
        PackageSourceRegistry registry, DeployToolLauncher deploy, Action<string> log,
        IElevatedRunner? elevated = null,
        Func<string, string, CancellationToken, Task<string?>>? installerTypeLookup = null,
        InstallerWait? wait = null)
    {
        _registry = registry;
        _deploy = deploy;
        _log = log;
        _elevated = elevated;
        _installerType = installerTypeLookup ?? WingetInstallerType.LookupAsync;
        _wait = wait ?? new InstallerWait();
    }

    private static bool IsWingetFamily(string source) => AppCatalogViewModel.IsWingetFamilySource(source);

    /// <summary>Stage 1: fail fast if the manager that produced this app isn't on the box, and warn
    /// about anything currently holding the app's files open. Runs in parallel with other ops, so it
    /// must not touch shared state.</summary>
    public Task PrepareAsync(AppOperation op, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (_registry.ById(op.Tile.Source) is null)
            throw new InvalidOperationException(
                $"{AppCatalogViewModel.SourceLabel(op.Tile.Source)} isn't available on this device.");

        WarnAboutBlockers(op);
        return Task.CompletedTask;
    }

    /// <summary>Tell the user up front which running apps will have to close, instead of letting the
    /// deploy window be the first they hear of it. Advisory only - the deploy tool still does the
    /// real detection and the closing.</summary>
    private void WarnAboutBlockers(AppOperation op)
    {
        // Uninstall/install of an absent app has nothing to block on, and the registry+Restart
        // Manager probes are Windows-only.
        if (!OperatingSystem.IsWindows() || op.Operation != DeployOperation.Upgrade || !op.Tile.IsInstalled)
            return;

        try
        {
            var paths = new List<string>();
            paths.AddRange(InstalledAppLocator.FindInstallDirs(op.Tile.Name));
            paths.AddRange(WellKnownInstallDirs.ForWingetId(op.Tile.Id));
            if (paths.Count == 0) return;

            var blockers = FileLockDetector.GetLockingProcesses(paths);
            if (blockers.Count == 0) return;

            var names = string.Join(", ", blockers.Select(b => b.ProcessName).Distinct());
            _log($"{op.Tile.Name}: {names} {(blockers.Count == 1 ? "is" : "are")} running and may need to close.");
        }
        catch (Exception ex)
        {
            // Purely advisory: never fail an op because the warning couldn't be produced.
            _log($"{op.Tile.Name}: could not check for blocking apps ({ex.Message}).");
        }
    }

    /// <summary>An update that cannot succeed as this process stands, with the reason - or null when
    /// there is nothing in the way.
    ///
    /// Only machine-scope winget upgrades are caught here. Attempting one unelevated wastes a download
    /// and an install attempt per app and then reports an opaque <c>0x8A150049</c>; the whole batch
    /// would read as failures when the real state is "needs one UAC prompt". Chocolatey has its own
    /// blanket notice, since it refuses every operation unelevated rather than just some.</summary>
    internal static string? WhyUpdateCannotRun(AppOperation op)
    {
        // Only a QUIET (batch) op is refused. Update all never sends an all-users app here - it goes
        // to the elevated pass - so this is a backstop; a single op from a tile instead goes through
        // Atlas.Deploy, which asks for approval once.
        if (!OperatingSystem.IsWindows()
            || !op.Quiet
            || op.Operation != DeployOperation.Upgrade
            || !IsWingetFamily(op.Tile.Source)
            || !MachineScopeDetector.NeedsElevationToUpdate(op.Tile.Name, Elevation.IsElevated))
            return null;

        return $"Skipped: {op.Tile.Name} is installed for all users, so it is updated by the " +
               "administrator pass of Update all, not this batch.";
    }

    /// <summary>A manager that cannot do anything without administrator rights, from a window that
    /// has none: route the op through one UAC prompt instead of letting it fail. Chocolatey is the
    /// one - unelevated, every operation dies on a 20-second prompt nothing answers. Pure.</summary>
    internal static bool NeedsElevatedRunOp(string source, bool isElevated) =>
        !isElevated && string.Equals(source, "chocolatey", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether an interactive winget deploy should elevate. Pure, given the installer type.
    ///
    /// The rule winget enforces: an app installed for all users needs administrator rights, and an app
    /// installed just for this user is REFUSED from an administrator process (0x8A15007D). So:
    /// <list type="bullet">
    /// <item>Store apps never - they are per-user by construction.</item>
    /// <item>Upgrade / uninstall: only when the installed copy is registered for all users.</item>
    /// <item>Install: unless the package only installs per-user (portable, MSIX). Unknown keeps the
    ///   old behaviour, elevate, because a machine-wide installer genuinely needs it.</item>
    /// </list></summary>
    internal static bool ShouldElevate(string source, DeployOperation operation, bool isMachineScope, string? installerType)
    {
        if (string.Equals(source, "msstore", StringComparison.OrdinalIgnoreCase)) return false;
        return operation == DeployOperation.Install
            ? !WingetInstallerType.IsUserOnly(installerType)
            : isMachineScope;
    }

    /// <summary>Stage 2: the actual install / update / uninstall. Serialized by the queue.</summary>
    public async Task<ActionResult> ExecuteAsync(AppOperation op, CancellationToken ct)
    {
        if (WhyUpdateCannotRun(op) is { } blocked) return ActionResult.Skip(blocked);

        // Wait out anyone else's installer (an ansible run, Windows Update) instead of colliding with
        // it, and run the op again if it still came back "another installation is in progress".
        return await _wait.RunAsync(
            () => ExecuteOnceAsync(op, ct),
            r => !r.Success && WingetExitCodes.IsInstallerBusyMessage(r.Message),
            _log, ct).ConfigureAwait(false);
    }

    private async Task<ActionResult> ExecuteOnceAsync(AppOperation op, CancellationToken ct)
    {
        var tile = op.Tile;

        if (_elevated is not null && NeedsElevatedRunOp(tile.Source, Elevation.IsElevated))
            return await RunElevatedOpAsync(op, ct).ConfigureAwait(false);

        var src = _registry.ById(tile.Source)
            ?? throw new InvalidOperationException(
                $"{AppCatalogViewModel.SourceLabel(tile.Source)} isn't available on this device.");

        // Uninstall always goes direct: the deploy tool's close-apps/defer flow is about getting an
        // installer to succeed, and it isn't wanted when removing software.
        if (op.Operation == DeployOperation.Uninstall)
            return await src.UninstallAsync(tile.Package, _log, ct).ConfigureAwait(false);

        if (IsWingetFamily(tile.Source))
        {
            var installerType = op.Operation == DeployOperation.Install && !op.Quiet
                ? await _installerType(tile.Id, tile.Source, ct).ConfigureAwait(false)
                : null;
            var elevate = ShouldElevate(tile.Source, op.Operation, tile.IsMachineScope, installerType);
            var viaDeploy = await _deploy.RunAsync(SpecFor(tile, op.Operation, op.Quiet, elevate), _log, ct).ConfigureAwait(false);
            if (viaDeploy is not null)
                return new ActionResult(viaDeploy.Success, viaDeploy.Message, null);
        }

        return op.Operation == DeployOperation.Upgrade
            ? await src.UpgradeAsync(tile.Package, _log, ct).ConfigureAwait(false)
            : await src.InstallAsync(tile.Package, _log, ct).ConfigureAwait(false);
    }

    /// <summary>One op through <see cref="HeadlessPackageOp"/> with administrator rights: one UAC
    /// prompt, which the user sees and answers. Its output goes to atlas.log.</summary>
    private async Task<ActionResult> RunElevatedOpAsync(AppOperation op, CancellationToken ct)
    {
        var tile = op.Tile;
        _log($"{tile.Name}: {AppCatalogViewModel.SourceLabel(tile.Source)} needs administrator rights - approve the prompt to continue.");
        var code = await _elevated!.RunAsync(
            HeadlessPackageOp.BuildArgs(op.Operation, tile.Source, tile.Id, tile.Name), ct).ConfigureAwait(false);
        return code switch
        {
            null => ActionResult.Skip($"{tile.Name}: not changed - administrator approval was declined."),
            0 => ActionResult.Ok($"{tile.Name}: done."),
            _ => ActionResult.Fail($"{tile.Name}: failed (exit {code}) - see atlas.log for the details."),
        };
    }

    /// <summary>Build the deploy spec for a tile op - winget id + auto-detect blockers (so a blocked
    /// install, like OBS held open by another app, prompts to close them via Atlas Deploy).
    ///
    /// <paramref name="quiet"/> picks the UI mode, and the difference matters: Interactive shows a
    /// window, asks before closing a blocking app, and relaunches elevated (one UAC prompt);
    /// NonInteractive stays headless and closes blockers without asking. Batches use the quiet form
    /// so a ten-app update isn't ten prompts - at the cost of not self-elevating, the same
    /// limitation the previous direct-winget batch path had.</summary>
    internal static DeploymentSpec SpecFor(AppTileViewModel tile, DeployOperation op, bool quiet = false, bool elevate = true) => new()
    {
        Elevate = elevate,
        Kind = InstallKind.Winget,
        Operation = op,
        WingetId = tile.Id,
        WingetSource = tile.Source,
        DisplayName = tile.Name,
        Mode = quiet ? DeployUiMode.NonInteractive : DeployUiMode.Interactive,
        AutoDetectBlockers = true,
    };
}
