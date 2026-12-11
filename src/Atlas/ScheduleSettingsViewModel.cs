using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Winstall.Models;
using Winstall.Services;

namespace Atlas;

/// <summary>The gear/Settings panel: registers (or removes) the Windows Scheduled Task that runs
/// `Atlas.exe --check-updates` on a cadence, plus the "auto-install" toggle. Mirrors the
/// console's AutomationViewModel, but targets the App Catalog's own task name/arg and persists its
/// choices to AppCatalogSettingsStore (so the headless run can read AutoInstall).</summary>
public partial class ScheduleSettingsViewModel : ObservableObject
{
    private readonly ScheduledTaskService _scheduler = new();
    private readonly AppCatalogSettingsStore _store = new();

    /// <summary>0 = Daily, 1 = Weekly, 2 = Every N hours.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeeklyMode))]
    [NotifyPropertyChangedFor(nameof(IsHourlyMode))]
    private int modeIndex;

    public bool IsWeeklyMode => ModeIndex == 1;
    public bool IsHourlyMode => ModeIndex == 2;

    [ObservableProperty] private string timeOfDay = "09:00";
    [ObservableProperty] private int intervalHours = 6;

    [ObservableProperty] private bool mon = true;
    [ObservableProperty] private bool tue;
    [ObservableProperty] private bool wed = true;
    [ObservableProperty] private bool thu;
    [ObservableProperty] private bool fri = true;
    [ObservableProperty] private bool sat;
    [ObservableProperty] private bool sun;

    /// <summary>Apply updates automatically on each scheduled check (default off = notify only).</summary>
    [ObservableProperty] private bool autoInstall;

    /// <summary>Register the frequent notify-only check as a second, separate task. The two want
    /// opposite cadences - told promptly, installed in one quiet window - and one task can only ever
    /// be a compromise between them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InstallTaskLabel))]
    private bool splitCheckTask;

    [ObservableProperty] private int checkIntervalHours = 4;

    /// <summary>Run whether or not the user is logged on (an S4U task - still no stored password).</summary>
    [ObservableProperty] private bool runWhetherLoggedOn;

    /// <summary>Catch up a run missed because the machine was off or asleep.</summary>
    [ObservableProperty] private bool startWhenAvailable = true;

    /// <summary>What the cadence above applies to, which changes once the check is split out.</summary>
    public string InstallTaskLabel => SplitCheckTask
        ? "Install window (the check runs separately, below)"
        : "Check and install";

    [ObservableProperty] private bool busy;
    [ObservableProperty] private bool scheduleExists;
    [ObservableProperty] private string scheduleStatus = "Checking for an existing schedule...";
    [ObservableProperty] private string lastCheckedLabel = "";

    public string[] ModeOptions { get; } = { "Daily", "Weekly", "Every N hours" };

    public ScheduleSettingsViewModel()
    {
        LoadSettings();
        _ = RefreshStatusAsync();
    }

    private void LoadSettings()
    {
        var s = _store.Load();
        ModeIndex = s.Mode switch { ScheduleMode.Weekly => 1, ScheduleMode.HourlyInterval => 2, _ => 0 };
        TimeOfDay = s.TimeOfDay;
        IntervalHours = s.IntervalHours;
        Mon = s.Days.Contains(DayOfWeek.Monday);
        Tue = s.Days.Contains(DayOfWeek.Tuesday);
        Wed = s.Days.Contains(DayOfWeek.Wednesday);
        Thu = s.Days.Contains(DayOfWeek.Thursday);
        Fri = s.Days.Contains(DayOfWeek.Friday);
        Sat = s.Days.Contains(DayOfWeek.Saturday);
        Sun = s.Days.Contains(DayOfWeek.Sunday);
        AutoInstall = s.AutoInstall;
        SplitCheckTask = s.SplitCheckTask;
        CheckIntervalHours = s.CheckIntervalHours;
        RunWhetherLoggedOn = s.RunWhetherLoggedOn;
        StartWhenAvailable = s.StartWhenAvailable;
        LastCheckedLabel = s.LastCheckUtc is { } t
            ? $"Last check: {t.ToLocalTime():yyyy-MM-dd HH:mm} ({s.LastUpdateCount} found)"
            : "Last check: never";
    }

    [RelayCommand]
    private Task RefreshStatus() => RefreshStatusAsync();

