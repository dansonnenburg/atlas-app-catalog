using System.Runtime.InteropServices;
using Winstall.Models;
using Microsoft.Win32;

namespace Winstall.Services;

/// <summary>The user's answer to the "please close these apps" prompt. Cancel is first (the default)
/// so closing the dialog via X/Escape - which yields default(CloseDecision) - safely cancels rather
/// than proceeding.</summary>
public enum CloseDecision { Cancel, Close, Defer, Continue }

/// <summary>How the deployment surfaces to the user. The Avalonia app implements this with dialogs;
/// <see cref="SilentDeploymentUi"/> auto-closes without prompting for Silent/NonInteractive runs.</summary>
public interface IDeploymentUi
{
    void Log(string line);
    void Progress(string step);
    Task<CloseDecision> PromptCloseAsync(IReadOnlyList<string> appNames, int defersRemaining, bool allowDefer);
}

/// <summary>Non-interactive UI: logs via a callback and always auto-closes blockers.</summary>
public sealed class SilentDeploymentUi : IDeploymentUi
{
    private readonly Action<string> _log;
    public SilentDeploymentUi(Action<string>? log = null) => _log = log ?? (_ => { });
    public void Log(string line) => _log(line);
    public void Progress(string step) => _log(step);
    public Task<CloseDecision> PromptCloseAsync(IReadOnlyList<string> appNames, int defersRemaining, bool allowDefer) =>
        Task.FromResult(CloseDecision.Close);
}

public sealed record DeploymentResult(DeploymentOutcome Outcome, int ExitCode, string Message)
{
    public bool Success => DeploymentExitCode.IsSuccess(Outcome);
    public static DeploymentResult From(int exitCode) =>
        new(DeploymentExitCode.Classify(exitCode), exitCode, DeploymentExitCode.Describe(DeploymentExitCode.Classify(exitCode), exitCode));
}

/// <summary>The PSADT-style deployment brain: pre-checks -&gt; detect/close blocking apps (prompt with
/// defer in Interactive, auto-close in Silent) -&gt; optional block-execution -&gt; pre-actions -&gt;
/// install (winget / MSI / EXE) -&gt; classify exit -&gt; post-actions. Drives both the Deploy app's UI
/// and its headless mode via <see cref="IDeploymentUi"/>. All package/close/detect primitives are the
/// already-tested Core services; this is the orchestration.</summary>
public sealed class LocalDeploymentRunner
{
    private const int CloseGraceSeconds = 20;
    private readonly InstallerRunner _installer = new();

