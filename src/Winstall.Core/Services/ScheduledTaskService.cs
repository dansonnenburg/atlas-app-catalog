using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Registers / queries / removes a Windows Scheduled Task that runs an exe with a headless
/// flag on a cadence. Product-neutral: the caller supplies the task name and run-arg (e.g. Atlas
/// passes "Atlas Update Check" + "--check-updates"), so multiple products can schedule without
/// colliding. Uses schtasks.exe with NO /RU: the task runs as the creating user, "run only when the
/// user is logged on", so no password is stored. Command-building is a pure static (unit-tested);
/// the Process calls are thin and Windows-only.</summary>
public sealed class ScheduledTaskService
{
    private static readonly IReadOnlyDictionary<DayOfWeek, string> DayCodes = new Dictionary<DayOfWeek, string>
    {
        [DayOfWeek.Monday] = "MON",
        [DayOfWeek.Tuesday] = "TUE",
        [DayOfWeek.Wednesday] = "WED",
        [DayOfWeek.Thursday] = "THU",
        [DayOfWeek.Friday] = "FRI",
        [DayOfWeek.Saturday] = "SAT",
        [DayOfWeek.Sunday] = "SUN",
    };

    /// <summary>The /TR action: the exe quoted (handles spaces in Program Files) plus the caller's
    /// headless flag (e.g. "--check-updates").</summary>
    public static string BuildRunCommand(string exePath, string arg) => $"\"{exePath}\" {arg}";

    /// <summary>Pure: the schtasks argument list to create/update the task for a schedule.
    /// Testable without touching the scheduler.</summary>
    public static IReadOnlyList<string> BuildCreateArgs(string taskName, string runCommand, CollectSchedule schedule)
    {
        var args = new List<string>
        {
            "/Create", "/TN", taskName, "/TR", runCommand, "/F", "/RL", "LIMITED",
        };

        var time = schedule.TimeOfDay.ToString("HH\\:mm");
        switch (schedule.Mode)
        {
            case ScheduleMode.Daily:
                args.AddRange(new[] { "/SC", "DAILY", "/ST", time });
                break;

            case ScheduleMode.Weekly:
                var days = schedule.Days.Count > 0
                    ? string.Join(",", schedule.Days.Select(d => DayCodes[d]))
                    : "MON";
                args.AddRange(new[] { "/SC", "WEEKLY", "/D", days, "/ST", time });
                break;

            case ScheduleMode.HourlyInterval:
                args.AddRange(new[] { "/SC", "HOURLY", "/MO", Math.Max(1, schedule.IntervalHours).ToString(), "/ST", time });
                break;
        }

        return args;
    }

