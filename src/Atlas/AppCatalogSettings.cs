using Winstall.Models;

namespace Atlas;

/// <summary>Persisted settings + state for Atlas's scheduled update checks.
/// Non-secret, so plain JSON (not DPAPI) at %APPDATA%\Atlas\settings.json. The cadence
/// fields mirror <see cref="CollectSchedule"/> but are stored flat (string time, enum-by-name) so the
/// file is human-readable and stable; <see cref="ToSchedule"/> reconstitutes the real schedule.</summary>
public sealed class AppCatalogSettings
{
    /// <summary>Whether a Windows Scheduled Task is registered for the headless update check.</summary>
    public bool ScheduleEnabled { get; set; }

    public ScheduleMode Mode { get; set; } = ScheduleMode.Daily;

    /// <summary>"HH:mm" - kept as a string so it round-trips cleanly and matches the UI text box.</summary>
    public string TimeOfDay { get; set; } = "09:00";

    public List<DayOfWeek> Days { get; set; } = new() { DayOfWeek.Monday };

    public int IntervalHours { get; set; } = 6;

    /// <summary>Apply updates automatically on a scheduled check. Default OFF - notify-only.</summary>
    public bool AutoInstall { get; set; }

    // Pane sizes the user dragged. Stored as plain doubles rather than a GridLength so the JSON stays
    // readable and hand-editable, and clamped on read: a size saved from one window can be absurd on
    // another (a smaller screen, a different DPI), and a pane restored at 4px or 2000px wide reads as
    // a broken app with no way back. Defaults are the values these panes shipped with.

    /// <summary>Height of the install-log pane, in px.</summary>
    public double LogPaneHeight { get; set; } = DefaultLogPaneHeight;

    /// <summary>Width of the package explorer's category rail, in px.</summary>
    public double ExplorerRailWidth { get; set; } = DefaultExplorerRailWidth;

    /// <summary>Width of the package explorer's detail pane, in px.</summary>
    public double ExplorerDetailWidth { get; set; } = DefaultExplorerDetailWidth;

    public const double DefaultLogPaneHeight = 150;
    public const double DefaultExplorerRailWidth = 210;
    public const double DefaultExplorerDetailWidth = 320;

    /// <summary>Keep a restored pane size usable. A dragged size is only meaningful in the window it
    /// came from, so anything outside a sane band falls back to the default rather than being trusted
    /// - including NaN, which is what a hand-edited or truncated JSON value can parse to.</summary>
    public static double ClampPaneSize(double value, double @default, double min, double max) =>
        double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max ? @default : value;

    public double EffectiveLogPaneHeight =>
        ClampPaneSize(LogPaneHeight, DefaultLogPaneHeight, 60, 900);

    public double EffectiveExplorerRailWidth =>
        ClampPaneSize(ExplorerRailWidth, DefaultExplorerRailWidth, 120, 600);

    public double EffectiveExplorerDetailWidth =>
        ClampPaneSize(ExplorerDetailWidth, DefaultExplorerDetailWidth, 200, 800);

    /// <summary>Hours between notify-only update checks, when the check task is split from the
    /// install task. Four hours matches what PatchMyPC defaults to and is cheap: one `winget
    /// upgrade` plus one call per other manager.</summary>
    public int CheckIntervalHours { get; set; } = 4;

    /// <summary>Register the frequent notify-only check as its own task, separate from the install
    /// window. Off keeps the single-task behaviour Atlas shipped with.</summary>
    public bool SplitCheckTask { get; set; }

    /// <summary>Hours to wait before showing another "updates available" toast. Was a hard-coded 6
    /// hours; it is a setting because the right value depends entirely on how often you want to be
    /// interrupted. Zero means never throttle.</summary>
    public int NotifyThrottleHours { get; set; } = 6;

    /// <summary>Run scheduled tasks whether or not you are logged on. Note that a toast cannot
    /// appear with nobody signed in, so this is mainly useful for the install task.</summary>
    public bool RunWhetherLoggedOn { get; set; }

