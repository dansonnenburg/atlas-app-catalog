using System.Collections.Generic;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Homebrew package source (macOS/Linux). <c>brew search</c> prints bare names (grouped
/// under <c>==&gt;</c> section headers), so search results have no version until installed;
/// <c>brew list --versions</c> gives the installed id → version map. Unlike choco/apt, brew install
/// needs no elevation.</summary>
public sealed class BrewPackageSource : IPackageSource
{
    public string Id => "brew";
    public string DisplayName => "Homebrew";
    public bool IsAvailable { get; } = Cli.Exists("brew");

    private const string Glyph = "\U0001F37A"; // beer mug (Homebrew)

    public async Task<IReadOnlyList<PackageSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return System.Array.Empty<PackageSearchResult>();
        var (started, _, stdout, _) = await Cli.CaptureAsync("brew", new[] { "search", query }, ct);
        return started ? ParseSearch(stdout) : System.Array.Empty<PackageSearchResult>();
    }

    /// <summary>Parses <c>brew search</c> output: one name per line, skipping blank lines and the
    /// <c>==&gt; Formulae</c> / <c>==&gt; Casks</c> section headers. Pure + static for unit testing.</summary>
    public static IReadOnlyList<PackageSearchResult> ParseSearch(string output)
    {
        var results = new List<PackageSearchResult>();
        if (string.IsNullOrWhiteSpace(output)) return results;
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var name = raw.Trim();
            if (name.Length == 0 || name.StartsWith("==>", System.StringComparison.Ordinal)) continue;
            if (name.StartsWith("If you meant", System.StringComparison.Ordinal)) continue; // "no matches" hint
            results.Add(new PackageSearchResult(name, name, "", "brew", null, Glyph));
        }
        return results;
    }

    /// <summary>Parses <c>brew list --versions</c>: <c>name v1 [v2 ...]</c> per line, keeping the
    /// first version. Pure + static for unit testing.</summary>
    public static IReadOnlyDictionary<string, string> ParseInstalled(string output)
    {
        var map = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return map;
        foreach (var raw in output.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            map[parts[0]] = parts.Length > 1 ? parts[1] : "";
        }
        return map;
    }

    public async Task<ActionResult> InstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "install", package.Id }, $"install {package.Id}", log, ct);

    public async Task<ActionResult> UpgradeAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "upgrade", package.Id }, $"upgrade {package.Id}", log, ct);

    public async Task<ActionResult> UninstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "uninstall", package.Id }, $"uninstall {package.Id}", log, ct);

    private static async Task<ActionResult> RunAsync(string[] args, string human, Action<string> log, CancellationToken ct)
    {
        log("brew " + human);
        var exit = await Cli.RunStreamingAsync("brew", args, log, ct);
        if (exit is null) return ActionResult.Fail("Could not start brew. Is Homebrew installed and on PATH?");
        return exit == 0
            ? ActionResult.Ok($"brew {human} completed.")
            : ActionResult.Fail($"brew exited with code {exit} ({human}).");
    }

    public async Task<IReadOnlyDictionary<string, string>> GetInstalledAsync(CancellationToken ct = default)
    {
        var (started, _, stdout, _) = await Cli.CaptureAsync("brew", new[] { "list", "--versions" }, ct);
        return started ? ParseInstalled(stdout) : new Dictionary<string, string>();
    }

    /// <summary>Homebrew's own outdated list, so no version comparison is needed here. JSON rather
    /// than the human form because the plain output is one bare name per line with no versions.
    ///
    /// Caveat: unlike the choco and APT parsers, this shape could not be verified against a live
    /// Homebrew (the dev box is Windows); it follows the documented <c>--json=v2</c> schema and is
    /// written to tolerate both the formula shape (<c>installed_versions</c> as an array) and the
    /// cask shape (the same field as a bare string), plus missing fields either way.</summary>
    public async Task<IReadOnlyDictionary<string, PackageUpgrade>> GetUpgradesAsync(CancellationToken ct = default)
    {
        var (started, _, stdout, _) = await Cli.CaptureAsync(
            "brew", new[] { "outdated", "--json=v2" }, ct);
        return started ? ParseOutdated(stdout) : new Dictionary<string, PackageUpgrade>();
    }

    /// <summary>Parses <c>brew outdated --json=v2</c>:
    /// <c>{"formulae":[{"name","installed_versions","current_version","pinned"}],"casks":[...]}</c>.
    /// Pinned formulae are skipped - a pin exists to stop upgrades. Malformed JSON yields an empty
    /// map rather than throwing, matching how every other parser here fails. Pure + static for
    /// unit testing.</summary>
    public static IReadOnlyDictionary<string, PackageUpgrade> ParseOutdated(string output)
    {
        var map = new Dictionary<string, PackageUpgrade>(System.StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(output)) return map;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(output);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return map;

            foreach (var group in new[] { "formulae", "casks" })
            {
                if (!doc.RootElement.TryGetProperty(group, out var items)) continue;
                if (items.ValueKind != System.Text.Json.JsonValueKind.Array) continue;

                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != System.Text.Json.JsonValueKind.Object) continue;

                    var name = Text(item, "name");
                    var available = Text(item, "current_version");
                    if (name.Length == 0 || available.Length == 0) continue;

                    if (item.TryGetProperty("pinned", out var pinned)
                        && pinned.ValueKind == System.Text.Json.JsonValueKind.True) continue;

                    map[name] = new PackageUpgrade(name, name, InstalledVersion(item), available, "brew");
                }
            }
        }
        catch (System.Text.Json.JsonException)
        {
            return new Dictionary<string, PackageUpgrade>(System.StringComparer.OrdinalIgnoreCase);
        }

        return map;
    }

    private static string Text(System.Text.Json.JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    /// <summary>The installed version, from either shape. Several versions can be installed side by
    /// side; the last is the newest, and that is the one an upgrade moves away from.</summary>
    private static string InstalledVersion(System.Text.Json.JsonElement item)
    {
        if (!item.TryGetProperty("installed_versions", out var v)) return "";

        if (v.ValueKind == System.Text.Json.JsonValueKind.String) return v.GetString() ?? "";

        if (v.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            var last = "";
            foreach (var entry in v.EnumerateArray())
                if (entry.ValueKind == System.Text.Json.JsonValueKind.String)
                    last = entry.GetString() ?? last;
            return last;
        }

        return "";
    }
}
