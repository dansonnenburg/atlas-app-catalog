using System;
using System.IO;
using System.Threading.Tasks;
using Winstall.Models;
using Winstall.Services;
using Xunit;
using Xunit.Abstractions;

namespace Atlas.Tests;

/// <summary>Live checks of the two Windows behaviours the unattended design rests on, which no unit
/// test can prove. OFF unless <c>ATLAS_LIVE_TASK_PROBE=1</c>, because they touch the real Task
/// Scheduler and the first one raises a real UAC prompt. Run from a normal-rights shell:
/// <code>$env:ATLAS_LIVE_TASK_PROBE=1; dotnet test --filter LiveTaskProbe</code>
///
/// The tasks only record facts about themselves (`whoami /groups`, `winget --version`) into a temp
/// file, and are deleted afterwards. They install nothing.</summary>
public class LiveTaskProbeTests
{
    private readonly ITestOutputHelper _out;
    public LiveTaskProbeTests(ITestOutputHelper output) => _out = output;

    private static bool Enabled =>
        OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("ATLAS_LIVE_TASK_PROBE") == "1";

    private static readonly CollectSchedule FarAway = new() { Mode = ScheduleMode.Daily, TimeOfDay = new TimeOnly(3, 33) };

    /// <summary>A task registered with highest privileges (one UAC prompt, from this normal-rights
    /// process) can then be started on demand by the same normal-rights process with NO prompt, and
    /// really runs elevated. This is what lets "Update all" do the all-users half without asking.</summary>
    [Fact]
    public async Task LiveTaskProbe_an_elevated_task_runs_on_demand_without_a_prompt()
    {
        if (!Enabled) return;
        Assert.False(ScheduledTaskService.IsProcessElevated());   // the point is a normal-rights caller

        var name = "Atlas Live Probe Elevated " + Guid.NewGuid().ToString("N")[..8];
        var outFile = Path.Combine(Path.GetTempPath(), $"atlas-probe-{Guid.NewGuid():N}.txt");
        var svc = new ScheduledTaskService();
        try
        {
            var reg = await svc.RegisterAsync(@"C:\Windows\System32\cmd.exe", FarAway, name,
                $"/c whoami /groups > \"{outFile}\" & rem --scope machine",
                new ScheduleOptions { Elevated = true, StartWhenAvailable = false, ExecutionTimeLimit = TimeSpan.FromMinutes(5) });
            _out.WriteLine($"register: {reg.Success} {reg.Message}");
            Assert.True(reg.Success, reg.Message);

            var xml = await svc.QueryXmlAsync(name);
            Assert.True(ScheduledTaskService.IsElevatedWithArgs(xml, "--scope machine"), "registered definition is not elevated");

            var run = await svc.RunNowAsync(name);
            _out.WriteLine($"run-now from normal rights: {run.Success} {run.Message} {run.Details}");
            Assert.True(run.Success, $"{run.Message} {run.Details}");

            var text = await WaitForFileAsync(outFile);
            _out.WriteLine(text);
            Assert.Contains("High Mandatory Level", text);
        }
        finally
        {
            var del = await svc.DeleteAsync(name, elevateIfDenied: true);
            _out.WriteLine($"delete: {del.Success} {del.Message}");
            try { File.Delete(outFile); } catch { }
        }
    }

    /// <summary>A task set to run whether or not the user is signed in (S4U) finds and runs winget,
    /// but - even with LeastPrivilege - it gets the administrator's FULL token: Windows does not filter
    /// an S4U logon. That is why the per-user pass is always a signed-in (InteractiveToken) task; this
    /// probe pins the measured behaviour. Registering it needs admin (one UAC prompt).</summary>
    [Fact]
    public async Task LiveTaskProbe_a_signed_out_task_runs_winget_but_with_the_admin_token()
    {
        if (!Enabled) return;

        var name = "Atlas Live Probe User " + Guid.NewGuid().ToString("N")[..8];
        var outFile = Path.Combine(Path.GetTempPath(), $"atlas-probe-{Guid.NewGuid():N}.txt");
        var svc = new ScheduledTaskService();
        try
        {
            var reg = await svc.RegisterAsync(@"C:\Windows\System32\cmd.exe", FarAway, name,
                $"/c (whoami /groups & winget --version) > \"{outFile}\" 2>&1",
                new ScheduleOptions { RunWhetherLoggedOn = true, ExecutionTimeLimit = TimeSpan.FromMinutes(5) });
            _out.WriteLine($"register: {reg.Success} {reg.Message} {reg.Details}");
            Assert.True(reg.Success, reg.Message);
            Assert.Contains("whether or not", reg.Message);   // really S4U, not the logged-on-only fallback

            var run = await svc.RunNowAsync(name);
            Assert.True(run.Success, $"{run.Message} {run.Details}");

            var text = await WaitForFileAsync(outFile);
            _out.WriteLine(text);
            Assert.Matches(@"v\d+\.\d+", text);
            if (text.Contains(@"BUILTIN\Administrators"))   // an admin account: the token is not filtered
                Assert.Contains("High Mandatory Level", text);
        }
        finally
        {
            await svc.DeleteAsync(name, elevateIfDenied: true);
            try { File.Delete(outFile); } catch { }
        }
    }

    private static async Task<string> WaitForFileAsync(string path)
    {
        for (var i = 0; i < 60; i++)
        {
            if (File.Exists(path))
            {
                await Task.Delay(1000);   // let the writer finish
                try { return await File.ReadAllTextAsync(path); } catch (IOException) { }
            }
            await Task.Delay(1000);
        }
        return "(the task never wrote its output)";
    }
}