    /// <summary>Catch up a scheduled run that was missed because the machine was off or asleep.
    /// On by default: without it a machine that is never awake at the scheduled time never
    /// updates at all, which is a silent failure.</summary>
    public bool StartWhenAvailable { get; set; } = true;

    /// <summary>Show the Atlas icon in the notification area whenever Atlas runs, rather than only
    /// when one of the hide-to-tray behaviours below needs it. On by default: once minimising takes
    /// the window out of the taskbar, the tray icon is the only way back to it.</summary>
    public bool ShowTrayIcon { get; set; } = true;

    /// <summary>Minimising the window hides it to the notification area instead of leaving a
    /// taskbar button. On by default; <see cref="TrayDefaults"/> is what carries that default to a
    /// machine whose settings.json predates it.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>What the window's close button does: ask each time (the default), hide to the tray,
    /// or exit. Ask and Tray keep Atlas running in the notification area, so both force the icon.</summary>
    public CloseButtonAction CloseButton { get; set; } = CloseButtonAction.Ask;

    /// <summary>The old on/off "close to the tray" switch, read once from a settings.json that
    /// predates <see cref="CloseButton"/> and never written back (null after migration). True becomes
    /// Tray; false becomes the new default, Ask, because a silent exit is what the switch was off for
    /// and asking was the change requested.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("CloseToTray")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyCloseToTray { get; set; }

    /// <summary>Folds <see cref="LegacyCloseToTray"/> into <see cref="CloseButton"/>. Returns true
    /// when it changed something. Idempotent.</summary>
    public bool MigrateLegacyCloseToTray()
    {
        if (LegacyCloseToTray is not { } legacy) return false;
        if (legacy) CloseButton = CloseButtonAction.Tray;
        LegacyCloseToTray = null;
        return true;
    }

    /// <summary>How often the open app re-scans what is installed and what has an update, in
    /// minutes. 0 turns polling off. See <see cref="AutoRefreshInterval"/> for the bounds.</summary>
    public int AutoRefreshMinutes { get; set; } = DefaultAutoRefreshMinutes;

    public const int DefaultAutoRefreshMinutes = 60;
    public const int MinAutoRefreshMinutes = 5;
    public const int MaxAutoRefreshMinutes = 1440;

    /// <summary>The polling interval, or null for off. Clamped to 5 minutes - 24 hours: a scan asks
    /// every package manager on the box (seconds of winget and choco), so a 1-minute poll would keep
    /// them busy all day.</summary>
    public static TimeSpan? AutoRefreshInterval(int minutes) =>
        minutes <= 0 ? null : TimeSpan.FromMinutes(Math.Clamp(minutes, MinAutoRefreshMinutes, MaxAutoRefreshMinutes));

    /// <summary>Start hidden in the tray, for a shortcut placed in the Startup folder.</summary>
    public bool StartMinimized { get; set; }

    /// <summary>How much detail goes into the log file.</summary>
    public AtlasLogLevel LogLevel { get; set; } = AtlasLogLevel.Info;

    /// <summary>Override where the log is written. Empty means the default beside this file.</summary>
    public string LogPath { get; set; } = "";

    /// <summary>App ids never offered for automatic update, and never counted in the update badge.
    ///
    /// Semantics borrowed from PatchMyPC's per-app flags, but stored here rather than in scattered
    /// registry values. Improved on in one way: an entry may pin a version
    /// (<c>"Mozilla.Firefox@128.0"</c>), which excludes only that version, so a single bad release
    /// can be skipped without giving up on the app forever. PatchMyPC is all-or-nothing per app.</summary>
    public List<string> Exclusions { get; set; } = new();

    /// <summary>App ids HELD at their installed version: skipped by every automatic update path,
    /// but still counted and still badged.
    ///
    /// Deliberately NOT the same thing as <see cref="Exclusions"/>, and not a replacement for it.
    /// An exclusion means "stop telling me about this app at all"; a pin means "keep telling me,
    /// just never act on it without me". LightBurn is the motivating case: its version has to match
    /// the laser controller's firmware, so it must never move on its own - but you still want to
    /// know a new release exists, and you still want to be able to take it deliberately.
    ///
    /// Only whole-app ids here, no <c>id@version</c> form: "hold this app" is version-independent
    /// by definition. Skipping one bad release is what an exclusion entry is already for.</summary>
    public List<string> Pins { get; set; } = new();

