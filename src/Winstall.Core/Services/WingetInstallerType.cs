using System.Diagnostics;

namespace Winstall.Services;

/// <summary>What kind of installer a winget package uses, read from <c>winget show</c> - used to
/// decide whether an install may run with administrator rights at all.
///
/// Portable packages (and MSIX/AppX) install for the current user only, and winget refuses to put one
/// there from an administrator process: <c>0x8A15007D</c>, ADMIN_CONTEXT_ACTION_PROHIBITED. Claude
/// Code's package is portable, which is how "Install Claude Code" failed - Atlas.Deploy had elevated
/// itself for the install. Everything else keeps the old behaviour (elevate for an interactive
/// install), because a machine-wide installer genuinely needs it.</summary>
public static class WingetInstallerType
{
    /// <summary>The "Installer Type:" value from <c>winget show</c> output, lower-cased; null when the
    /// output has none. Pure.</summary>
    public static string? Parse(string? showOutput)
    {
        if (string.IsNullOrEmpty(showOutput)) return null;
        foreach (var raw in showOutput.Split('\n'))
        {
            var line = raw.Trim();
            const string key = "Installer Type:";
            if (line.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                var value = line[key.Length..].Trim();
                return value.Length == 0 ? null : value.ToLowerInvariant();
            }
        }
        return null;
    }

    /// <summary>True for installer types that only ever install for the current user, and so must NOT
    /// be run elevated. Pure.</summary>
    public static bool IsUserOnly(string? installerType) =>
        installerType is "portable" or "msix" or "appx";

    /// <summary>The live lookup. Null on any failure (winget missing, timeout, package not found), and
    /// a caller treats null as "unknown - keep the old behaviour".</summary>
    public static async Task<string?> LookupAsync(string id, string source, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var psi = new ProcessStartInfo("winget")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "show", "--id", id, "--exact", "--source", source,
                                      "--accept-source-agreements", "--disable-interactivity" })
                psi.ArgumentList.Add(a);

            using var proc = Process.Start(psi);
            if (proc is null) return null;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var output = await proc.StandardOutput.ReadToEndAsync(timeout.Token);
            await proc.WaitForExitAsync(timeout.Token);
            return proc.ExitCode == 0 ? Parse(output) : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
