using System.Diagnostics;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Installs a chosen <see cref="PackageSearchResult"/> on THIS device via winget, streaming
/// progress line-by-line. Local only - no WSL, no WinRM: the standalone App Catalog runs on the box it
/// installs onto. Args are passed via ArgumentList (no shell), and the exact id + source are pinned so
/// a search result installs unambiguously.</summary>
public sealed class LocalInstallService
{
    /// <summary>Builds the winget argv for a silent, exact, auto-accepting install of one package.
    /// Pure + static so it is unit-tested without running winget.</summary>
    public static IReadOnlyList<string> BuildInstallArguments(string id, string source)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsWhiteSpace))
            throw new ArgumentException("A winget package id must be a single non-empty token.", nameof(id));

        var args = new List<string>
        {
            "install", "--id", id, "--exact",
            "--silent", "--accept-package-agreements", "--accept-source-agreements",
            "--disable-interactivity",
        };
        if (!string.IsNullOrWhiteSpace(source))
        {
            args.Add("--source");
            args.Add(source);
        }
        return args;
    }

    public async Task<ActionResult> InstallAsync(
        PackageSearchResult package, Action<string> log, CancellationToken ct = default)
    {
        if (package is null) return ActionResult.Fail("No package selected.");

        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in BuildInstallArguments(package.Id, package.Source)) psi.ArgumentList.Add(a);

        log($"winget install --id {package.Id} --source {package.Source} --exact --silent");

        Process proc;
        try
        {
            proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null.");
        }
        catch (Exception ex)
        {
            return ActionResult.Fail("Could not start winget. Is the Windows Package Manager installed and on PATH?", ex.Message);
        }

        var outputTask = StreamLinesAsync(proc.StandardOutput, log, ct);
        var errorTask = StreamLinesAsync(proc.StandardError, line => log($"[stderr] {line}"), ct);
        try
        {
            await Task.WhenAll(outputTask, errorTask);
            await proc.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        return proc.ExitCode == 0
            ? ActionResult.Ok($"Installed {package.Name} ({package.Id}).")
            : ActionResult.Fail($"winget exited with code {proc.ExitCode} installing {package.Id}.");
    }

    private static async Task StreamLinesAsync(StreamReader reader, Action<string> log, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            // winget paints progress bars with carriage returns; keep only lines with real content.
            var trimmed = line.Trim();
            if (trimmed.Length > 0) log(trimmed);
        }
    }
}
