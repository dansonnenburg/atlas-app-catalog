using System.Diagnostics;
using System.Text;

namespace Winstall.Services;

/// <summary>Runs a local installer and returns its raw exit code (classified by
/// <see cref="DeploymentExitCode"/>): an MSI via <c>msiexec /i &lt;file&gt; /qn /norestart</c> (same
/// shape as <see cref="WinRmService.BuildMsiexecArgs"/>, but local) or an EXE with its silent switches.
/// winget installs stay with <see cref="LocalInstallService"/>/<see cref="InstalledPackagesService"/>.
/// The argument builders are pure/static and unit-tested.</summary>
public sealed class InstallerRunner
{
    /// <summary>msiexec argv for a silent install: <c>/i "path" /qn /norestart [extra...]</c>.</summary>
    public static IReadOnlyList<string> BuildMsiArgs(string installerPath, string? extraArgs)
    {
        var args = new List<string> { "/i", installerPath, "/qn", "/norestart" };
        args.AddRange(SplitArgs(extraArgs));
        return args;
    }

    /// <summary>The EXE's own silent switches (the whole argument list).</summary>
    public static IReadOnlyList<string> BuildExeArgs(string? silentArgs) => SplitArgs(silentArgs);

    public Task<int> RunMsiAsync(string installerPath, string? extraArgs, Action<string> log, CancellationToken ct = default)
    {
        var args = BuildMsiArgs(installerPath, extraArgs);
        log($"msiexec {string.Join(' ', args)}");
        return RunAsync("msiexec.exe", args, log, ct);
    }

    public Task<int> RunExeAsync(string installerPath, string? silentArgs, Action<string> log, CancellationToken ct = default)
    {
        var args = BuildExeArgs(silentArgs);
        log($"{installerPath} {string.Join(' ', args)}");
        return RunAsync(installerPath, args, log, ct);
    }

    /// <summary>Run an arbitrary process (e.g. winget with pre-built argv) and return its exit code.</summary>
    public Task<int> RunProcessAsync(string file, IReadOnlyList<string> args, Action<string> log, CancellationToken ct = default) =>
        RunAsync(file, args, log, ct);

    private static async Task<int> RunAsync(string file, IReadOnlyList<string> args, Action<string> log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Process proc;
        try { proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null."); }
        catch (Exception ex) { log($"Could not start installer: {ex.Message}"); return -1; }

        _ = proc.StandardOutput.ReadToEndAsync(ct); // many installers write nothing; drained, ignored
        _ = proc.StandardError.ReadToEndAsync(ct);
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } throw; }

        return proc.ExitCode;
    }

    /// <summary>Splits a command-line argument string into tokens, honoring double-quoted runs and
    /// stripping the surrounding quotes (ProcessStartInfo.ArgumentList re-escapes each token). Pure.</summary>
    public static IReadOnlyList<string> SplitArgs(string? s)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(s)) return list;

        var sb = new StringBuilder();
        var inQuotes = false;
        foreach (var c in s)
        {
            if (c == '"') { inQuotes = !inQuotes; }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); }
            }
            else { sb.Append(c); }
        }
        if (sb.Length > 0) list.Add(sb.ToString());
        return list;
    }
}