    public async Task<DeploymentResult> RunAsync(DeploymentSpec spec, IDeploymentUi ui, CancellationToken ct = default)
    {
        // 1. Pre-checks
        if (spec.MinFreeDiskMb > 0 && TryGetFreeDiskMb(out var freeMb) && freeMb < spec.MinFreeDiskMb)
            return Fail(1, $"Not enough free disk: {freeMb} MB free, {spec.MinFreeDiskMb} MB required.", ui);

        if (spec.RequireAcPower && IsOnBattery())
            return Fail(1, "On battery power - plug in before installing.", ui);

        // 2. Detect + resolve blockers. For a winget op with no explicit ScanPaths, resolve the
        // installed app's directory from the registry so Restart Manager can find what's holding its
        // files (the OBS fix: Brave/ollama holding OBS's DLLs).
        IReadOnlyList<string> scanPaths = spec.ScanPaths;
        if (scanPaths.Count == 0 && spec.AutoDetectBlockers && spec.Kind == InstallKind.Winget && OperatingSystem.IsWindows())
        {
            // Union the registry-resolved install dir with any well-known extra dirs (OBS keeps a
            // second blocker dir under ProgramData), so both get scanned - not fallback-only.
            scanPaths = InstalledAppLocator.FindInstallDirs(spec.DisplayTitle)
                .Concat(WellKnownInstallDirs.ForWingetId(spec.WingetId))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        using var block = spec.BlockExecution ? new ExecutionBlocker(spec.CloseProcesses, ui.Log) : null;

        // 3. Pre-actions
        await RunActionsAsync(spec.PreActions, "pre", ui, ct);

        // 4. Attempt: close blockers (prompt in Interactive) -> install. If it still fails while the
        // app's files remain locked (a blocker respawned, or the close raced the installer), retry
        // once, auto-closing without re-prompting.
        var attempt = await AttemptAsync(spec, ui, scanPaths, promptAllowed: spec.Mode == DeployUiMode.Interactive, ct);
        if (attempt.Aborted) return attempt.Result;
        var result = attempt.Result;

        if (!result.Success && spec.AutoDetectBlockers && OperatingSystem.IsWindows()
            && FileLockDetector.GetLockingProcesses(scanPaths).Count > 0)
        {
            ui.Log("Install failed and the app's files are still in use - closing blockers and retrying once...");
            var retry = await AttemptAsync(spec, ui, scanPaths, promptAllowed: false, ct);
            if (!retry.Aborted) result = retry.Result;
        }

        // 5. Post-actions (only on success)
        if (result.Success) await RunActionsAsync(spec.PostActions, "post", ui, ct);

        return result;
    }

    /// <summary>One close-then-install pass. Returns Aborted=true (with the result) when the user
    /// cancels/defers, so the caller doesn't retry.</summary>
    private async Task<(bool Aborted, DeploymentResult Result)> AttemptAsync(
        DeploymentSpec spec, IDeploymentUi ui, IReadOnlyList<string> scanPaths, bool promptAllowed, CancellationToken ct)
    {
        var detected = spec.AutoDetectBlockers && OperatingSystem.IsWindows()
            ? FileLockDetector.GetLockingProcesses(scanPaths)
            : Array.Empty<LockingProcess>();
        var targets = ProcessCloser.ResolveRunningBlockers(spec.CloseProcesses, detected);
        var names = ProcessCloser.DisplayNames(targets);

        if (names.Count > 0)
        {
            var doClose = true;
            if (promptAllowed)
            {
                switch (await ui.PromptCloseAsync(names, spec.DeferTimes, spec.AllowDefer))
                {
                    case CloseDecision.Cancel:
                        return (true, Fail(DeploymentExitCode.MsiUserCancelled, "Cancelled by the user.", ui));
                    case CloseDecision.Defer:
                        return (true, new DeploymentResult(DeploymentOutcome.Deferred, DeploymentExitCode.Deferred, "Deferred by the user."));
                    case CloseDecision.Continue:
                        doClose = false;
                        ui.Log("Continuing without closing the listed apps.");
                        break;
                    case CloseDecision.Close:
                        break;
                }
            }

            if (doClose)
            {
                ui.Progress($"Closing {string.Join(", ", names)}...");
                await ProcessCloser.CloseAsync(targets, CloseGraceSeconds, ui.Log, ct);
                await WaitForFilesFreeAsync(scanPaths, ui, ct); // don't race the installer against a lagging handle release
            }
        }

        ui.Progress($"Installing {spec.DisplayTitle}...");
        int exitCode;
        try
        {
            exitCode = await InstallAsync(spec, ui, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return (false, Fail(1, $"Install failed to start: {ex.Message}", ui));
        }

        // winget can refuse an in-place upgrade when the new installer's technology differs from the
        // installed one (e.g. PowerShell). Recover automatically: uninstall the old version, then
        // install the new one - what winget's own message tells the user to do by hand.
        if (spec.Kind == InstallKind.Winget && spec.Operation == DeployOperation.Upgrade
            && WingetExitCodes.IsInstallTechnologyDifferent(exitCode))
        {
            exitCode = await UpgradeByReinstallAsync(spec, ui, ct);
        }

        var result = DeploymentResult.From(exitCode);
        ui.Log(result.Message);
        return (false, result);
    }

    /// <summary>The fallback for winget's "install technology different" refusal: uninstall the installed
    /// version, then install the new one. Returns the install's exit code (the uninstall is best-effort -
    /// the app may already be gone). Blockers were already closed by the surrounding attempt.</summary>
    private async Task<int> UpgradeByReinstallAsync(DeploymentSpec spec, IDeploymentUi ui, CancellationToken ct)
    {
        var id = spec.WingetId ?? "";
        ui.Log("Installer type changed - uninstalling the old version, then installing the new one...");
        ui.Progress($"Uninstalling {spec.DisplayTitle}...");
        try { await _installer.RunProcessAsync("winget", InstalledPackagesService.BuildUninstallArguments(id), ui.Log, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { ui.Log($"Uninstall step failed (continuing to install): {ex.Message}"); }

        ui.Progress($"Installing {spec.DisplayTitle}...");
        return await _installer.RunProcessAsync("winget", LocalInstallService.BuildInstallArguments(id, spec.WingetSource ?? ""), ui.Log, ct);
    }

    /// <summary>Poll Restart Manager until the app's files are actually released (or a timeout), so the
    /// installer isn't launched while a just-killed process is still releasing its handle.</summary>
    private static async Task WaitForFilesFreeAsync(IReadOnlyList<string> scanPaths, IDeploymentUi ui, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || scanPaths.Count == 0) return;

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            var holders = FileLockDetector.GetLockingProcesses(scanPaths);
            if (holders.Count == 0) return;
            ui.Log($"Waiting for file locks to release: {string.Join(", ", holders.Select(h => h.ProcessName).Distinct())}");
            await Task.Delay(1000, ct);
        }

        var remaining = FileLockDetector.GetLockingProcesses(scanPaths);
        if (remaining.Count > 0)
            ui.Log($"Still locked by {string.Join(", ", remaining.Select(h => h.ProcessName).Distinct())} - proceeding anyway.");
    }

    private async Task<int> InstallAsync(DeploymentSpec spec, IDeploymentUi ui, CancellationToken ct) => spec.Kind switch
    {
        InstallKind.Msi => await _installer.RunMsiAsync(spec.InstallerPath ?? "", spec.InstallArgs, ui.Log, ct),
        InstallKind.Exe => await _installer.RunExeAsync(spec.InstallerPath ?? "", spec.InstallArgs, ui.Log, ct),
        _ => await _installer.RunProcessAsync("winget", BuildWingetArgs(spec), ui.Log, ct),
    };

    /// <summary>winget argv for the spec's operation, reusing the already-tested builders.</summary>
    public static IReadOnlyList<string> BuildWingetArgs(DeploymentSpec spec)
    {
        var id = spec.WingetId ?? "";
        return spec.Operation switch
        {
            DeployOperation.Upgrade => InstalledPackagesService.BuildUpgradeArguments(
                id,
                OperatingSystem.IsWindows()
                    ? MachineScopeDetector.AllUsersOverrideFor(spec.DisplayName)
                    : null),
            DeployOperation.Uninstall => InstalledPackagesService.BuildUninstallArguments(id),
            _ => LocalInstallService.BuildInstallArguments(id, spec.WingetSource),
        };
    }

    private static async Task RunActionsAsync(IReadOnlyList<string> actions, string phase, IDeploymentUi ui, CancellationToken ct)
    {
        foreach (var action in actions)
        {
            if (string.IsNullOrWhiteSpace(action)) continue;
            ui.Log($"[{phase}] {action}");
            try
            {
                var runner = new InstallerRunner();
                await runner.RunProcessAsync("cmd.exe", new[] { "/c", action }, ui.Log, ct);
            }
            catch (Exception ex) { ui.Log($"[{phase}] action failed: {ex.Message}"); }
        }
    }

    private static DeploymentResult Fail(int code, string message, IDeploymentUi ui)
    {
        ui.Log(message);
        return new DeploymentResult(DeploymentOutcome.Failed, code, message);
    }

    private static bool TryGetFreeDiskMb(out long freeMb)
    {
        freeMb = 0;
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrEmpty(root)) return false;
            freeMb = new DriveInfo(root).AvailableFreeSpace / (1024 * 1024);
            return true;
        }
        catch { return false; }
    }

