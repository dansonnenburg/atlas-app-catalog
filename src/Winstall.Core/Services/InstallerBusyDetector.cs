using System.Diagnostics;

namespace Winstall.Services;

/// <summary>Whether some OTHER installer is busy on this machine right now, so Atlas can wait for it
/// instead of colliding with it.
///
/// Atlas and configuration-management runs (ansible and the like) are deliberately independent - neither knows the other exists - so
/// the only safe meeting point is the machine itself:
/// <list type="bullet">
/// <item>Windows Installer holds the <c>Global\_MSIExecute</c> mutex for the whole of an MSI
///   transaction, whoever started it. While it exists, any MSI Atlas starts fails with 1618.</item>
/// <item>A <c>choco</c> or <c>winget</c> process in a DIFFERENT logon session is someone else's run:
///   ansible arrives over WinRM, and S4U scheduled tasks run in session 0, while Atlas's own children
///   share its session. That is the cheapest reliable way to tell "theirs" from "mine" without
///   walking parent-process chains.</item>
/// </list>
/// The decision is pure (<see cref="Decide"/>) so it is testable without either.</summary>
public static class InstallerBusyDetector
{
    private static readonly string[] ManagerProcesses = { "choco", "winget" };

    /// <summary>What is busy, as a sentence for the log, or null when the way is clear.</summary>
    public static string? Decide(
        bool msiTransactionActive, IEnumerable<(string Name, int SessionId)> processes, int mySessionId)
    {
        if (msiTransactionActive)
            return "Windows Installer is busy with another installation";

        var other = processes
            .Where(p => p.SessionId != mySessionId &&
                        ManagerProcesses.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .Select(p => p.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return other.Count == 0
            ? null
            : $"{string.Join(" and ", other)} is running for another session (an ansible or scheduled run)";
    }

    /// <summary>The live probe. Never throws: an unreadable process list or mutex counts as clear,
    /// because a check that cannot run must not stall every install forever.</summary>
    public static string? Probe()
    {
        try
        {
            var me = Process.GetCurrentProcess().SessionId;
            var procs = new List<(string, int)>();
            foreach (var name in ManagerProcesses)
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { procs.Add((p.ProcessName, p.SessionId)); }
                    catch { /* exited while we looked */ }
                    finally { p.Dispose(); }
                }
            }
            return Decide(MsiTransactionActive(), procs, me);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>True while an MSI transaction is under way. Exists-but-unopenable counts as active:
    /// the mutex belongs to the Windows Installer service, and an access-denied open still proves it
    /// is there.</summary>
    public static bool MsiTransactionActive()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            if (!Mutex.TryOpenExisting(@"Global\_MSIExecute", out var m)) return false;
            m.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Waits for <see cref="InstallerBusyDetector"/> to report the way clear, bounded, and
/// retries an operation that came back "another installation is in progress". Every dependency is
/// injected (probe, delay, clock) so the whole policy runs in a test in microseconds.</summary>
public sealed class InstallerWait
{
    private readonly Func<string?> _probe;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTime> _now;

    public InstallerWait(
        Func<string?>? probe = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTime>? now = null)
    {
        _probe = probe ?? InstallerBusyDetector.Probe;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>How long to wait for someone else's installer before giving up and trying anyway.</summary>
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>How often to look again while waiting.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How many times to re-run an operation that reported the installer busy.</summary>
    public int MaxBusyRetries { get; init; } = 3;

    /// <summary>Block until nothing else is installing, or <see cref="MaxWait"/> passes. Returns the
    /// blocker it gave up on (null when the way cleared), so the caller can say what it waited for.</summary>
    public async Task<string?> UntilClearAsync(Action<string> log, CancellationToken ct = default)
    {
        var blocker = _probe();
        if (blocker is null) return null;

        log($"Waiting: {blocker}.");
        var deadline = _now() + MaxWait;
        while (blocker is not null)
        {
            if (_now() >= deadline)
            {
                log($"Still busy after {MaxWait.TotalMinutes:F0} minutes ({blocker}) - trying anyway.");
                return blocker;
            }
            await _delay(PollInterval, ct);
            blocker = _probe();
        }
        log("The other installer has finished - continuing.");
        return null;
    }

    /// <summary>Run <paramref name="operation"/> after waiting for the way to clear, and again (after
    /// another wait) each time it reports the installer busy, up to <see cref="MaxBusyRetries"/>.</summary>
    public async Task<T> RunAsync<T>(
        Func<Task<T>> operation, Func<T, bool> reportedBusy, Action<string> log, CancellationToken ct = default)
    {
        await UntilClearAsync(log, ct);
        var result = await operation();
        for (var attempt = 1; attempt <= MaxBusyRetries && reportedBusy(result); attempt++)
        {
            log($"Another installation was in progress - retrying ({attempt}/{MaxBusyRetries}).");
            await _delay(PollInterval, ct);
            await UntilClearAsync(log, ct);
            result = await operation();
        }
        return result;
    }
}
