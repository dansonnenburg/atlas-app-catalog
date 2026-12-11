using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Winstall.Services;

namespace Atlas;

/// <summary>Runs this same Atlas.exe headless, with administrator rights, for one job, and waits.</summary>
public interface IElevatedRunner
{
    /// <summary>The job's exit code, or null when the UAC prompt was declined or elevation is
    /// impossible - which the caller reports as "not approved" rather than as a failure.</summary>
    Task<int?> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default);
}

/// <summary>The real one: <c>runas</c> on <see cref="Environment.ProcessPath"/>. One UAC prompt per
/// call.
///
/// This is how a window that always runs with normal rights still reaches the work that needs admin
/// (a Chocolatey operation, the all-users half of Update all) - without restarting itself, which was
/// the old answer and is now actively wrong: an elevated Atlas cannot touch apps installed just for
/// the user (winget 0x8A15007D).</summary>
public sealed class ElevatedRunner : IElevatedRunner
{
    public async Task<int?> RunAsync(IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe) || !OperatingSystem.IsWindows()) return null;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo(exe, ScheduledTaskService.JoinArgs(args))
            {
                UseShellExecute = true,      // required for the runas verb
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (proc is null) return null;
            await proc.WaitForExitAsync(ct);
            return proc.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // ERROR_CANCELLED: the prompt was declined.
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AtlasLog.Warn($"Could not start Atlas with administrator rights: {ex.Message}");
            return null;
        }
    }
}
