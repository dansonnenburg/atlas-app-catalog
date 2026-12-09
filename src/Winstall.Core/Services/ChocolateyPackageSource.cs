using System.Collections.Generic;
using System.Linq;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Chocolatey package source (Windows). Uses choco's machine-readable (<c>-r</c>) output,
/// which is <c>name|version</c> per line for both search and the local list, so parsing is stable
/// across choco 1.x/2.x. Install/upgrade/uninstall shell <c>choco</c> with <c>-y --no-progress</c>;
/// note these need an elevated process - an unprivileged run surfaces choco's own "requires admin"
/// error through the log rather than crashing.</summary>
public sealed class ChocolateyPackageSource : IPackageSource
{
    public string Id => "chocolatey";
    public string DisplayName => "Chocolatey";
    public bool IsAvailable { get; } = Cli.Exists("choco");

    private const string Glyph = "\U0001F36B"; // chocolate bar

    public async Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return System.Array.Empty<PackageSearchResult>();
        var (started, _, stdout, _) = await Cli.CaptureAsync(
            "choco", new[] { "search", query, "-r", "--page-size", "40" }, ct);
        return started ? ParseList(stdout) : System.Array.Empty<PackageSearchResult>();
    }

    /// <summary>Parses choco's <c>-r</c> (limit-output) <c>name|version</c> lines into results. Pure
    /// + static for unit testing without choco present.</summary>
    public static IReadOnlyList<PackageSearchResult> ParseList(string output)
    {
        var results = new List<PackageSearchResult>();
        if (string.IsNullOrWhiteSpace(output)) return results;
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var pipe = line.IndexOf('|');
            if (pipe <= 0) continue; // only count rows in the id|version shape
            var id = line[..pipe].Trim();
            var version = line[(pipe + 1)..].Trim();
            if (id.Length == 0) continue;
            results.Add(new PackageSearchResult(id, id, version, "chocolatey", null, Glyph));
        }
        return results;
    }

    public async Task<ActionResult> InstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "install", package.Id, "-y", "--no-progress" }, $"install {package.Id}", log, ct);

    public async Task<ActionResult> UpgradeAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "upgrade", package.Id, "-y", "--no-progress" }, $"upgrade {package.Id}", log, ct);

    public async Task<ActionResult> UninstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "uninstall", package.Id, "-y" }, $"uninstall {package.Id}", log, ct);

    private static async Task<ActionResult> RunAsync(string[] args, string human, Action<string> log, CancellationToken ct)
    {
        log("choco " + human);
        var exit = await Cli.RunStreamingAsync("choco", args, log, ct);
        if (exit is null) return ActionResult.Fail("Could not start choco. Is Chocolatey installed and on PATH?");
        // choco returns 0 on success; 1641/3010 indicate a reboot is pending (still a success).
        return exit is 0 or 1641 or 3010
            ? ActionResult.Ok($"choco {human} completed.")
            : ActionResult.Fail($"choco exited with code {exit} ({human}). Chocolatey actions require an elevated process.");
    }

    public async Task<IReadOnlyDictionary<string, string>> GetInstalledAsync(CancellationToken ct = default)
    {
        // choco 2.x lists local packages with `choco list`; 1.x needs `--local-only`. Try the 1.x
        // form first (2.x ignores unknown flags or returns nothing), then fall back.
        var (started, exit, stdout, _) = await Cli.CaptureAsync("choco", new[] { "list", "--local-only", "-r" }, ct);
        if (!started) return new Dictionary<string, string>();
        if (exit != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            var fallback = await Cli.CaptureAsync("choco", new[] { "list", "-r" }, ct);
            stdout = fallback.StdOut;
        }

        var map = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var p in ParseList(stdout)) map[p.Id] = p.Version;
        return map;
    }

    /// <summary>Chocolatey has its own outdated check, so no version comparison is needed here.
    /// Verified against choco 2.7.5 on Windows.</summary>
    public async Task<IReadOnlyDictionary<string, PackageUpgrade>> GetUpgradesAsync(CancellationToken ct = default)
    {
        var (started, _, stdout, _) = await Cli.CaptureAsync("choco", new[] { "outdated", "-r" }, ct);
        return started ? ParseOutdated(stdout) : new Dictionary<string, PackageUpgrade>();
    }

    /// <summary>Parses <c>choco outdated -r</c>: one <c>id|installed|available|pinned</c> line per
    /// outdated package, no header. Pinned packages are skipped - the user pinned them precisely so
    /// they would not be upgraded, and offering the update anyway would fight that. Pure + static for
    /// unit testing.</summary>
    public static IReadOnlyDictionary<string, PackageUpgrade> ParseOutdated(string output)
    {
        var map = new Dictionary<string, PackageUpgrade>(System.StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return map;

        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var parts = line.Split('|');
            if (parts.Length < 3) continue;

            var id = parts[0].Trim();
            var installed = parts[1].Trim();
            var available = parts[2].Trim();
            var pinned = parts.Length > 3 && bool.TryParse(parts[3].Trim(), out var p) && p;
            if (id.Length == 0 || available.Length == 0 || pinned) continue;

            // The -r output is pure data, but the human form prints its own pipe-separated column
            // header (" Output is Id | Version | Available Version | Pinned"), which otherwise parses
            // as a package, and a trailing summary sentence. No Chocolatey package id contains
            // whitespace, so that is the tell for both.
            if (id.Any(char.IsWhiteSpace)) continue;

            map[id] = new PackageUpgrade(id, id, installed, available, "chocolatey");
        }
        return map;
    }
}
