namespace Winstall.Services;

/// <summary>Maps winget's own result codes (the HRESULT range based at 0x8A150000) to human, actionable
/// messages, and flags the two codes that change control flow: "already current" (not a failure at all)
/// and "install technology different" (winget can't upgrade in place - the app must be uninstalled and
/// the new version installed fresh). Without this, Atlas surfaced these as an opaque
/// "Failed (exit code -1978335xxx)". The three codes below were verified against live winget output;
/// any other winget code gets a readable "winget error 0x..." instead of a huge negative decimal.</summary>
public static class WingetExitCodes
{
    /// <summary>High 16 bits shared by every winget result HRESULT (0x8A15____).</summary>
    public const int Base = unchecked((int)0x8A150000);

    /// <summary>"No available upgrade found / no newer package versions are available." A no-op, not a
    /// failure - the installed version is already current.</summary>
    public const int NoApplicableUpgrade = unchecked((int)0x8A15002B);

    /// <summary>"A newer version was found, but the install technology is different from the current
    /// version installed." winget refuses the in-place upgrade; uninstall + reinstall is required.</summary>
    public const int InstallTechnologyDifferent = unchecked((int)0x8A15008E);

    /// <summary>The installer itself failed to run - most often because the app's files are still in use
    /// (close the app and retry) or it needs elevation.</summary>
    public const int ShellExecInstallFailed = unchecked((int)0x8A150006);

    /// <summary>MSI_INSTALL_FAILED: msiexec ran and returned a failure. Verified 2026-12-09/10 on five
    /// machine-scope MSI apps, where the cause was always the same: winget passes
    /// <c>MSIINSTALLPERUSER=1</c> for a manifest that declares no scope - even when elevated - and an
    /// MSI whose app is already installed for all users refuses in its launch conditions with 1603.
    /// Neither elevation nor <c>--scope machine</c> changes it; <c>ALLUSERS=1 MSIINSTALLPERUSER=</c>
    /// does. Nothing in winget's own output hints at any of that, which is why this needs spelling
    /// out.</summary>
    public const int MsiInstallFailed = unchecked((int)0x8A150049);

    /// <summary>EXEC_UNINSTALL_COMMAND_FAILED: the package's uninstall command failed. Seen during an
    /// upgrade that has to remove the old version first, and for a machine-scope install that removal
    /// needs administrator rights.</summary>
    public const int UninstallCommandFailed = unchecked((int)0x8A150030);

    /// <summary>Whether a code is in winget's own result range (so we can give it a winget-flavoured
    /// message rather than treating it like a raw installer code).</summary>
    public static bool IsWingetCode(int code) => (code & unchecked((int)0xFFFF0000)) == Base;

    /// <summary>winget reports this when the installed version is already current - treat as success.</summary>
    public static bool IsAlreadyCurrent(int code) => code == NoApplicableUpgrade;

    /// <summary>winget can't upgrade in place because the new installer's technology differs; recover by
    /// uninstalling the old version and installing the new one.</summary>
    public static bool IsInstallTechnologyDifferent(int code) => code == InstallTechnologyDifferent;

    /// <summary>A human, actionable description of a winget (or other installer) exit code.</summary>
    public static string Describe(int code) => code switch
    {
        0 => "Succeeded.",
        NoApplicableUpgrade => "Already up to date (no newer version available).",
        InstallTechnologyDifferent =>
            "The installer type changed, so winget can't upgrade it in place - it will be uninstalled and the new version installed.",
        ShellExecInstallFailed =>
            "The installer failed to run (often because the app's files are still in use, or it needs elevation).",
        MsiInstallFailed =>
            "The installer refused to run. An app installed for all users can only be updated by an Atlas running as administrator.",
        UninstallCommandFailed =>
            "Removing the old version failed. This usually means the old version's installer registration is gone, so Windows cannot remove it - installing the new version directly is the way past it.",
        _ when IsWingetCode(code) => $"winget reported error 0x{(uint)code:X8}.",
        _ => $"exit code {code}.",
    };
}
