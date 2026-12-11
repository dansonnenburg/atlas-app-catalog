using System;
using System.IO;
using System.Linq;
using Winstall.Models;
using Winstall.Services;

namespace Atlas;

/// <summary>The `Atlas.exe --check-updates` (and `--update-all`) entry point: no Avalonia
/// UI, just ask every package manager on the box what is outdated and - depending on settings -
/// toast and/or auto-install, writing a line-per-run log. This is what the Windows Scheduled Tasks
/// invoke. Mirrors the console's HeadlessCollect. Runs as the logged-on user so a toast can
/// surface, unless the task was registered to run whether or not anyone is logged on.</summary>
public static class HeadlessUpdateCheck
{

    /// <summary>Whether this run installs, or only checks. Pure.
    ///
    /// <c>--update-all</c> always installs. A plain <c>--check-updates</c> installs only for a schedule
    /// registered by an Atlas older than 1.8.0, whose single task did both; since then installing is
    /// the job of the dedicated <c>--update-all</c> tasks, and a check that also installed would race
    /// them.</summary>
    /// <summary>True when a per-user pass finds itself elevated, where winget would refuse every
    /// per-user app with 0x8A15007D.</summary>
    internal static bool UserPassBlocked(UpdateScope scope, bool elevated) =>
        scope == UpdateScope.User && elevated;

    internal static bool WillInstall(bool forceUpdateAll, AppCatalogSettings settings) =>
        forceUpdateAll || (settings.AutoInstall && !settings.InstallTasksV2);

    /// <summary>Runs the check. <paramref name="forceUpdateAll"/> (from --update-all) installs every
    /// update regardless of the AutoInstall setting.
    ///
    /// <paramref name="scope"/> (from --scope) says which half of the catalog this run may touch; when
    /// absent it follows this process's own token. Installs are ALWAYS scope-filtered, because winget
    /// draws a hard line: all-users apps need administrator rights, and per-user apps are refused from
    /// an administrator process (0x8A15007D). The elevated task takes one half and a normal-rights
    /// task the other, and neither wastes a night failing at the half it cannot do.</summary>
    public static int Run(bool forceUpdateAll = false, UpdateScope? scope = null)
    {
        var passScope = scope ?? UpdateScopeRouter.ForToken(Elevation.IsElevated);
        var store = new AppCatalogSettingsStore();
        var logPath = Path.Combine(store.DirectoryPath, "scheduled-update.log");

        // Three destinations on purpose: scheduled-update.log stays a plain one-line-per-event
        // history of unattended runs (easy to skim, nothing else in it), atlas.log is the joined-up
        // levelled log the UI also writes to, and the console is for running this by hand.
        void Log(string message)
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}";
            try { File.AppendAllText(logPath, line + Environment.NewLine); } catch { /* best-effort */ }
            AtlasLog.Info("[scheduled] " + message);
            Console.WriteLine(line);
        }

        try
        {
            // LoadMigrated, not Load: a machine that only ever runs unattended must still pick up
            // the apps that ship held by default, or the scheduled task would update the very
            // thing the default pin exists to protect.
            var settings = PinMigration.LoadMigrated(store);
            AtlasLog.Configure(settings.LogPath, settings.LogLevel);
            // Wait out anyone else's installer (an ansible run, Windows Update) rather than collide
            // with it, and retry an update that still reports one busy.
            var runner = new UpdateRunner(wait: new InstallerWait());
            var machineOnly = OperatingSystem.IsWindows()
                ? MachineScopeDetector.MachineOnlyDisplayNames()
                : new System.Collections.Generic.HashSet<string>();
            var deferredForUi = false;

            // Two different filters on purpose. The COUNT (what gets reported and toasted) hides
            // only excluded apps - "stop telling me" - so a held app still shows up as an update
            // that exists. The APPLY set additionally drops held apps. Before this, neither filter
            // existed here at all: the exclusion list was a GUI badge filter and nothing more, so
            // the scheduled task cheerfully updated apps the user had excluded.
            bool Countable(PackageUpgrade u) => !settings.IsExcluded(u.Id, u.AvailableVersion);
            bool Updatable(PackageUpgrade u) => settings.MayAutoUpdate(u.Id, u.AvailableVersion);
            bool InScope(PackageUpgrade u) => UpdateScopeRouter.ScopeOf(u, machineOnly) == passScope;

            var upgrades = runner.CheckAsync(Countable).GetAwaiter().GetResult();
            settings.LastCheckUtc = DateTime.UtcNow;
            settings.LastUpdateCount = upgrades.Count;
            Log($"Checked for updates: {upgrades.Count} available{(upgrades.Count > 0 ? " - " + string.Join(", ", upgrades.Select(u => u.Name)) : "")}.");

            if (upgrades.Count == 0)
            {
                store.Save(settings);
                return 0;
            }

            // Notify (throttled) unless we're about to auto-install everything anyway.
            var willInstall = WillInstall(forceUpdateAll, settings);

            // Never install underneath the window's own queue while it is working. Both would be
            // driving the same package managers at once, and the user's queue has the better claim:
            // they are watching it. Merely having the window open no longer counts - Atlas lives in
            // the tray from logon, so that test would have stopped every scheduled update for good.
            // The check itself is read-only, so it still runs and still notifies.
            if (willInstall && UiBusySignal.IsBusy())
            {
                Log("Atlas's window is installing - skipping the unattended install so it doesn't collide with that queue.");
                willInstall = false;
                deferredForUi = true;
            }
            if (!willInstall && OperatingSystem.IsWindows() && !deferredForUi)
            {
                var since = settings.LastNotifiedUtc is { } last ? DateTime.UtcNow - last : TimeSpan.MaxValue;
                var throttle = settings.NotifyThrottle;
                if (throttle is null || since >= throttle)
                {
                    ToastNotifier.ShowUpdatesAvailable(upgrades.Count);
                    settings.LastNotifiedUtc = DateTime.UtcNow;
                    Log("Toast shown.");
                }
                else
                {
                    Log($"Toast throttled (last shown {since.TotalHours:F1}h ago, " +
                        $"throttle {throttle.Value.TotalHours:F0}h).");
                }
            }

            if (willInstall && UserPassBlocked(passScope, Elevation.IsElevated))
            {
                // A per-user pass with an admin token would only collect 0x8A15007D failures. That
                // happens when the per-user task was registered to run signed out (an S4U logon keeps
                // the full admin token), e.g. by a hand-edited task: say so instead of failing per app.
                Log("Skipping the per-user updates: this pass is running as administrator, and winget " +
                    "refuses per-user apps from an administrator process. Save the schedule again in Atlas to fix the task.");
                willInstall = false;
            }

            if (willInstall)
            {
                var who = passScope == UpdateScope.Machine ? "apps installed for all users" : "apps installed just for you";
                Log((forceUpdateAll ? "Updating all (forced via --update-all)" : "AutoInstall on - updating all") +
                    $": {who}...");
                var result = runner.UpdateAllAsync(Log, Updatable, InScope).GetAwaiter().GetResult();
                Log($"Result: {result.Summary}");
                // Re-check so the recorded count reflects what's left (e.g. an app that failed, or
                // one that was held - a held app is still an update that exists).
                var remaining = runner.CheckAsync(Countable).GetAwaiter().GetResult();
                settings.LastUpdateCount = remaining.Count;
            }

            store.Save(settings);
            return 0;
        }
        catch (Exception ex)
        {
            AtlasLog.Error("[scheduled] run failed", ex);
            Log($"FATAL: {ex.Message}");
            return 99;
        }
    }
}
