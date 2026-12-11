using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Atlas;
using Winstall.Models;
using Winstall.Services;
using Xunit;

namespace Atlas.Tests;

/// <summary>Which half of the catalog each unattended pass owns.
///
/// winget draws a hard line through the catalog: all-users apps need administrator rights, and
/// per-user apps are REFUSED from an administrator process (0x8A15007D - how installing Claude Code
/// from Atlas failed). So the elevated task takes one half and the normal-rights task the other, and
/// a mistake in this routing means one of them fails every night.</summary>
public class UpdateScopeRouterTests
{
    private static readonly ISet<string> MachineOnly =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Blender", "OBS Studio" };

    [Fact]
    public void Chocolatey_is_always_the_elevated_pass() =>
        Assert.Equal(UpdateScope.Machine, UpdateScopeRouter.ScopeOf("chocolatey", "anything", new HashSet<string>()));

    [Theory]
    [InlineData("Blender")]
    [InlineData("obs studio")]
    [InlineData("  Blender  ")]
    public void A_winget_app_registered_only_for_all_users_is_the_elevated_pass(string name) =>
        Assert.Equal(UpdateScope.Machine, UpdateScopeRouter.ScopeOf("winget", name, MachineOnly));

    /// <summary>Claude Code is the case that started this: a portable, per-user package.</summary>
    [Fact]
    public void A_per_user_winget_app_is_the_normal_rights_pass() =>
        Assert.Equal(UpdateScope.User, UpdateScopeRouter.ScopeOf("winget", "Claude Code", MachineOnly));

    /// <summary>A Store app is per-user by construction, even if a same-named app sits in HKLM.</summary>
    [Fact]
    public void A_store_app_is_always_the_normal_rights_pass() =>
        Assert.Equal(UpdateScope.User, UpdateScopeRouter.ScopeOf("msstore", "Blender", MachineOnly));

    /// <summary>Unknown guesses user: a wrong user guess fails once with a clear "needs admin"; a wrong
    /// machine guess would hit 0x8A15007D every night.</summary>
    [Theory]
    [InlineData("winget", null)]
    [InlineData("winget", "")]
    [InlineData("homebrew", "Blender")]
    public void Anything_unknown_goes_to_the_normal_rights_pass(string source, string? name) =>
        Assert.Equal(UpdateScope.User, UpdateScopeRouter.ScopeOf(source, name, MachineOnly));

    [Fact]
    public void An_upgrade_is_routed_by_the_name_winget_reported() =>
        Assert.Equal(UpdateScope.Machine,
            UpdateScopeRouter.ScopeOf(new PackageUpgrade("BlenderFoundation.Blender", "Blender", "4.0", "4.1", "winget"), MachineOnly));

    [Fact]
    public void With_no_scope_asked_for_a_run_takes_what_its_token_can_do()
    {
        Assert.Equal(UpdateScope.Machine, UpdateScopeRouter.ForToken(isElevated: true));
        Assert.Equal(UpdateScope.User, UpdateScopeRouter.ForToken(isElevated: false));
    }

    [Theory]
    [InlineData(new[] { "--update-all", "--scope", "machine" }, UpdateScope.Machine)]
    [InlineData(new[] { "--update-all", "--SCOPE", "User" }, UpdateScope.User)]
    public void The_scope_flag_is_parsed(string[] args, UpdateScope expected) =>
        Assert.Equal(expected, UpdateScopeRouter.Parse(args));

    [Theory]
    [InlineData("--update-all")]
    [InlineData("--update-all", "--scope")]
    [InlineData("--scope", "everything")]
    public void A_missing_or_unknown_scope_falls_back_to_the_token(params string[] args) =>
        Assert.Null(UpdateScopeRouter.Parse(args));

    [Fact]
    public void Update_all_splits_targets_into_the_two_halves()
    {
        var (user, machine) = AppCatalogViewModel.SplitByScope(
            new[] { ("a", false), ("b", true), ("c", false) }, t => t.Item2);

        Assert.Equal(new[] { "a", "c" }, user.Select(t => t.Item1));
        Assert.Equal(new[] { "b" }, machine.Select(t => t.Item1));
    }
}