    /// <summary>Pure: the Task Scheduler 1.2 XML for a schedule. Testable without touching the
    /// scheduler, which matters because the only other way to find out whether a task definition is
    /// valid is to try to register it.
    ///
    /// Shapes the three cadences as one CalendarTrigger: daily and hourly both use ScheduleByDay
    /// (hourly adds a Repetition inside a one-day window), weekly uses ScheduleByWeek. LogonType is
    /// S4U for "whether or not logged on", which is what lets the task run with nobody signed in
    /// while still storing no password; InteractiveToken otherwise.</summary>
    public static string BuildTaskXml(
        string exePath, string runArg, CollectSchedule schedule, ScheduleOptions options,
        string userId, string? description = null)
    {
        var start = StartBoundary(schedule);
        var trigger = schedule.Mode switch
        {
            ScheduleMode.Weekly =>
                $"""
                      <CalendarTrigger>
                        <StartBoundary>{start}</StartBoundary>
                        <Enabled>true</Enabled>
                        <ScheduleByWeek>
                          <DaysOfWeek>{WeekDays(schedule)}</DaysOfWeek>
                          <WeeksInterval>1</WeeksInterval>
                        </ScheduleByWeek>
                      </CalendarTrigger>
                """,

            // Every N hours: a daily trigger that repeats across the day. Capped at 24h, where it is
            // simply a daily run.
            ScheduleMode.HourlyInterval =>
                $"""
                      <CalendarTrigger>
                        <StartBoundary>{start}</StartBoundary>
                        <Enabled>true</Enabled>
                        <Repetition>
                          <Interval>PT{Math.Clamp(schedule.IntervalHours, 1, 24)}H</Interval>
                          <Duration>P1D</Duration>
                          <StopAtDurationEnd>false</StopAtDurationEnd>
                        </Repetition>
                        <ScheduleByDay>
                          <DaysInterval>1</DaysInterval>
                        </ScheduleByDay>
                      </CalendarTrigger>
                """,

            _ =>
                $"""
                      <CalendarTrigger>
                        <StartBoundary>{start}</StartBoundary>
                        <Enabled>true</Enabled>
                        <ScheduleByDay>
                          <DaysInterval>1</DaysInterval>
                        </ScheduleByDay>
                      </CalendarTrigger>
                """,
        };

        var limit = options.ExecutionTimeLimit is { } span
            ? $"<ExecutionTimeLimit>PT{(int)Math.Max(1, span.TotalMinutes)}M</ExecutionTimeLimit>"
            : "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>";

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>{Escape(description ?? "")}</Description>
              </RegistrationInfo>
              <Triggers>
            {trigger}
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{Escape(userId)}</UserId>
                  <LogonType>{(options.RunWhetherLoggedOn ? "S4U" : "InteractiveToken")}</LogonType>
                  <RunLevel>{(options.Elevated ? "HighestAvailable" : "LeastPrivilege")}</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>{(options.StartWhenAvailable ? "true" : "false")}</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                {limit}
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{Escape(exePath)}</Command>
                  <Arguments>{Escape(runArg)}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    /// <summary>The trigger's start time: today at the scheduled time, in local time with no zone
    /// suffix, which Task Scheduler reads as local.</summary>
    private static string StartBoundary(CollectSchedule schedule) =>
        DateTime.Today.Add(schedule.TimeOfDay.ToTimeSpan()).ToString("yyyy-MM-ddTHH:mm:ss");

    private static string WeekDays(CollectSchedule schedule)
    {
        var days = schedule.Days.Count > 0 ? schedule.Days : new[] { DayOfWeek.Monday };
        return string.Concat(days.Distinct().OrderBy(d => d).Select(d => $"<{d}/>"));
    }

    /// <summary>XML-escapes a value. Paths and task names are user-supplied, and an exe under a
    /// folder with an ampersand in its name would otherwise produce XML that will not parse.</summary>
    private static string Escape(string value) => System.Security.SecurityElement.Escape(value) ?? "";

    private static string DescribeOptions(ScheduleOptions options)
    {
        var parts = new List<string>();
        if (options.RunWhetherLoggedOn) parts.Add("whether or not you're logged on");
        if (options.StartWhenAvailable) parts.Add("catching up a missed start");
        if (options.Elevated) parts.Add("elevated");
        return parts.Count == 0 ? "" : ", " + string.Join(", ", parts);
    }

    /// <summary>Human-readable description of a cadence, for the UI status line.</summary>
    public static string Describe(CollectSchedule s) => s.Mode switch
    {
        ScheduleMode.Daily => $"Daily at {s.TimeOfDay:HH\\:mm}",
        ScheduleMode.Weekly => $"Weekly on {string.Join(", ", s.Days.Select(d => DayCodes.GetValueOrDefault(d, d.ToString())))} at {s.TimeOfDay:HH\\:mm}",
        ScheduleMode.HourlyInterval => $"Every {Math.Max(1, s.IntervalHours)}h starting {s.TimeOfDay:HH\\:mm}",
        _ => "unknown",
    };

    /// <summary>Registers (or replaces) the task.
    ///
    /// Two registration paths. When <paramref name="options"/> asks for anything the schtasks flags
    /// cannot express - running while logged off, catching up a missed start, an execution time
    /// limit - the task is written as task XML and registered with <c>/XML</c>. Otherwise the plain
    /// flag form is used. If XML registration fails for any reason, this falls back to the flag form
    /// and says so, because a task with the wrong options still beats no task at all.</summary>
    public async Task<ActionResult> RegisterAsync(
        string exePath, CollectSchedule schedule, string taskName, string runArg,
        ScheduleOptions? options = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return ActionResult.Fail("Scheduled tasks require Windows.");

        options ??= ScheduleOptions.Default;

        if (options.NeedsXml)
        {
            var viaXml = await RegisterFromXmlAsync(exePath, schedule, taskName, runArg, options, ct);
            if (viaXml.Success) return viaXml;

            var fallback = await RegisterFromFlagsAsync(exePath, schedule, taskName, runArg, ct);
            return fallback.Success
                ? ActionResult.Ok(
                    $"Scheduled: {Describe(schedule)} - but without the advanced options " +
                    $"({viaXml.Message}). Logged-on only, no catch-up run.", fallback.Details)
                : fallback;
        }

        return await RegisterFromFlagsAsync(exePath, schedule, taskName, runArg, ct);
    }

    private async Task<ActionResult> RegisterFromFlagsAsync(
        string exePath, CollectSchedule schedule, string taskName, string runArg, CancellationToken ct)
    {
        var args = BuildCreateArgs(taskName, BuildRunCommand(exePath, runArg), schedule);
        var (code, output) = await RunSchtasksAsync(args, ct);
        return code == 0
            ? ActionResult.Ok($"Scheduled: {Describe(schedule)}.", output)
            : ActionResult.Fail($"schtasks /Create failed (exit {code}).", output);
    }

    private async Task<ActionResult> RegisterFromXmlAsync(
        string exePath, CollectSchedule schedule, string taskName, string runArg,
        ScheduleOptions options, CancellationToken ct)
    {
        var path = Path.Combine(Path.GetTempPath(), $"schtask-{Guid.NewGuid():N}.xml");
        try
        {
            var xml = BuildTaskXml(exePath, runArg, schedule, options, CurrentUser(), taskName);
            // schtasks is documented to want UTF-16 for /XML, and refuses some UTF-8 files.
            await File.WriteAllTextAsync(path, xml, System.Text.Encoding.Unicode, ct);

            var (code, output) = await RunSchtasksAsync(
                new[] { "/Create", "/TN", taskName, "/XML", path, "/F" }, ct);

            return code == 0
                ? ActionResult.Ok($"Scheduled: {Describe(schedule)}{DescribeOptions(options)}.", output)
                : ActionResult.Fail($"schtasks /Create /XML failed (exit {code})", output);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return ActionResult.Fail($"could not write the task XML: {ex.Message}");
        }
        finally
        {
            try { File.Delete(path); } catch { /* a leftover temp file is not worth reporting */ }
        }
    }

    /// <summary>The principal a task runs as: this user, as DOMAIN-or-machine + name.</summary>
    public static string CurrentUser() =>
        string.IsNullOrWhiteSpace(Environment.UserDomainName)
            ? Environment.UserName
            : $"{Environment.UserDomainName}\\{Environment.UserName}";

    public async Task<ActionResult> DeleteAsync(string taskName, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return ActionResult.Fail("Scheduled tasks require Windows.");
        var (code, output) = await RunSchtasksAsync(new[] { "/Delete", "/TN", taskName, "/F" }, ct);
        return code == 0
            ? ActionResult.Ok("Scheduled collection removed.", output)
            : ActionResult.Fail($"schtasks /Delete failed (exit {code}).", output);
    }

    /// <summary>Whether the task currently exists, plus its "Next Run Time" if reported.</summary>
    public async Task<ScheduledTaskStatus> QueryAsync(string taskName, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return new ScheduledTaskStatus(false, null);
        var (code, output) = await RunSchtasksAsync(
            new[] { "/Query", "/TN", taskName, "/FO", "LIST", "/V" }, ct);
        if (code != 0) return new ScheduledTaskStatus(false, null);

        string? nextRun = null;
        foreach (var line in output.Split('\n'))
        {
            var idx = line.IndexOf("Next Run Time:", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                nextRun = line[(idx + "Next Run Time:".Length)..].Trim();
                break;
            }
        }
        return new ScheduledTaskStatus(true, nextRun);
    }

    private static async Task<(int Code, string Output)> RunSchtasksAsync(
        IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, (stdout + stderr).Trim());
    }
}

public sealed record ScheduledTaskStatus(bool Exists, string? NextRunTime);
