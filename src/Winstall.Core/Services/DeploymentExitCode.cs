namespace Winstall.Services;

/// <summary>What a deployment ended up doing, derived from the installer's raw exit code.</summary>
public enum DeploymentOutcome { Installed, AlreadyCurrent, RebootRequired, Cancelled, Deferred, Failed }

/// <summary>Classifies a raw installer exit code into PSADT's conventions. Pure + static so the
/// mapping is unit-tested without running an installer. winget, msiexec and typical EXE installers
/// share enough of these codes that one table covers them; winget's own result codes (0x8A15____) are
/// decoded via <see cref="WingetExitCodes"/> so "already current" reads as success and the rest get a
/// human message instead of a raw negative code. Anything unrecognized is a failure.</summary>
public static class DeploymentExitCode
{
    /// <summary>The exit code the deploy tool returns when the user defers (mirrors PSADT's 60012).</summary>
    public const int Deferred = 60012;

    public const int RebootRequired = 3010;      // ERROR_SUCCESS_REBOOT_REQUIRED
    public const int MsiUserCancelled = 1602;    // ERROR_INSTALL_USEREXIT
    public const int ExeUserCancelled = 1223;    // ERROR_CANCELLED

    public static DeploymentOutcome Classify(int exitCode) => exitCode switch
    {
        0 => DeploymentOutcome.Installed,
        RebootRequired => DeploymentOutcome.RebootRequired,
        MsiUserCancelled or ExeUserCancelled => DeploymentOutcome.Cancelled,
        Deferred => DeploymentOutcome.Deferred,
        _ when WingetExitCodes.IsAlreadyCurrent(exitCode) => DeploymentOutcome.AlreadyCurrent,
        _ => DeploymentOutcome.Failed,
    };

    /// <summary>Installed, installed-pending-reboot, and already-current all mean the machine is at the
    /// desired version - none is a failure.</summary>
    public static bool IsSuccess(DeploymentOutcome outcome) =>
        outcome is DeploymentOutcome.Installed or DeploymentOutcome.RebootRequired or DeploymentOutcome.AlreadyCurrent;

    public static string Describe(DeploymentOutcome outcome, int exitCode) => outcome switch
    {
        DeploymentOutcome.Installed => "Installed successfully.",
        DeploymentOutcome.AlreadyCurrent => "Already up to date.",
        DeploymentOutcome.RebootRequired => "Installed - a reboot is required to finish.",
        DeploymentOutcome.Cancelled => "Cancelled by the user.",
        DeploymentOutcome.Deferred => "Deferred by the user.",
        _ => $"Failed: {WingetExitCodes.Describe(exitCode)}",
    };
}