    private static bool IsOnBattery()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            if (GetSystemPowerStatus(out var status))
                return status.ACLineStatus == 0; // 0 = offline (battery), 1 = online, 255 = unknown
        }
        catch { }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
}

/// <summary>Blocks the configured apps from relaunching during the install via Image File Execution
/// Options (a no-op Debugger shim), reverted on dispose. Requires elevation to write HKLM; if it
/// can't, it logs and does nothing (the install still proceeds). Idempotent revert.</summary>
internal sealed class ExecutionBlocker : IDisposable
{
    private const string IfeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    private readonly List<string> _blocked = new();
    private readonly Action<string> _log;

    public ExecutionBlocker(IEnumerable<string> processNames, Action<string> log)
    {
        _log = log;
        if (!OperatingSystem.IsWindows()) return;

        foreach (var name in ProcessCloser.MergeConfiguredNames(processNames))
        {
            var exe = name + ".exe";
            try
            {
                using var key = Registry.LocalMachine.CreateSubKey($@"{IfeoRoot}\{exe}");
                // conhost /? is a harmless no-op "debugger" that just exits, blocking the real launch.
                key!.SetValue("Debugger", "\"%SystemRoot%\\System32\\conhost.exe\" --headless cmd /c exit");
                _blocked.Add(exe);
            }
            catch (Exception ex)
            {
                _log($"BlockExecution for {exe} skipped (needs elevation): {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var exe in _blocked)
        {
            try { Registry.LocalMachine.DeleteSubKeyTree($@"{IfeoRoot}\{exe}", throwOnMissingSubKey: false); }
            catch (Exception ex) { _log($"Could not revert BlockExecution for {exe}: {ex.Message}"); }
        }
    }
}
