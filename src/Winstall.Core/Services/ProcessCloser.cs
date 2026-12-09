using System.Diagnostics;

namespace Winstall.Services;

/// <summary>A process the deployment wants closed before installing: a name to match (always) and,
/// when it came from lock-detection, the specific pid.</summary>
public sealed record CloseTarget(string Name, int? Pid);

/// <summary>Resolves and closes the apps blocking an install - the configured close-list unioned
/// with the processes Restart Manager found holding the target's files (<see cref="FileLockDetector"/>).
/// Closes gracefully first (CloseMainWindow), then force-kills after a grace period. The name
/// normalization + merge is pure/unit-tested; the actual close is a thin, Windows-friendly wrapper.</summary>
public static class ProcessCloser
{
    /// <summary>Bare process name for matching: trimmed, without a trailing ".exe".</summary>
    public static string Normalize(string? name)
    {
        var n = (name ?? "").Trim();
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        return n;
    }

    /// <summary>The distinct, normalized, non-empty names from a configured close-list. Pure.</summary>
    public static IReadOnlyList<string> MergeConfiguredNames(IEnumerable<string>? configured) =>
        (configured ?? Enumerable.Empty<string>())
        .Select(Normalize)
        .Where(n => n.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>The currently-running blockers: every running process whose name matches the
    /// configured list, plus each detected lock-holder. De-duplicated by pid.</summary>
    public static IReadOnlyList<CloseTarget> ResolveRunningBlockers(
        IEnumerable<string>? configured, IEnumerable<LockingProcess>? detected)
    {
        var targets = new List<CloseTarget>();
        var seenPids = new HashSet<int>();

        var names = new HashSet<string>(MergeConfiguredNames(configured), StringComparer.OrdinalIgnoreCase);
        if (names.Count > 0)
        {
            foreach (var p in SafeGetProcesses())
            {
                try
                {
                    if (names.Contains(p.ProcessName) && seenPids.Add(p.Id))
                        targets.Add(new CloseTarget(p.ProcessName, p.Id));
                }
                catch { /* process exited between enumeration and read */ }
                finally { p.Dispose(); }
            }
        }

        foreach (var d in detected ?? Enumerable.Empty<LockingProcess>())
        {
            if (seenPids.Add(d.Pid)) targets.Add(new CloseTarget(Normalize(d.ProcessName), d.Pid));
        }

        return targets;
    }

    /// <summary>Distinct display names for the prompt (e.g. "Brave, ollama").</summary>
    public static IReadOnlyList<string> DisplayNames(IEnumerable<CloseTarget> targets) =>
        targets.Select(t => t.Name).Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Close the targets: ask nicely (CloseMainWindow), wait <paramref name="graceSeconds"/>,
    /// then force-kill any survivors. Returns true if everything is gone.</summary>
    public static async Task<bool> CloseAsync(
        IEnumerable<CloseTarget> targets, int graceSeconds, Action<string> log, CancellationToken ct = default)
    {
        var procs = ResolveProcesses(targets);
        if (procs.Count == 0) return true;

        foreach (var p in procs)
        {
            try
            {
                log($"Closing {p.ProcessName} (pid {p.Id})...");
                if (!p.CloseMainWindow()) { /* no window / ignored - force-killed below */ }
            }
            catch { /* already gone */ }
        }

        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(0, graceSeconds));
        while (DateTime.UtcNow < deadline && procs.Any(p => !SafeHasExited(p)))
        {
            await Task.Delay(250, ct);
        }

        foreach (var p in procs.Where(p => !SafeHasExited(p)))
        {
            try
            {
                log($"Force-closing {p.ProcessName} (pid {p.Id})...");
                p.Kill(entireProcessTree: true);
            }
            catch (Exception ex) { log($"Could not close {p.ProcessName}: {ex.Message}"); }
        }

        var allGone = procs.All(SafeHasExited);
        foreach (var p in procs) p.Dispose();
        return allGone;
    }

    private static List<Process> ResolveProcesses(IEnumerable<CloseTarget> targets)
    {
        var byPid = new Dictionary<int, Process>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in targets)
        {
            if (t.Pid is { } pid)
            {
                try { if (!byPid.ContainsKey(pid)) byPid[pid] = Process.GetProcessById(pid); }
                catch { /* gone */ }
            }
            if (!string.IsNullOrWhiteSpace(t.Name)) names.Add(Normalize(t.Name));
        }

        foreach (var p in SafeGetProcesses())
        {
            try
            {
                if (names.Contains(p.ProcessName) && !byPid.ContainsKey(p.Id)) { byPid[p.Id] = p; continue; }
            }
            catch { }
            p.Dispose();
        }

        return byPid.Values.ToList();
    }

    private static IEnumerable<Process> SafeGetProcesses()
    {
        try { return Process.GetProcesses(); }
        catch { return Array.Empty<Process>(); }
    }

    private static bool SafeHasExited(Process p)
    {
        try { return p.HasExited; }
        catch { return true; }
    }
}
