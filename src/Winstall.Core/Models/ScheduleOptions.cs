namespace Winstall.Models;

/// <summary>How a scheduled task should behave, beyond its cadence.
///
/// These cannot all be expressed as <c>schtasks</c> command-line flags - "start as soon as possible
/// after a missed start" has no flag at all - so a task that needs them is registered from task XML
/// instead. Defaults match what the plain flag-based registration produced, so an unchanged caller
/// gets unchanged behaviour: logged-on only, least privilege, no catch-up run.</summary>
public sealed record ScheduleOptions
{
    /// <summary>Run whether or not the user is logged on. Registered as an S4U principal, so the
    /// task still stores no password - at the cost of the run having no access to network resources
    /// or to anything that needs the interactive session (a toast will not appear with nobody
    /// logged on, which is why a notify-only check is better left logged-on-only).</summary>
    public bool RunWhetherLoggedOn { get; init; }

    /// <summary>Start as soon as possible after a missed start - a machine that was asleep at the
    /// scheduled time still gets its run. Without this a laptop that is never awake at 02:00 simply
    /// never updates.</summary>
    public bool StartWhenAvailable { get; init; }

    /// <summary>Run with the highest privileges available to the principal. Off by default: an
    /// install that needs elevation is better handled by the deploy tool's own elevation prompt than
    /// by silently giving a scheduled task admin rights.</summary>
    public bool Elevated { get; init; }

    /// <summary>Give up if the run is still going after this long, so a hung installer cannot block
    /// every later run. <c>null</c> means no limit.</summary>
    public TimeSpan? ExecutionTimeLimit { get; init; } = TimeSpan.FromHours(2);

    /// <summary>True when any option needs more than the flag-based registration can express.</summary>
    public bool NeedsXml => RunWhetherLoggedOn || StartWhenAvailable || Elevated || ExecutionTimeLimit is not null;

    public static ScheduleOptions Default => new();
}