/// <summary>Atlas and ansible never talk to each other, so the machine itself is the meeting point.</summary>
public class InstallerBusyDetectorTests
{
    private const int Me = 1;

    [Fact]
    public void Nothing_running_is_clear() =>
        Assert.Null(InstallerBusyDetector.Decide(false, new[] { ("explorer", 1), ("winget", Me) }, Me));

    [Fact]
    public void An_MSI_transaction_in_progress_is_busy() =>
        Assert.Contains("Windows Installer", InstallerBusyDetector.Decide(true, Array.Empty<(string, int)>(), Me));

    /// <summary>ansible arrives over WinRM and S4U tasks run in session 0: a manager there is theirs.</summary>
    [Theory]
    [InlineData("choco")]
    [InlineData("WINGET")]
    public void A_package_manager_in_another_session_is_busy(string name) =>
        Assert.Contains(name, InstallerBusyDetector.Decide(false, new[] { (name, 0) }, Me), StringComparison.OrdinalIgnoreCase);

    /// <summary>Atlas's own children share its session; waiting on them would deadlock the queue.</summary>
    [Fact]
    public void A_package_manager_in_my_own_session_is_not_a_blocker() =>
        Assert.Null(InstallerBusyDetector.Decide(false, new[] { ("choco", Me), ("winget", Me) }, Me));

    [Fact]
    public void Unrelated_processes_in_other_sessions_are_ignored() =>
        Assert.Null(InstallerBusyDetector.Decide(false, new[] { ("svchost", 0), ("msiexec", 0) }, Me));
}

public class InstallerWaitTests
{
    /// <summary>A fake clock that advances only when the wait sleeps, so ten minutes take microseconds.</summary>
    private sealed class FakeTime
    {
        public DateTime Now = new(2026, 12, 11, 9, 0, 0, DateTimeKind.Utc);
        public int Sleeps;
        public Task Delay(TimeSpan t, CancellationToken _) { Now += t; Sleeps++; return Task.CompletedTask; }
    }

    [Fact]
    public async Task A_clear_machine_is_not_waited_on()
    {
        var time = new FakeTime();
        var wait = new InstallerWait(() => null, time.Delay, () => time.Now);

        Assert.Null(await wait.UntilClearAsync(_ => { }));
        Assert.Equal(0, time.Sleeps);
    }

    [Fact]
    public async Task It_waits_until_the_other_installer_finishes()
    {
        var time = new FakeTime();
        var busyFor = 3;
        var log = new List<string>();
        var wait = new InstallerWait(() => busyFor-- > 0 ? "choco is running" : null, time.Delay, () => time.Now);

        Assert.Null(await wait.UntilClearAsync(log.Add));
        Assert.Equal(3, time.Sleeps);
        Assert.Contains(log, l => l.Contains("Waiting: choco is running"));
        Assert.Contains(log, l => l.Contains("finished"));
    }

    /// <summary>Bounded: a stuck installer must not stall every update forever.</summary>
    [Fact]
    public async Task It_gives_up_after_the_limit_and_names_the_blocker()
    {
        var time = new FakeTime();
        var log = new List<string>();
        var wait = new InstallerWait(() => "Windows Installer is busy", time.Delay, () => time.Now)
        {
            MaxWait = TimeSpan.FromMinutes(10),
            PollInterval = TimeSpan.FromSeconds(15),
        };

        Assert.Equal("Windows Installer is busy", await wait.UntilClearAsync(log.Add));
        Assert.Equal(40, time.Sleeps);
        Assert.Contains(log, l => l.Contains("trying anyway"));
    }