    /// <summary>Detected app ids Atlas has already considered for a default hold.
    ///
    /// Default holds for DETECTED apps cannot ride the versioned migration the way catalog pins do:
    /// a detected app does not exist in the catalog when the migration runs - ViGEmBus is only known
    /// after `winget list` has answered. So the hold is applied when an id is first SEEN, and the id
    /// is recorded here so it is never considered again. Without that record, an app you
    /// deliberately unheld would be re-held on the next launch.</summary>
    public List<string> DetectedSeen { get; set; } = new();

    /// <summary>True when this detected id has already been through first-detection handling.</summary>
    public bool HasSeenDetected(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return false;
        foreach (var entry in DetectedSeen)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            if (string.Equals(entry.Trim(), appId.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Schema version of this file, so a one-time migration can run exactly once.
    /// 0 = written before pins existed (or never written at all).</summary>
    public int SettingsVersion { get; set; }

    /// <summary>True once <see cref="TrayDefaults"/> has run on this file.
    ///
    /// Deliberately its own stamp rather than a bump of <see cref="PinMigration.CurrentVersion"/>:
    /// raising that re-runs the pin union and re-pins every built-in default the user deliberately
    /// unpinned, which is far too much collateral for a tray default.</summary>
    public bool TrayDefaultsApplied { get; set; }

    /// <summary>Start Atlas at logon, hidden in the notification area. On by default: Atlas is a tray
    /// app now, and the tray is only useful if Atlas is in it. Uses the per-user Run key - Atlas runs
    /// with normal rights, so nothing about starting it needs a prompt or a scheduled task.</summary>
    public bool StartWithWindows { get; set; } = true;

    /// <summary>One-shot stamp for the 1.8.0 start-with-Windows default, kept apart from the other
    /// stamps for the same reason <see cref="TrayDefaultsApplied"/> is: so turning it off sticks.</summary>
    public bool StartupDefaultsApplied { get; set; }

    /// <summary>Set once the schedule has been saved in the 1.8.0 two-task layout (see
    /// <c>ScheduleTaskPlan</c>). Until then a task registered by an older Atlas is still the
    /// single-task kind, where <c>--check-updates</c> installs when auto-install is on; after it,
    /// installing belongs to the dedicated <c>--update-all</c> tasks and a check only checks.</summary>
    public bool InstallTasksV2 { get; set; }

    /// <summary>True when this app is held at its installed version.</summary>
    public bool IsPinned(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return false;
        foreach (var entry in Pins)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;
            if (string.Equals(entry.Trim(), appId.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Whether an automatic run (Update all, the scheduled task, the CLI's bulk apply) may
    /// update this app. Excluded apps are out because the user does not want to hear about them;
    /// pinned apps are out because the user wants to choose the moment. A deliberate per-app update
    /// does NOT go through here - that is the whole point of a pin rather than an exclusion.</summary>
    public bool MayAutoUpdate(string? appId, string? availableVersion = null) =>
        !IsExcluded(appId, availableVersion) && !IsPinned(appId);

    /// <summary>True when this app id is excluded, taking a pinned version into account.</summary>
    public bool IsExcluded(string? appId, string? availableVersion = null)
    {
        if (string.IsNullOrWhiteSpace(appId)) return false;

        foreach (var entry in Exclusions)
        {
            if (string.IsNullOrWhiteSpace(entry)) continue;

            var at = entry.LastIndexOf('@');
            var id = at > 0 ? entry[..at] : entry;
            var version = at > 0 ? entry[(at + 1)..] : "";

            if (!string.Equals(id.Trim(), appId.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

            // No version on the entry: the whole app is excluded.
            if (version.Length == 0) return true;

            // A pinned version excludes only that version, so the next release is offered again.
            if (string.Equals(version.Trim(), (availableVersion ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public DateTime? LastCheckUtc { get; set; }

    /// <summary>When the last "updates available" toast was shown - used to throttle notifications.</summary>
    public DateTime? LastNotifiedUtc { get; set; }

    public int LastUpdateCount { get; set; }

    /// <summary>The scheduler options for the task that does the work. Elevated exactly when it will
    /// actually install something: Chocolatey refuses to run at all without administrator rights, so
    /// an unelevated unattended run would fail every choco package silently, in the middle of the
    /// night, with nobody there to answer the UAC prompt the interactive app can offer.</summary>
    public ScheduleOptions ToScheduleOptions() => new()
    {
        RunWhetherLoggedOn = RunWhetherLoggedOn,
        StartWhenAvailable = StartWhenAvailable,
        Elevated = AutoInstall,
    };

    /// <summary>Options for the lighter notify-only check task: the same, minus the elevation. Asking
    /// what is outdated needs no rights, and a task that only ever reads should not hold admin.</summary>
    public ScheduleOptions ToCheckScheduleOptions() => ToScheduleOptions() with { Elevated = false };

    /// <summary>Options for the elevated install task, which since 1.8.0 updates only apps installed
    /// for all users (and Chocolatey). Always elevated - that is its whole purpose.</summary>
    public ScheduleOptions ToMachineInstallOptions() => ToScheduleOptions() with { Elevated = true };

    /// <summary>Options for the per-user install task. Never elevated: winget refuses to update an app
    /// installed just for this user from an administrator process (0x8A15007D). And never "whether or
    /// not signed in" either: Windows does not filter an administrator's token for that signed-out
    /// (S4U) logon, so even a LeastPrivilege S4U task runs at High integrity - measured on a live
    /// task. Only a signed-in (InteractiveToken) task really gets normal rights, so this pass runs
    /// while the user is signed in; StartWhenAvailable still applies to it.</summary>
    public ScheduleOptions ToUserInstallOptions() =>
        ToScheduleOptions() with { Elevated = false, RunWhetherLoggedOn = false };

    /// <summary>The per-user pass runs <see cref="AtlasConstants.UserPassOffset"/> after the elevated
    /// one, so the two never drive the package managers at once. For the every-N-hours cadence the
    /// offset shifts the whole series, which is the same thing.</summary>
    public CollectSchedule ToUserInstallSchedule()
    {
        var s = ToSchedule();
        return s with { TimeOfDay = s.TimeOfDay.Add(AtlasConstants.UserPassOffset) };
    }

    /// <summary>The cadence for the notify-only check task, when it is split out.</summary>
    public CollectSchedule ToCheckSchedule() => new()
    {
        Mode = ScheduleMode.HourlyInterval,
        TimeOfDay = TimeOnly.TryParse(TimeOfDay, out var t) ? t : new TimeOnly(9, 0),
        IntervalHours = Math.Clamp(CheckIntervalHours, 1, 24),
    };

    /// <summary>How long to wait between toasts, or <c>null</c> for never throttle.</summary>
    public TimeSpan? NotifyThrottle =>
        NotifyThrottleHours <= 0 ? null : TimeSpan.FromHours(NotifyThrottleHours);

    /// <summary>Rebuild the real <see cref="CollectSchedule"/> from the flat fields.</summary>
    public CollectSchedule ToSchedule() => new()
    {
        Mode = Mode,
        TimeOfDay = TimeOnly.TryParse(TimeOfDay, out var t) ? t : new TimeOnly(9, 0),
        Days = Days.Count > 0 ? Days : new List<DayOfWeek> { DayOfWeek.Monday },
        IntervalHours = IntervalHours < 1 ? 1 : IntervalHours,
    };
}

/// <summary>What the main window's close button does.</summary>
public enum CloseButtonAction
{
    /// <summary>Ask: minimise to the tray, exit, or cancel - with "don't ask again".</summary>
    Ask,
    /// <summary>Hide to the notification area; Exit on the tray menu quits.</summary>
    Tray,
    /// <summary>Close means close.</summary>
    Exit,
}
