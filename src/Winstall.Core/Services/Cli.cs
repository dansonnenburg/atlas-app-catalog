using System.Diagnostics;

namespace Winstall.Services;

/// <summary>Small cross-platform helpers for locating and running external package-manager CLIs
/// (winget / choco / brew / apt). Keeps the per-source classes free of ProcessStartInfo boilerplate
/// and PATH-probing quirks. All args go through <see cref="ProcessStartInfo.ArgumentList"/> (never a
/// shell string), so values with spaces are safe and there is no shell-injection surface.</summary>
public static class Cli
{
    /// <summary>Resolves an executable name to a full path by scanning <c>PATH</c> (honouring
    /// <c>PATHEXT</c> on Windows), or <c>null</c> if it isn't installed. Used as the availability
    /// probe for each package source - a source whose CLI isn't present is simply hidden.</summary>
    public static string? Which(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;

        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        var exts = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
            : new[] { "" };

        foreach (var dir in dirs)
        {
            foreach (var ext in exts)
            {
                string candidate;
                try { candidate = Path.Combine(dir.Trim('"'), exe + ext); }
                catch { continue; } // a malformed PATH entry must not throw
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    /// <summary>True if <paramref name="exe"/> is on PATH.</summary>
    public static bool Exists(string exe) => Which(exe) != null;

    private static ProcessStartInfo NewPsi(string file, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Runs a CLI to completion and captures stdout. <c>Started=false</c> means the tool
    /// couldn't be launched (missing/not on PATH); the caller treats that as "source unavailable",
    /// not a failure. Non-zero exit is still returned (many tools exit non-zero on "no matches").</summary>
    public static async Task<(bool Started, int ExitCode, string StdOut, string StdErr)> CaptureAsync(
        string file, IEnumerable<string> args, CancellationToken ct = default)
    {
        Process proc;
        try { proc = Process.Start(NewPsi(file, args)) ?? throw new InvalidOperationException("Process.Start returned null."); }
        catch { return (false, -1, "", ""); }

        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } throw; }

        return (true, proc.ExitCode, await outTask, await errTask);
    }

    /// <summary>Runs a CLI streaming each stdout/stderr line to <paramref name="log"/> (for the live
    /// install log). Returns the exit code, or <c>null</c> if the tool couldn't be started.</summary>
    public static async Task<int?> RunStreamingAsync(
        string file, IEnumerable<string> args, Action<string> log, CancellationToken ct = default)
    {
        Process proc;
        try { proc = Process.Start(NewPsi(file, args)) ?? throw new InvalidOperationException("Process.Start returned null."); }
        catch { return null; }

        var outTask = StreamLinesAsync(proc.StandardOutput, log, ct);
        var errTask = StreamLinesAsync(proc.StandardError, line => log($"[stderr] {line}"), ct);
        try
        {
            await Task.WhenAll(outTask, errTask);
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } throw; }

        return proc.ExitCode;
    }

    private static async Task StreamLinesAsync(StreamReader reader, Action<string> log, CancellationToken ct)
    {
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) != null)
            log(line);
    }
}
