using System.Collections.Generic;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Debian/Ubuntu APT package source (Linux). <c>apt-cache search</c> gives
/// <c>name - summary</c> lines (no version); <c>dpkg-query</c> gives the installed id → version map.
/// Install/upgrade/remove shell <c>apt-get</c>, which needs root - an unprivileged run surfaces apt's
/// own permission error through the log. Availability keys off <c>apt-get</c> being on PATH.</summary>
public sealed class AptPackageSource : IPackageSource
{
    public string Id => "apt";
    public string DisplayName => "APT";
    public bool IsAvailable { get; } = Cli.Exists("apt-get");

    private const string Glyph = "\U0001F4E6"; // package

    public async Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return System.Array.Empty<PackageSearchResult>();
        var (started, _, stdout, _) = await Cli.CaptureAsync("apt-cache", new[] { "search", query }, ct);
        return started ? ParseSearch(stdout) : System.Array.Empty<PackageSearchResult>();
    }

    /// <summary>Parses <c>apt-cache search</c> output: <c>name - short description</c> per line. The
    /// description rides in <see cref="PackageSearchResult.Publisher"/>. Pure + static for testing.</summary>
    public static IReadOnlyList<PackageSearchResult> ParseSearch(string output)
    {
        var results = new List<PackageSearchResult>();
        if (string.IsNullOrWhiteSpace(output)) return results;
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var dash = line.IndexOf(" - ", System.StringComparison.Ordinal);
            var id = (dash > 0 ? line[..dash] : line).Trim();
            var summary = dash > 0 ? line[(dash + 3)..].Trim() : null;
            if (id.Length == 0) continue;
            results.Add(new PackageSearchResult(id, id, "", "apt", summary, Glyph));
        }
        return results;
    }

    /// <summary>Parses <c>dpkg-query -W -f=${Package} ${Version}\n</c>: <c>name version</c> per line.
    /// Pure + static for testing.</summary>
    public static IReadOnlyDictionary<string, string> ParseInstalled(string output)
    {
        var map = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return map;
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var sp = line.IndexOf(' ');
            var id = (sp > 0 ? line[..sp] : line).Trim();
            var version = sp > 0 ? line[(sp + 1)..].Trim() : "";
            if (id.Length == 0) continue;
            map[id] = version;
        }
        return map;
    }

    public async Task<ActionResult> InstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "install", "-y", package.Id }, $"install {package.Id}", log, ct);

    public async Task<ActionResult> UpgradeAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "install", "--only-upgrade", "-y", package.Id }, $"upgrade {package.Id}", log, ct);

    public async Task<ActionResult> UninstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "remove", "-y", package.Id }, $"remove {package.Id}", log, ct);

    private static async Task<ActionResult> RunAsync(string[] args, string human, Action<string> log, CancellationToken ct)
    {
        log("apt-get " + human);
        var exit = await Cli.RunStreamingAsync("apt-get", args, log, ct);
        if (exit is null) return ActionResult.Fail("Could not start apt-get. Is this a Debian/Ubuntu system?");
        return exit == 0
            ? ActionResult.Ok($"apt-get {human} completed.")
            : ActionResult.Fail($"apt-get exited with code {exit} ({human}). APT actions require root (run elevated / via sudo).");
    }

    public async Task<IReadOnlyDictionary<string, string>> GetInstalledAsync(CancellationToken ct = default)
    {
        var (started, _, stdout, _) = await Cli.CaptureAsync(
            "dpkg-query", new[] { "-W", "-f=${Package} ${Version}\n" }, ct);
        return started ? ParseInstalled(stdout) : new Dictionary<string, string>();
    }

    /// <summary>APT's own "what can be upgraded" list, so no version comparison is needed here.
    /// This reads the local package lists - it does not refresh them, because `apt-get update` needs
    /// root and a network round trip; a stale list is the user's call to refresh, not ours.
    /// Verified against apt 3.2.1 on Ubuntu.</summary>
    public async Task<IReadOnlyDictionary<string, PackageUpgrade>> GetUpgradesAsync(CancellationToken ct = default)
    {
        var (started, _, stdout, _) = await Cli.CaptureAsync("apt", new[] { "list", "--upgradable" }, ct);
        return started ? ParseUpgradable(stdout) : new Dictionary<string, PackageUpgrade>();
    }

    /// <summary>Parses <c>apt list --upgradable</c>:
    /// <c>name/suite 1.2-3 amd64 [upgradable from: 1.2-2]</c> per line, after a <c>Listing...</c>
    /// header. The <c>/suite</c> suffix and the architecture are dropped - the package id APT acts on
    /// is the bare name, which is also what <c>dpkg-query</c> reports, so ids line up with
    /// <see cref="ParseInstalled"/>. Pure + static for unit testing.</summary>
    public static IReadOnlyDictionary<string, PackageUpgrade> ParseUpgradable(string output)
    {
        var map = new Dictionary<string, PackageUpgrade>(System.StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return map;

        const string marker = "[upgradable from:";

        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var at = line.IndexOf(marker, System.StringComparison.OrdinalIgnoreCase);
            if (at < 0) continue;   // "Listing..." and any warning line

            var installed = line[(at + marker.Length)..].TrimEnd(']', ' ').Trim();

            var head = line[..at].Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (head.Length < 2) continue;

            var id = head[0];
            var slash = id.IndexOf('/');
            if (slash > 0) id = id[..slash];

            var available = head[1];
            if (id.Length == 0 || available.Length == 0) continue;

            map[id] = new PackageUpgrade(id, id, installed, available, "apt");
        }
        return map;
    }
}
