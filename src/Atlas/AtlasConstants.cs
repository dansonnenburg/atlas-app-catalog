namespace Atlas;

/// <summary>Atlas-specific identifiers that the product supplies to the neutral Winstall engine
/// (the engine no longer hardcodes any product names).</summary>
public static class AtlasConstants
{
    /// <summary>The Windows Scheduled Task name for Atlas's background update check. Notify-only
    /// and cheap, so it can run often.</summary>
    public const string UpdateTaskName = "Atlas Update Check";

    /// <summary>The separate task that actually installs updates. Split from the check because the
    /// two want opposite cadences: you want to be told promptly, but you want installs to happen in
    /// one quiet window - one task doing both forces a single compromise interval.</summary>
    public const string InstallTaskName = "Atlas Update Install";

    /// <summary>The normal-rights partner of <see cref="InstallTaskName"/>. Since 1.8.0 that task runs
    /// elevated and updates only apps installed for all users; this one updates the apps installed just
    /// for this user, which winget refuses to touch from an administrator process (0x8A15007D).</summary>
    public const string UserInstallTaskName = "Atlas Update Install (user)";

    /// <summary>How long after the elevated pass the per-user pass starts, so the two never drive the
    /// package managers at the same moment.</summary>
    public static readonly System.TimeSpan UserPassOffset = System.TimeSpan.FromMinutes(15);

    /// <summary>Launch flag used by the start-with-Windows entry: open hidden in the tray.</summary>
    public const string StartupArg = "--startup";

    /// <summary>The HKCU Run value that starts Atlas at logon.</summary>
    public const string RunValueName = "Atlas App Catalog";

    /// <summary>Event a second launch sets to ask the running Atlas to show its window.</summary>
    public const string ShowSignalName = @"Local\Atlas.AppCatalog.Show";

    /// <summary>Headless flag: run the scheduled update check and exit (no window).</summary>
    public const string CheckUpdatesArg = "--check-updates";

    /// <summary>Headless flag: update everything outdated and exit (no window).</summary>
    public const string UpdateAllArg = "--update-all";

    /// <summary>Name of the machine-wide slot that keeps one Atlas window open at a time, and that
    /// a headless run checks so it never installs underneath an interactive session.</summary>
    public const string UiSlotName = @"Local\Atlas.AppCatalog.Ui";

    /// <summary>Env var that redirects Atlas's per-user data directory (settings.json, catalog.json,
    /// the logs) away from %APPDATA%\Atlas. Set by the test project so a test run never edits the
    /// developer's real settings, and useful for running a dev build against throwaway state.</summary>
    public const string AppDataOverrideVar = "ATLAS_APPDATA";

    /// <summary>The bundled deploy tool Atlas launches for the close-apps/defer install UX.</summary>
    public const string DeployExeName = "Atlas.Deploy.exe";

    /// <summary>Env var that, when set to an existing file path, overrides deploy-exe discovery.
    /// Lets a dev build point at a freshly built Atlas.Deploy.exe without copying it alongside.</summary>
    public const string DeployExeOverrideVar = "ATLAS_DEPLOY_EXE";
}
