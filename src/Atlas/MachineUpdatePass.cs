using System;
using System.Threading;
using System.Threading.Tasks;
using Winstall.Services;

namespace Atlas;

/// <summary>The scheduler operations the all-users pass needs, so tests can stand in for schtasks.</summary>
public interface IScheduledTaskControl
{
    Task<string?> QueryXmlAsync(string taskName, CancellationToken ct = default);
    Task<bool> RunNowAsync(string taskName, CancellationToken ct = default);
    Task<bool> IsRunningAsync(string taskName, CancellationToken ct = default);
}

/// <summary><see cref="IScheduledTaskControl"/> over the real <see cref="ScheduledTaskService"/>.</summary>
public sealed class ScheduledTaskControl : IScheduledTaskControl
{
    private readonly ScheduledTaskService _service = new();

    public Task<string?> QueryXmlAsync(string taskName, CancellationToken ct = default) =>
        _service.QueryXmlAsync(taskName, ct);

    public async Task<bool> RunNowAsync(string taskName, CancellationToken ct = default) =>
        (await _service.RunNowAsync(taskName, ct)).Success;

    public Task<bool> IsRunningAsync(string taskName, CancellationToken ct = default) =>
        _service.IsRunningAsync(taskName, ct);
}

/// <summary>How the all-users pass ended.</summary>
public enum MachinePassOutcome
{
    /// <summary>Ran through the elevated scheduled task - no prompt.</summary>
    RanViaTask,
    /// <summary>Ran through one UAC prompt, because no elevated task is set up.</summary>
    RanViaPrompt,
    /// <summary>The UAC prompt was declined; nothing ran.</summary>
    Declined,
    /// <summary>It ran and reported failure.</summary>
    Failed,
}

/// <summary>The all-users half of "Update all", from a window that runs with normal rights.
///
/// First choice is the elevated "Atlas Update Install" task, started on demand: it was granted its
/// rights when the schedule was saved, so running it now needs no prompt at all. That is only safe
/// because of what the task is - a FIXED command, "update what is already installed", that takes no
/// package names from anything the user's own processes could write - so starting it cannot be
/// turned into "install anything as administrator".
///
/// Without that task (auto-update never set up, or set up by an older Atlas) it falls back to running
/// the same command through one UAC prompt.</summary>
public sealed class MachineUpdatePass
{
    public static readonly string[] Args = { AtlasConstants.UpdateAllArg, "--scope", "machine" };

    private readonly IScheduledTaskControl _tasks;
    private readonly IElevatedRunner _elevated;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public MachineUpdatePass(
        IScheduledTaskControl? tasks = null, IElevatedRunner? elevated = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _tasks = tasks ?? new ScheduledTaskControl();
        _elevated = elevated ?? new ElevatedRunner();
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
    }

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>How long to wait for a just-started task to show as running before assuming it
    /// already finished (a run with nothing to do can be over in under a second).</summary>
    public TimeSpan StartGrace { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Upper bound on one pass, matching the task's own execution limit.</summary>
    public TimeSpan MaxRun { get; init; } = TimeSpan.FromHours(2);

    public async Task<MachinePassOutcome> RunAsync(Action<string> log, CancellationToken ct = default)
    {
        var xml = await _tasks.QueryXmlAsync(AtlasConstants.InstallTaskName, ct);
        if (ScheduledTaskService.IsElevatedWithArgs(xml, ScheduleTaskPlan.MachineInstallArgs)
            && await _tasks.RunNowAsync(AtlasConstants.InstallTaskName, ct))
        {
            log("Updating apps installed for all users through the automatic-update task (no prompt needed)...");
            await WaitForTaskAsync(ct);
            return MachinePassOutcome.RanViaTask;
        }

        log("Updating apps installed for all users - approve the administrator prompt to continue...");
        var code = await _elevated.RunAsync(Args, ct);
        return code switch
        {
            null => MachinePassOutcome.Declined,
            0 => MachinePassOutcome.RanViaPrompt,
            _ => MachinePassOutcome.Failed,
        };
    }

    private async Task WaitForTaskAsync(CancellationToken ct)
    {
        var waited = TimeSpan.Zero;
        var seenRunning = false;

        while (waited < MaxRun)
        {
            var running = await _tasks.IsRunningAsync(AtlasConstants.InstallTaskName, ct);
            if (running) seenRunning = true;
            else if (seenRunning || waited >= StartGrace) return;

            await _delay(PollInterval, ct);
            waited += PollInterval;
        }
    }
}
