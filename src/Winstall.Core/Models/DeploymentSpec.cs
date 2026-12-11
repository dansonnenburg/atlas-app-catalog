using System.Text.Json;
using System.Text.Json.Serialization;

namespace Winstall.Models;

/// <summary>What kind of installer the deploy runner invokes.</summary>
public enum InstallKind { Winget, Msi, Exe }

/// <summary>Install, upgrade, or uninstall the target.</summary>
public enum DeployOperation { Install, Upgrade, Uninstall }

/// <summary>Interactive shows the close-apps/progress dialogs; Silent/NonInteractive run headless
/// (auto-closing blockers without prompting), like PSADT's DeployMode.</summary>
public enum DeployUiMode { Interactive, Silent, NonInteractive }

/// <summary>The contract between the App Catalog (and any caller) and the native deploy
/// runner: what to install and how to handle blocking apps / deferral / pre-checks - a native
/// superset of <see cref="PsadtDeployment"/> (same CloseProcesses/AllowDefer/DeferTimes/InstallArgs
/// semantics) covering winget and local MSI/EXE. Serialized to JSON and passed via --spec.</summary>
public sealed class DeploymentSpec
{
    public string AppId { get; set; } = "";
    public string DisplayName { get; set; } = "";

    public InstallKind Kind { get; set; } = InstallKind.Winget;
    public DeployOperation Operation { get; set; } = DeployOperation.Install;
    public DeployUiMode Mode { get; set; } = DeployUiMode.Interactive;

    /// <summary>Whether an interactive deploy should relaunch itself with administrator rights first.
    /// True by default, which is what it always did. The caller turns it off for a package installed
    /// just for this user (a portable app, an MSIX, or anything registered only in HKCU): winget
    /// REFUSES those from an administrator process with 0x8A15007D, ADMIN_CONTEXT_ACTION_PROHIBITED -
    /// which is exactly how installing Claude Code from Atlas failed.</summary>
    public bool Elevate { get; set; } = true;

    // --- winget target ---
    public string? WingetId { get; set; }
    public string WingetSource { get; set; } = "winget";

    // --- local installer target (MSI/EXE) ---
    public string? InstallerPath { get; set; }

    /// <summary>Extra silent switches. For an MSI these append to msiexec's /qn /norestart; for an
    /// EXE they are the whole argument list.</summary>
    public string? InstallArgs { get; set; }

    // --- close-apps / deferral ---

    /// <summary>Bare process names to close before installing (no .exe), e.g. "obs64", "brave".</summary>
    public List<string> CloseProcesses { get; set; } = new();

    /// <summary>Also auto-detect the processes holding the target's files (Restart Manager over
    /// <see cref="ScanPaths"/>) and offer to close them - the fix for OBS-style exit-code-6 blocks.</summary>
    public bool AutoDetectBlockers { get; set; } = true;

    /// <summary>Directories/files to scan for lock-holders (typically the app's install dir on an
    /// upgrade). Empty = nothing extra to scan.</summary>
    public List<string> ScanPaths { get; set; } = new();

    public bool AllowDefer { get; set; } = true;

    public int DeferTimes { get; set; } = 3;

    // --- fuller-PSADT options ---

    /// <summary>Block the app from relaunching during the install (IFEO debugger shim, reverted after).</summary>
    public bool BlockExecution { get; set; }

    /// <summary>Command lines run before the install (PSADT pre-actions).</summary>
    public List<string> PreActions { get; set; } = new();

    /// <summary>Command lines run after a successful install (PSADT post-actions).</summary>
    public List<string> PostActions { get; set; } = new();

    /// <summary>Minimum free disk (MB) on the system drive required before installing; 0 = no check.</summary>
    public long MinFreeDiskMb { get; set; }

    /// <summary>Require AC power (not on battery) before installing.</summary>
    public bool RequireAcPower { get; set; }

    public bool IsMsi => Kind == InstallKind.Msi;

    /// <summary>A human title for the dialogs.</summary>
    public string DisplayTitle => !string.IsNullOrWhiteSpace(DisplayName)
        ? DisplayName
        : !string.IsNullOrWhiteSpace(AppId) ? AppId
        : WingetId ?? (InstallerPath is { } p ? Path.GetFileName(p) : "application");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static DeploymentSpec FromJson(string json) =>
        JsonSerializer.Deserialize<DeploymentSpec>(json, JsonOptions) ?? new DeploymentSpec();
}