    [Fact]
    public async Task An_operation_that_reports_busy_is_retried_until_it_lands()
    {
        var time = new FakeTime();
        var results = new Queue<bool>(new[] { true, true, false });   // busy, busy, done
        var calls = 0;
        var wait = new InstallerWait(() => null, time.Delay, () => time.Now);

        var busy = await wait.RunAsync(() => { calls++; return Task.FromResult(results.Dequeue()); }, b => b, _ => { });

        Assert.False(busy);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Retries_are_bounded()
    {
        var time = new FakeTime();
        var calls = 0;
        var wait = new InstallerWait(() => null, time.Delay, () => time.Now) { MaxBusyRetries = 2 };

        await wait.RunAsync(() => { calls++; return Task.FromResult(true); }, b => b, _ => { });

        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task A_success_is_not_retried()
    {
        var calls = 0;
        var wait = new InstallerWait(() => null, (_, _) => Task.CompletedTask);

        await wait.RunAsync(() => { calls++; return Task.FromResult(false); }, b => b, _ => { });

        Assert.Equal(1, calls);
    }
}

public class WingetResultCodeTests
{
    /// <summary>The Claude Code failure. The message must point AWAY from admin, not toward it.</summary>
    [Fact]
    public void The_admin_context_code_says_to_use_normal_rights()
    {
        var text = WingetExitCodes.Describe(unchecked((int)0x8A15007D));

        Assert.Contains("normal rights", text);
        Assert.DoesNotContain("0x", text);
    }

    [Theory]
    [InlineData(unchecked((int)0x8A150102))]
    [InlineData(1618)]
    public void Busy_codes_are_recognised_by_code_and_by_message(int code)
    {
        Assert.True(WingetExitCodes.IsInstallerBusy(code));
        Assert.True(WingetExitCodes.IsInstallerBusyMessage("Firefox: " + WingetExitCodes.Describe(code)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Firefox: The app is running. Close it and try again.")]
    public void Other_messages_are_not_busy(string? message) =>
        Assert.False(WingetExitCodes.IsInstallerBusyMessage(message));

    [Theory]
    [InlineData(unchecked((int)0x8A150101), "running")]
    [InlineData(unchecked((int)0x8A150103), "in use")]
    public void In_use_codes_say_to_close_the_app(int code, string expected) =>
        Assert.Contains(expected, WingetExitCodes.Describe(code));
}

public class InstallerTypeTests
{
    private const string ClaudeCodeShow = """
        Found Claude Code [Anthropic.ClaudeCode]
        Version: 2.1.332
        Publisher: Anthropic PBC
        Installer:
          Installer Type: portable
          Installer Url: https://downloads.claude.ai/claude-code-releases/2.1.332/win32-x64/claude.exe
        """;

    [Fact]
    public void The_installer_type_is_read_from_winget_show() =>
        Assert.Equal("portable", WingetInstallerType.Parse(ClaudeCodeShow));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Found Foo [Foo.Foo]\nVersion: 1.0")]
    public void No_installer_type_reads_as_unknown(string? output) =>
        Assert.Null(WingetInstallerType.Parse(output));

    [Theory]
    [InlineData("portable", true)]
    [InlineData("msix", true)]
    [InlineData("appx", true)]
    [InlineData("exe", false)]
    [InlineData("msi", false)]
    [InlineData(null, false)]
    public void Only_per_user_installer_types_count_as_user_only(string? type, bool expected) =>
        Assert.Equal(expected, WingetInstallerType.IsUserOnly(type));
}

/// <summary>When an interactive deploy may run elevated - the decision that broke Claude Code.</summary>
public class DeployElevationTests
{
    [Fact]
    public void A_portable_install_is_never_elevated() =>
        Assert.False(PackageOperationExecutor.ShouldElevate("winget", DeployOperation.Install, false, "portable"));

    [Theory]
    [InlineData("exe")]
    [InlineData(null)]
    public void Other_installs_keep_elevating(string? type) =>
        Assert.True(PackageOperationExecutor.ShouldElevate("winget", DeployOperation.Install, false, type));

    [Theory]
    [InlineData(DeployOperation.Upgrade)]
    [InlineData(DeployOperation.Uninstall)]
    public void Upgrades_elevate_only_for_apps_installed_for_all_users(DeployOperation op)
    {
        Assert.True(PackageOperationExecutor.ShouldElevate("winget", op, isMachineScope: true, null));
        Assert.False(PackageOperationExecutor.ShouldElevate("winget", op, isMachineScope: false, null));
    }

    [Fact]
    public void Store_apps_are_never_elevated() =>
        Assert.False(PackageOperationExecutor.ShouldElevate("msstore", DeployOperation.Install, true, "exe"));

    [Fact]
    public void Chocolatey_goes_through_one_prompt_only_from_a_normal_rights_window()
    {
        Assert.True(PackageOperationExecutor.NeedsElevatedRunOp("chocolatey", isElevated: false));
        Assert.False(PackageOperationExecutor.NeedsElevatedRunOp("chocolatey", isElevated: true));
        Assert.False(PackageOperationExecutor.NeedsElevatedRunOp("winget", isElevated: false));
    }

    [Fact]
    public void The_spec_carries_the_elevation_decision_and_defaults_to_the_old_behaviour()
    {
        Assert.True(new DeploymentSpec().Elevate);

        var spec = new DeploymentSpec { Elevate = false };
        Assert.False(DeploymentSpec.FromJson(spec.ToJson()).Elevate);
    }
}

public class HeadlessPackageOpTests
{
    [Fact]
    public void The_window_and_the_entry_point_agree_on_the_arguments()
    {
        var args = HeadlessPackageOp.BuildArgs(DeployOperation.Upgrade, "chocolatey", "git", "Git");

        Assert.Equal((DeployOperation.Upgrade, "chocolatey", "git", "Git"), HeadlessPackageOp.Parse(args));
    }

    [Fact]
    public void The_name_defaults_to_the_id() =>
        Assert.Equal("git", HeadlessPackageOp.Parse(new[] { "--run-op", "install", "chocolatey", "git" })!.Value.Name);

    [Theory]
    [InlineData("--run-op", "reinstall", "chocolatey", "git")]
    [InlineData("--run-op", "install", "chocolatey")]
    [InlineData("--update-all")]
    public void Malformed_requests_are_refused(params string[] args) =>
        Assert.Null(HeadlessPackageOp.Parse(args));
}

public class HeadlessInstallDecisionTests
{
    [Fact]
    public void Update_all_always_installs() =>
        Assert.True(HeadlessUpdateCheck.WillInstall(true, new AppCatalogSettings { AutoInstall = false, InstallTasksV2 = true }));

    /// <summary>An older Atlas's single task did check-and-install; it must keep working until the
    /// schedule is saved again.</summary>
    [Fact]
    public void A_pre_1_8_check_task_still_installs_when_auto_install_is_on() =>
        Assert.True(HeadlessUpdateCheck.WillInstall(false, new AppCatalogSettings { AutoInstall = true, InstallTasksV2 = false }));

    /// <summary>In the two-task layout a check only checks, or it would race the install tasks.</summary>
    [Fact]
    public void A_1_8_check_task_never_installs() =>
        Assert.False(HeadlessUpdateCheck.WillInstall(false, new AppCatalogSettings { AutoInstall = true, InstallTasksV2 = true }));
}

public class ScheduleTaskPlanTests
{
    [Fact]
    public void Notify_only_is_one_normal_rights_check_task()
    {
        var (register, remove) = ScheduleTaskPlan.For(new AppCatalogSettings { AutoInstall = false });

        var only = Assert.Single(register);
        Assert.Equal(AtlasConstants.UpdateTaskName, only.Name);
        Assert.Equal(AtlasConstants.CheckUpdatesArg, only.Arguments);
        Assert.False(only.Elevated);
        Assert.Contains(AtlasConstants.InstallTaskName, remove);
        Assert.Contains(AtlasConstants.UserInstallTaskName, remove);
    }

    [Fact]
    public void Auto_install_is_an_elevated_pass_and_a_normal_rights_pass()
    {
        var (register, remove) = ScheduleTaskPlan.For(new AppCatalogSettings { AutoInstall = true, TimeOfDay = "09:00" });

        var machine = register.Single(t => t.Name == AtlasConstants.InstallTaskName);
        var user = register.Single(t => t.Name == AtlasConstants.UserInstallTaskName);

        Assert.True(machine.Elevated);
        Assert.Contains("--scope machine", machine.Arguments);
        Assert.False(user.Elevated);
        Assert.Contains("--scope user", user.Arguments);
        Assert.Equal(new TimeOnly(9, 15), user.Schedule.TimeOfDay);
        Assert.Contains(AtlasConstants.UpdateTaskName, remove);
    }

    [Fact]
    public void A_split_check_adds_the_frequent_check_task()
    {
        var (register, _) = ScheduleTaskPlan.For(new AppCatalogSettings { AutoInstall = true, SplitCheckTask = true });

        Assert.Equal(3, register.Count);
        var check = register.Single(t => t.Name == AtlasConstants.UpdateTaskName);
        Assert.Equal(ScheduleMode.HourlyInterval, check.Schedule.Mode);
        Assert.False(check.Elevated);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Every_task_is_either_registered_or_removed_never_both(bool autoInstall, bool split)
    {
        var (register, remove) = ScheduleTaskPlan.For(new AppCatalogSettings { AutoInstall = autoInstall, SplitCheckTask = split });
        var registered = register.Select(t => t.Name).ToList();

        Assert.Empty(registered.Intersect(remove));
        Assert.Equal(ScheduleTaskPlan.AllTaskNames.OrderBy(n => n), registered.Concat(remove).OrderBy(n => n));
    }

    [Fact]
    public void The_per_user_offset_wraps_past_midnight() =>
        Assert.Equal(new TimeOnly(0, 5), new AppCatalogSettings { TimeOfDay = "23:50" }.ToUserInstallSchedule().TimeOfDay);

    [Fact]
    public void Each_pass_gets_the_rights_it_needs()
    {
        var s = new AppCatalogSettings { AutoInstall = false };
        Assert.True(s.ToMachineInstallOptions().Elevated);
        Assert.False(new AppCatalogSettings { AutoInstall = true }.ToUserInstallOptions().Elevated);
    }

    [Fact]
    public void The_per_user_pass_never_runs_signed_out_because_S4U_keeps_the_admin_token()
    {
        var s = new AppCatalogSettings { AutoInstall = true, RunWhetherLoggedOn = true, StartWhenAvailable = true };
        var user = s.ToUserInstallOptions();
        Assert.False(user.RunWhetherLoggedOn);
        Assert.True(user.StartWhenAvailable);
        Assert.True(s.ToMachineInstallOptions().RunWhetherLoggedOn);   // the machine pass may still run signed out
        Assert.Contains("<LogonType>InteractiveToken</LogonType>",
            ScheduledTaskService.BuildTaskXml(@"C:\A\Atlas.exe", ScheduleTaskPlan.UserInstallArgs,
                s.ToUserInstallSchedule(), user, @"PC\someone", AtlasConstants.UserInstallTaskName));
    }

    [Theory]
    [InlineData(UpdateScope.User, true, true)]
    [InlineData(UpdateScope.User, false, false)]
    [InlineData(UpdateScope.Machine, true, false)]
    [InlineData(UpdateScope.Machine, false, false)]
    public void A_per_user_pass_running_as_admin_is_skipped(UpdateScope scope, bool elevated, bool blocked) =>
        Assert.Equal(blocked, HeadlessUpdateCheck.UserPassBlocked(scope, elevated));
}

public class ScheduledTaskHelperTests
{
    [Fact]
    public void Arguments_are_quoted_for_the_elevated_launch() =>
        Assert.Equal(@"/Create /TN ""Atlas Update Install"" /XML ""C:\temp dir\t.xml"" /F",
            ScheduledTaskService.JoinArgs(new[] { "/Create", "/TN", "Atlas Update Install", "/XML", @"C:\temp dir\t.xml", "/F" }));

    [Fact]
    public void An_empty_argument_survives_quoting() =>
        Assert.Equal(@"a """" b", ScheduledTaskService.JoinArgs(new[] { "a", "", "b" }));

    [Fact]
    public void The_status_field_is_read_from_list_output() =>
        Assert.Equal("Running", ScheduledTaskService.ParseStatus("Folder: \\\r\nTaskName: \\Atlas Update Install\r\nStatus:        Running\r\n"));

    [Fact]
    public void Only_an_elevated_task_with_the_right_arguments_counts()
    {
        const string good = "<Principal><RunLevel>HighestAvailable</RunLevel></Principal><Arguments>--update-all --scope machine</Arguments>";
        const string limited = "<Principal><RunLevel>LeastPrivilege</RunLevel></Principal><Arguments>--update-all --scope machine</Arguments>";
        const string legacy = "<Principal><RunLevel>HighestAvailable</RunLevel></Principal><Arguments>--check-updates</Arguments>";

        Assert.True(ScheduledTaskService.IsElevatedWithArgs(good, ScheduleTaskPlan.MachineInstallArgs));
        Assert.False(ScheduledTaskService.IsElevatedWithArgs(limited, ScheduleTaskPlan.MachineInstallArgs));
        Assert.False(ScheduledTaskService.IsElevatedWithArgs(legacy, ScheduleTaskPlan.MachineInstallArgs));
        Assert.False(ScheduledTaskService.IsElevatedWithArgs(null, ScheduleTaskPlan.MachineInstallArgs));
    }
}

/// <summary>The all-users half of Update all. No real schtasks and no real UAC: both are fakes.</summary>
public class MachineUpdatePassTests
{
    private const string ElevatedTaskXml =
        "<RunLevel>HighestAvailable</RunLevel><Arguments>--update-all --scope machine</Arguments>";

    private sealed class FakeTasks : IScheduledTaskControl
    {
        public string? Xml;
        public bool RunSucceeds = true;
        public Queue<bool> Running = new();
        public int RunCalls;

        public Task<string?> QueryXmlAsync(string taskName, CancellationToken ct = default) => Task.FromResult(Xml);
        public Task<bool> RunNowAsync(string taskName, CancellationToken ct = default) { RunCalls++; return Task.FromResult(RunSucceeds); }
        public Task<bool> IsRunningAsync(string taskName, CancellationToken ct = default) =>
            Task.FromResult(Running.Count > 0 && Running.Dequeue());
    }

    private sealed class FakeElevated : IElevatedRunner
    {
        public int? Result;
        public IReadOnlyList<string>? Args;
        public int Calls;
        public Task<int?> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default)
        {
            Calls++;
            Args = args;
            return Task.FromResult(Result);
        }
    }

    private static MachineUpdatePass Pass(FakeTasks tasks, FakeElevated elevated) =>
        new(tasks, elevated, (_, _) => Task.CompletedTask);

    /// <summary>The point of the elevated task: Update all needs no prompt once it exists.</summary>
    [Fact]
    public async Task With_the_elevated_task_it_runs_that_and_never_prompts()
    {
        var tasks = new FakeTasks { Xml = ElevatedTaskXml, Running = new Queue<bool>(new[] { true, true, false }) };
        var elevated = new FakeElevated();

        Assert.Equal(MachinePassOutcome.RanViaTask, await Pass(tasks, elevated).RunAsync(_ => { }));
        Assert.Equal(1, tasks.RunCalls);
        Assert.Equal(0, elevated.Calls);
        Assert.Empty(tasks.Running);   // it waited for the run to finish
    }

    [Fact]
    public async Task A_task_that_finishes_before_it_is_seen_running_is_not_waited_on_forever()
    {
        var tasks = new FakeTasks { Xml = ElevatedTaskXml };   // never reports Running

        Assert.Equal(MachinePassOutcome.RanViaTask, await Pass(tasks, new FakeElevated()).RunAsync(_ => { }));
    }

    [Theory]
    [InlineData(null, MachinePassOutcome.Declined)]
    [InlineData(0, MachinePassOutcome.RanViaPrompt)]
    [InlineData(1, MachinePassOutcome.Failed)]
    public async Task Without_the_task_it_asks_once(int? exit, MachinePassOutcome expected)
    {
        var elevated = new FakeElevated { Result = exit };

        Assert.Equal(expected, await Pass(new FakeTasks(), elevated).RunAsync(_ => { }));
        Assert.Equal(1, elevated.Calls);
        Assert.Equal(new[] { "--update-all", "--scope", "machine" }, elevated.Args);
    }

    /// <summary>A task from an older Atlas (or a limited one) would do the wrong job; prompt instead.</summary>
    [Fact]
    public async Task A_task_registered_the_old_way_is_not_used()
    {
        var tasks = new FakeTasks { Xml = "<RunLevel>HighestAvailable</RunLevel><Arguments>--check-updates</Arguments>" };
        var elevated = new FakeElevated { Result = 0 };

        Assert.Equal(MachinePassOutcome.RanViaPrompt, await Pass(tasks, elevated).RunAsync(_ => { }));
        Assert.Equal(0, tasks.RunCalls);
    }

    [Fact]
    public async Task If_starting_the_task_fails_it_falls_back_to_the_prompt()
    {
        var tasks = new FakeTasks { Xml = ElevatedTaskXml, RunSucceeds = false };
        var elevated = new FakeElevated { Result = 0 };

        Assert.Equal(MachinePassOutcome.RanViaPrompt, await Pass(tasks, elevated).RunAsync(_ => { }));
        Assert.Equal(1, elevated.Calls);
    }
}

/// <summary>Saving the schedule is one UAC prompt, and the elevated half can't be abused.</summary>
public class TaskBatchTests
{
    private const string AtlasExe = @"C:\Program Files\Atlas App Catalog\Atlas.exe";

    private static string Xml(string command) =>
        $"<Task><Actions><Exec><Command>{System.Security.SecurityElement.Escape(command)}</Command><Arguments>--update-all</Arguments></Exec></Actions></Task>";

    /// <summary>Measured: a normal-rights S4U registration is "Access is denied".</summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void Registering_needs_admin_for_elevated_or_signed_out_tasks(bool elevated, bool signedOut, bool expected) =>
        Assert.Equal(expected, ScheduledTaskService.NeedsElevationToRegister(
            new ScheduleOptions { Elevated = elevated, RunWhetherLoggedOn = signedOut }));

    [Fact]
    public void A_notify_only_signed_in_schedule_needs_no_prompt()
    {
        var (register, _) = ScheduleTaskPlan.For(new AppCatalogSettings { AutoInstall = false, RunWhetherLoggedOn = false });
        Assert.False(TaskBatch.NeedsElevation(register, anyElevatedTaskToRemove: false));
    }

    [Fact]
    public void Auto_install_needs_the_one_prompt()
    {
        var (register, _) = ScheduleTaskPlan.For(new AppCatalogSettings { AutoInstall = true });
        Assert.True(TaskBatch.NeedsElevation(register, anyElevatedTaskToRemove: false));
    }

    [Fact]
    public void A_delete_Windows_refused_needs_the_one_prompt() =>
        Assert.True(TaskBatch.NeedsElevation(Array.Empty<PlannedTask>(), anyElevatedTaskToRemove: true));

    [Fact]
    public void An_Atlas_task_that_runs_Atlas_is_accepted() =>
        Assert.Null(TaskBatch.Validate(new TaskBatchItem(AtlasConstants.InstallTaskName, "t.xml"), Xml(AtlasExe), AtlasExe));

    /// <summary>The manifest sits in a folder the user's own processes can write. Without these two
    /// checks the elevated half would register whatever a malicious process put there.</summary>
    [Fact]
    public void A_task_that_runs_anything_else_is_refused() =>
        Assert.NotNull(TaskBatch.Validate(new TaskBatchItem(AtlasConstants.InstallTaskName, "t.xml"),
            Xml(@"C:\Windows\System32\cmd.exe"), AtlasExe));

    [Fact]
    public void A_task_name_that_is_not_Atlas_s_is_refused()
    {
        Assert.NotNull(TaskBatch.Validate(new TaskBatchItem("Evil", "t.xml"), Xml(AtlasExe), AtlasExe));
        Assert.NotNull(TaskBatch.Validate(new TaskBatchItem("Evil", null), null, AtlasExe));
    }

    [Fact]
    public void Deleting_Atlas_s_own_task_is_accepted() =>
        Assert.Null(TaskBatch.Validate(new TaskBatchItem(AtlasConstants.UserInstallTaskName, null), null, AtlasExe));

    [Fact]
    public void An_unreadable_definition_is_refused() =>
        Assert.NotNull(TaskBatch.Validate(new TaskBatchItem(AtlasConstants.InstallTaskName, "gone.xml"), null, AtlasExe));

    /// <summary>The command is read from the same XML Atlas writes, ampersands and all.</summary>
    [Fact]
    public void The_command_round_trips_through_Atlas_s_own_task_XML()
    {
        const string exe = @"C:\Tools & Apps\Atlas.exe";
        var xml = ScheduledTaskService.BuildTaskXml(exe, "--update-all", new CollectSchedule(), new ScheduleOptions(), @"PC\me");

        Assert.Equal(exe, TaskBatch.ExtractCommand(xml));
    }
}
