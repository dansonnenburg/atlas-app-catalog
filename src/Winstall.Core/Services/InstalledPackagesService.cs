using System.Diagnostics;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Detects which packages are installed on THIS device (one `winget list` call -&gt; id→version
/// map, far cheaper than probing each app) and uninstalls them. Local only. Pairs with
/// <see cref="LocalInstallService"/>; the catalog flags installed apps and offers Uninstall.</summary>
public sealed class InstalledPackagesService
{
    /// <summary>Snapshot of installed packages as a winget-id → version map. Apps installed outside
    /// winget (choco/MSI) appear here too when winget correlates them to a manifest id. Returns empty
    /// if winget is missing - the catalog then just shows everything as available.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetInstalledAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "list", "--accept-source-agreements", "--disable-interactivity" })
            psi.ArgumentList.Add(a);

        Process proc;
        try { proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null."); }
        catch { return new Dictionary<string, string>(); }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        _ = proc.StandardError.ReadToEndAsync(ct);
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } throw; }

        return PackageSearchService.ParseInstalled(await stdoutTask);
    }

    /// <summary>As <see cref="GetInstalledAsync"/>, but keeping each row's display name and its own
    /// source, for a caller that wants to LIST what is installed rather than badge known ids.
    /// Registry-only rows (no source) are dropped - nothing can act on them.</summary>
    public async Task<IReadOnlyList<PackageSearchResult>> GetInstalledDetailedAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "list", "--accept-source-agreements", "--disable-interactivity" })
            psi.ArgumentList.Add(a);

        Process proc;
        try { proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null."); }
        catch { return Array.Empty<PackageSearchResult>(); }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        _ = proc.StandardError.ReadToEndAsync(ct);
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } throw; }

        return PackageSearchService.ParseInstalledDetailed(await stdoutTask);
    }

    /// <summary>Snapshot of apps with a newer version available (`winget upgrade`), keyed by winget
    /// id. Includes `--include-unknown` so apps with an unreadable installed version still surface;
    /// ParseUpgrades drops the "Unknown"-available noise. Empty if winget is missing.</summary>
    public async Task<IReadOnlyDictionary<string, PackageUpgrade>> GetUpgradesAsync(CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "upgrade", "--include-unknown", "--accept-source-agreements", "--disable-interactivity" })
            psi.ArgumentList.Add(a);

        Process proc;
        try { proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null."); }
        catch { return new Dictionary<string, PackageUpgrade>(); }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        _ = proc.StandardError.ReadToEndAsync(ct);
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } throw; }

        var map = new Dictionary<string, PackageUpgrade>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in PackageSearchService.ParseUpgrades(await stdoutTask))
            map[u.Id] = u;
        return map;
    }

    /// <summary>Builds the winget argv for a silent exact upgrade. Pure + static for unit testing.
    ///
    /// <paramref name="extra"/> carries per-app arguments the caller worked out from the machine - in
    /// practice <see cref="MachineScopeDetector.AllUsersOverrideFor"/>, which is what makes a
    /// machine-scope MSI upgrade land at all. It goes last so it wins where msiexec takes the final
    /// value of a repeated property.</summary>
    public static IReadOnlyList<string> BuildUpgradeArguments(string id, IEnumerable<string>? extra = null)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsWhiteSpace))
            throw new ArgumentException("A winget package id must be a single non-empty token.", nameof(id));

        var args = new List<string>
        {
            "upgrade", "--id", id, "--exact", "--silent",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
        };
        if (extra is not null) args.AddRange(extra);
        return args;
    }

    /// <summary>Runs a silent `winget upgrade --id &lt;id&gt;`, streaming progress to <paramref name="log"/>.
    /// Reads winget's own result codes: "already current" is reported as success (not a failure), and
    /// an "install technology different" refusal is recovered by uninstalling and reinstalling - so the
    /// batch "Update all" and the scheduled check stop reporting benign/recoverable cases as failures.</summary>
    public async Task<ActionResult> UpgradeAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
    {
        if (package is null) return ActionResult.Fail("No package selected.");

        // Worked out from the uninstall registry, not from the manifest: winget's own output never
        // reveals that a machine-wide MSI needs ALLUSERS=1, it just returns 0x8A150049.
        var extra = OperatingSystem.IsWindows()
            ? MachineScopeDetector.AllUsersOverrideFor(package.Name)
            : Array.Empty<string>();

        log($"winget upgrade --id {package.Id} --exact --silent" +
            (extra.Count > 0 ? " --custom \"ALLUSERS=1 MSIINSTALLPERUSER=\"" : ""));
        int code;
        try { code = await RunWingetAsync(BuildUpgradeArguments(package.Id, extra), log, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return ActionResult.Fail("Could not start winget. Is the Windows Package Manager installed and on PATH?", ex.Message);
        }

        if (code == 0) return ActionResult.Ok($"Updated {package.Name} ({package.Id}).");
        if (WingetExitCodes.IsAlreadyCurrent(code)) return ActionResult.Ok($"{package.Name} is already up to date.");

        if (WingetExitCodes.IsInstallTechnologyDifferent(code))
        {
            log($"{package.Name}: installer type changed - uninstalling the old version, then installing the new one...");
            try
            {
                await RunWingetAsync(BuildUninstallArguments(package.Id), log, ct);
                var installCode = await RunWingetAsync(LocalInstallService.BuildInstallArguments(package.Id, package.Source), log, ct);
                return installCode == 0
                    ? ActionResult.Ok($"Reinstalled {package.Name} at the new version.")
                    : ActionResult.Fail($"{package.Name}: {WingetExitCodes.Describe(installCode)}");
            }
            catch (OperationCanceledException) { throw; }
        }

        return ActionResult.Fail($"{package.Name}: {WingetExitCodes.Describe(code)}");
    }

    /// <summary>Starts winget with the given argv, streams stdout/stderr to <paramref name="log"/>, and
    /// returns its exit code. Shared by upgrade (incl. its uninstall+reinstall fallback).</summary>
    private static async Task<int> RunWingetAsync(IReadOnlyList<string> args, Action<string> log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null.");
        var outputTask = StreamLinesAsync(proc.StandardOutput, log, ct);
        var errorTask = StreamLinesAsync(proc.StandardError, line => log($"[stderr] {line}"), ct);
        try
        {
            await Task.WhenAll(outputTask, errorTask);
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }
        return proc.ExitCode;
    }

    /// <summary>Builds the winget argv for a silent exact uninstall. Pure + static for unit testing.</summary>
    public static IReadOnlyList<string> BuildUninstallArguments(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsWhiteSpace))
            throw new ArgumentException("A winget package id must be a single non-empty token.", nameof(id));

        return new List<string> { "uninstall", "--id", id, "--exact", "--silent", "--disable-interactivity" };
    }

    public async Task<ActionResult> UninstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
    {
        if (package is null) return ActionResult.Fail("No package selected.");

        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in BuildUninstallArguments(package.Id)) psi.ArgumentList.Add(a);

        log($"winget uninstall --id {package.Id} --exact --silent");

        Process proc;
        try
        {
            proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null.");
        }
        catch (Exception ex)
        {
            return ActionResult.Fail("Could not start winget. Is the Windows Package Manager installed and on PATH?", ex.Message);
        }

        var outputTask = StreamLinesAsync(proc.StandardOutput, log, ct);
        var errorTask = StreamLinesAsync(proc.StandardError, line => log($"[stderr] {line}"), ct);
        try
        {
            await Task.WhenAll(outputTask, errorTask);
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        return proc.ExitCode == 0
            ? ActionResult.Ok($"Uninstalled {package.Name} ({package.Id}).")
            : ActionResult.Fail($"winget exited with code {proc.ExitCode} uninstalling {package.Id}.");
    }

    private static async Task StreamLinesAsync(StreamReader reader, Action<string> log, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) log(trimmed);
        }
    }
}
