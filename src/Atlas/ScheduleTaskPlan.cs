using System.Collections.Generic;
using Winstall.Models;

namespace Atlas;

/// <summary>One scheduled task Atlas wants registered.</summary>
public sealed record PlannedTask(string Name, string Arguments, CollectSchedule Schedule, ScheduleOptions Options)
{
    /// <summary>Registering this one needs administrator rights (one UAC prompt from the window).</summary>
    public bool Elevated => Options.Elevated;
}

/// <summary>Which scheduled tasks a set of schedule settings means, as a pure function.
///
/// The 1.8.0 layout, and why:
/// <list type="bullet">
/// <item>Notify only (auto-install off): one normal-rights "Atlas Update Check" running
///   <c>--check-updates</c>. Reading what is outdated needs no rights.</item>
/// <item>Auto-install on: TWO install tasks, because winget splits the catalog in half and no single
///   process can do both halves. "Atlas Update Install" runs with highest privileges and updates
///   apps installed for all users, plus Chocolatey; "Atlas Update Install (user)" runs with normal
///   rights, a little later, and updates apps installed just for this user - which winget refuses
///   from an administrator process (0x8A15007D). Both are unattended: the only prompt is the one
///   that registers the elevated task.</item>
/// <item>Split check on: the notify-only check also runs on its own, more frequent cadence.</item>
/// </list>
/// Every task not in <see cref="Register"/> is in <see cref="Remove"/>, so switching modes never
/// leaves an orphan running the old way.</summary>
public static class ScheduleTaskPlan
{
    public const string MachineInstallArgs = "--update-all --scope machine";
    public const string UserInstallArgs = "--update-all --scope user";

    public static (IReadOnlyList<PlannedTask> Register, IReadOnlyList<string> Remove) For(AppCatalogSettings s)
    {
        var register = new List<PlannedTask>();

        if (s.AutoInstall)
        {
            register.Add(new PlannedTask(AtlasConstants.InstallTaskName, MachineInstallArgs,
                s.ToSchedule(), s.ToMachineInstallOptions()));
            register.Add(new PlannedTask(AtlasConstants.UserInstallTaskName, UserInstallArgs,
                s.ToUserInstallSchedule(), s.ToUserInstallOptions()));
            if (s.SplitCheckTask)
                register.Add(new PlannedTask(AtlasConstants.UpdateTaskName, AtlasConstants.CheckUpdatesArg,
                    s.ToCheckSchedule(), s.ToCheckScheduleOptions()));
        }
        else
        {
            register.Add(new PlannedTask(AtlasConstants.UpdateTaskName, AtlasConstants.CheckUpdatesArg,
                s.SplitCheckTask ? s.ToCheckSchedule() : s.ToSchedule(), s.ToCheckScheduleOptions()));
        }

        var remove = new List<string>();
        foreach (var name in AllTaskNames)
            if (!register.Exists(t => t.Name == name)) remove.Add(name);

        return (register, remove);
    }

    /// <summary>Every task name Atlas has ever registered, for removal.</summary>
    public static IReadOnlyList<string> AllTaskNames { get; } = new[]
    {
        AtlasConstants.UpdateTaskName,
        AtlasConstants.InstallTaskName,
        AtlasConstants.UserInstallTaskName,
    };
}