    private async Task RefreshStatusAsync()
    {
        try
        {
            var status = await _scheduler.QueryAsync(AtlasConstants.UpdateTaskName);
            var install = await _scheduler.QueryAsync(AtlasConstants.InstallTaskName);
            var userInstall = await _scheduler.QueryAsync(AtlasConstants.UserInstallTaskName);
            ScheduleExists = status.Exists || install.Exists || userInstall.Exists;

            if (!ScheduleExists)
            {
                ScheduleStatus = "No scheduled checks set up yet.";
                return;
            }

            var parts = new List<string>();
            if (status.Exists)
                parts.Add("check" + (string.IsNullOrWhiteSpace(status.NextRunTime) ? "" : $" next {status.NextRunTime}"));
            if (install.Exists)
                parts.Add("all-users install" + (string.IsNullOrWhiteSpace(install.NextRunTime) ? "" : $" next {install.NextRunTime}"));
            if (userInstall.Exists)
                parts.Add("your apps" + (string.IsNullOrWhiteSpace(userInstall.NextRunTime) ? "" : $" next {userInstall.NextRunTime}"));
            ScheduleStatus = "Scheduled checks are ON - " + string.Join("; ", parts) + ".";
        }
        catch (Exception ex)
        {
            ScheduleStatus = $"Could not query the schedule: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveSchedule()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                ScheduleStatus = "Could not resolve the App Catalog executable path to schedule.";
                return;
            }

            var settings = _store.Load();
            settings.Mode = ModeIndex switch { 1 => ScheduleMode.Weekly, 2 => ScheduleMode.HourlyInterval, _ => ScheduleMode.Daily };
            settings.TimeOfDay = TimeOfDay;
            settings.Days = SelectedDays();
            settings.IntervalHours = Math.Max(1, IntervalHours);
            settings.AutoInstall = AutoInstall;
            settings.SplitCheckTask = SplitCheckTask;
            settings.CheckIntervalHours = Math.Clamp(CheckIntervalHours, 1, 24);
            settings.RunWhetherLoggedOn = RunWhetherLoggedOn;
            settings.StartWhenAvailable = StartWhenAvailable;

            // The whole layout comes from one pure plan (ScheduleTaskPlan), so what gets registered
            // and what gets removed can never disagree. Registering the elevated install task costs
            // one UAC prompt here - and never again: it then runs elevated, unattended.
            var (register, remove) = ScheduleTaskPlan.For(settings);
            var (anyOk, problems) = await ApplyAsync(exe, register, remove);

            settings.ScheduleEnabled = anyOk;
            settings.InstallTasksV2 = true;
            _store.Save(settings);

            await RefreshStatusAsync();
            if (problems.Count > 0) ScheduleStatus = string.Join(" ", problems);
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveSchedule()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var (_, problems) = await ApplyAsync("", Array.Empty<PlannedTask>(), ScheduleTaskPlan.AllTaskNames);
            if (problems.Count > 0) ScheduleStatus = string.Join(" ", problems);
            var settings = _store.Load();
            settings.ScheduleEnabled = false;
            _store.Save(settings);
            await RefreshStatusAsync();
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Make the registered tasks match the plan, with at most ONE UAC prompt.
    ///
    /// Plain deletes are tried first, since a task this user registered needs no rights to remove.
    /// Whatever still needs admin - an elevated or signed-out task to create, or a delete Windows
    /// refused - then goes through a single <see cref="TaskBatch"/> run.</summary>
    private async Task<(bool AnyOk, List<string> Problems)> ApplyAsync(
        string exe, IReadOnlyList<PlannedTask> register, IReadOnlyList<string> remove)
    {
        var problems = new List<string>();
        var stubbornDeletes = new List<string>();
        foreach (var name in remove)
        {
            if (!(await _scheduler.QueryAsync(name)).Exists) continue;
            if (!(await _scheduler.DeleteAsync(name)).Success) stubbornDeletes.Add(name);
        }

        if (!TaskBatch.NeedsElevation(register, stubbornDeletes.Count > 0))
        {
            var ok = false;
            foreach (var task in register)
            {
                var r = await _scheduler.RegisterAsync(exe, task.Schedule, task.Name, task.Arguments, task.Options);
                if (r.Success) ok = true;
                else problems.Add($"{task.Name}: {r.Message}");
            }
            return (ok, problems);
        }

        var user = ScheduledTaskService.CurrentUser();
        var requests = stubbornDeletes.Select(n => (n, (string?)null))
            .Concat(register.Select(t => (t.Name, (string?)ScheduledTaskService.BuildTaskXml(
                exe, t.Arguments, t.Schedule, t.Options, user, t.Name))))
            .ToList();

        var results = await TaskBatch.RunElevatedAsync(requests, new ElevatedRunner());
        if (results is null)
        {
            problems.Add("Administrator approval was declined, so the schedule was not changed. " +
                         "Automatic updates for apps installed for all users (and Chocolatey) need it once.");
            return (false, problems);
        }

        foreach (var r in results.Where(r => r.Code != 0 && !r.Output.Contains("cannot find", StringComparison.OrdinalIgnoreCase)))
            problems.Add($"{r.Name}: failed (exit {r.Code}) {r.Output}".Trim());
        return (results.Any(r => r.Code == 0 && register.Any(t => t.Name == r.Name)), problems);
    }

    private List<DayOfWeek> SelectedDays()
    {
        var days = new List<DayOfWeek>();
        if (Mon) days.Add(DayOfWeek.Monday);
        if (Tue) days.Add(DayOfWeek.Tuesday);
        if (Wed) days.Add(DayOfWeek.Wednesday);
        if (Thu) days.Add(DayOfWeek.Thursday);
        if (Fri) days.Add(DayOfWeek.Friday);
        if (Sat) days.Add(DayOfWeek.Saturday);
        if (Sun) days.Add(DayOfWeek.Sunday);
        if (days.Count == 0) days.Add(DayOfWeek.Monday);
        return days;
    }
}
