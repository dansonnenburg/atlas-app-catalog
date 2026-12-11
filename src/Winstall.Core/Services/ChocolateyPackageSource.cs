using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Chocolatey package source (Windows). Uses choco's machine-readable (<c>-r</c>) output,
/// which is <c>name|version</c> per line for both search and the local list, so parsing is stable
/// across choco 1.x/2.x. Install/upgrade/uninstall shell <c>choco</c> with <c>-y --no-progress</c>;
/// note these need an elevated process - an unprivileged run surfaces choco's own "requires admin"
/// error through the log rather than crashing, and <see cref="DescribeFailure"/> names the cause.</summary>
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
    {
        var current = await AlreadyCurrentVersionAsync(package.Id, ct);
        if (current is null)
            return await RunAsync(new[] { "upgrade", package.Id, "-y", "--no-progress" }, $"upgrade {package.Id}", log, ct);

        // The app updated itself past Chocolatey's record. Re-running the package script would only
        // reinstall the same version - and a broken script (paint.net 5.2.1: it names an MSI the
        // package doesn't contain) fails every night. Record the new version without the script.
        log($"{package.Name} is already at {current}; recording it in Chocolatey without reinstalling.");
        var result = await RunAsync(new[] { "upgrade", package.Id, "-y", "--no-progress", "--skip-powershell" },
            $"upgrade {package.Id} --skip-powershell", log, ct);
        return result.Success
            ? ActionResult.Ok($"{package.Name} was already at {current}; Chocolatey's record now matches.")
            : result;
    }

    /// <summary>The app's own installed version when it is already at the version Chocolatey would
    /// install, else null (run the package normally). Local checks first; the feed is asked only
    /// when the app is ahead of Chocolatey's record.</summary>
    private static async Task<string?> AlreadyCurrentVersionAsync(string id, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var root = ChocolateyRoot();
            var recorded = RecordedVersion(root, id);
            if (recorded is null) return null;
            var names = SnapshotDisplayNames(root, id, recorded);
            var installed = names.SelectMany(UninstallDisplayVersions).ToList();
            if (!installed.Any(v => CompareVersions(v, recorded) > 0)) return null;

            var (started, exit, stdout, _) = await Cli.CaptureAsync("choco", new[] { "search", id, "--exact", "-r" }, ct);
            if (!started || exit != 0) return null;
            var available = ParseList(stdout).FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Version;
            return RecordOnlyVersion(recorded, installed, available);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; } // any doubt: run the package as before
    }

    /// <summary>The installed app version that makes a script run pointless: newer than Chocolatey's
    /// record, at least the available version, and on the same major version as it (a guard against
    /// uninstall entries whose DisplayVersion uses another scheme). Null = run the package.</summary>
    public static string? RecordOnlyVersion(string recorded, IEnumerable<string> installedVersions, string? available)
    {
        if (string.IsNullOrWhiteSpace(available) || Numbers(available).Length == 0) return null;
        return installedVersions
            .Where(v => Numbers(v).Length > 0)
            .Where(v => CompareVersions(v, recorded) > 0)
            .Where(v => Numbers(v)[0] == Numbers(available)[0])
            .Where(v => CompareVersions(v, available) >= 0)
            .OrderByDescending(v => v, Comparer<string>.Create(CompareVersions))
            .FirstOrDefault();
    }

    /// <summary>Compares the leading numeric segments both versions have. Extra segments are ignored,
    /// so a Chocolatey fix version (5.2.1.20261210) equals the app's 5.2.1 - it repackages the same
    /// app. Text after the numbers ("1.2 (x64)") is ignored.</summary>
    public static int CompareVersions(string a, string b)
    {
        var x = Numbers(a); var y = Numbers(b);
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        return 0;
    }

    private static long[] Numbers(string v)
    {
        var m = Regex.Match(v ?? "", @"^\s*v?(\d+(?:\.\d+)*)");
        return m.Success
            ? m.Groups[1].Value.Split('.').Select(p => long.TryParse(p, out var n) ? n : 0).ToArray()
            : System.Array.Empty<long>();
    }

    /// <summary>The DisplayNames Chocolatey recorded for the package's install, from its registry
    /// snapshot (<c>.chocolatey\&lt;id&gt;.&lt;version&gt;\.registry</c>). The key paths in it go stale when
    /// an app updates itself under a new product code, so match on the name.</summary>
    public static IReadOnlyList<string> SnapshotDisplayNames(string chocoRoot, string id, string version)
    {
        var file = Path.Combine(chocoRoot, ".chocolatey", $"{id}.{version}", ".registry");
        if (!File.Exists(file)) return System.Array.Empty<string>();
        return XDocument.Load(file).Descendants("key")
            .Select(k => (string?)k.Attribute("displayName"))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The version Chocolatey has recorded for a package, from its lib folder's nuspec.</summary>
    public static string? RecordedVersion(string chocoRoot, string id)
    {
        var file = Path.Combine(chocoRoot, "lib", id, id + ".nuspec");
        if (!File.Exists(file)) return null;
        return XDocument.Load(file).Descendants().FirstOrDefault(e => e.Name.LocalName == "version")?.Value.Trim();
    }

    private static string ChocolateyRoot() =>
        Environment.GetEnvironmentVariable("ChocolateyInstall") is { Length: > 0 } r
            ? r
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey");

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> UninstallDisplayVersions(string displayName)
    {
        var keys = new[]
        {
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
        };
        foreach (var (hive, path) in keys)
        {
            using var root = hive.OpenSubKey(path);
            if (root is null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(sub);
                if (key?.GetValue("DisplayName") is string name
                    && name.Equals(displayName, StringComparison.OrdinalIgnoreCase)
                    && key.GetValue("DisplayVersion") is string version)
                    yield return version;
            }
        }
    }

    public async Task<ActionResult> UninstallAsync(PackageSearchResult package, Action<string> log, CancellationToken ct = default)
        => await RunAsync(new[] { "uninstall", package.Id, "-y" }, $"uninstall {package.Id}", log, ct);

    private static async Task<ActionResult> RunAsync(string[] args, string human, Action<string> log, CancellationToken ct)
    {
        log("choco " + human);
        var output = new List<string>();
        var exit = await Cli.RunStreamingAsync("choco", args, line => { output.Add(line); log(line); }, ct);
        if (exit is null) return ActionResult.Fail("Could not start choco. Is Chocolatey installed and on PATH?");
        // choco returns 0 on success; 1641/3010 indicate a reboot is pending (still a success).
        return exit is 0 or 1641 or 3010
            ? ActionResult.Ok($"choco {human} completed.")
            : ActionResult.Fail(DescribeFailure(exit.Value, human, output));
    }

    /// <summary>Turns a failed choco run into a message that names the real cause, read from choco's
    /// own output. Elevation is only blamed when choco says so: a broken dependency elsewhere in the
    /// Chocolatey lib folder, or a broken package, fails with exit 1 or an installer code too, and
    /// "requires elevation" sent people the wrong way. Pure + static for unit testing.</summary>
    public static string DescribeFailure(int exit, string human, IEnumerable<string> output)
    {
        var lines = output.ToList();
        var head = $"choco exited with code {exit} ({human}).";

        if (lines.Any(l => l.Contains("not running from an elevated", StringComparison.OrdinalIgnoreCase)
                           || l.Contains("Access to the path", StringComparison.OrdinalIgnoreCase)))
            return head + " Chocolatey needs an elevated process for this.";

        var dependency = lines
            .Select(l => System.Text.RegularExpressions.Regex.Match(l, @"Unable to resolve dependency '([^']+)'"))
            .FirstOrDefault(m => m.Success);
        if (dependency is not null)
            return head + $" Another installed Chocolatey package depends on '{dependency.Groups[1].Value}', which"
                 + " is missing, and that blocks every Chocolatey upgrade. Install it as a record only (elevated:"
                 + $" choco install {dependency.Groups[1].Value} --skip-powershell -y) or remove the package that needs it.";

        if (exit == 1619 || lines.Any(l => l.Contains("MSI could not be found", StringComparison.OrdinalIgnoreCase)))
            return head + " The package's install script could not open its own installer: the Chocolatey"
                 + " package is broken. If the app is already current, record it with --skip-powershell;"
                 + " otherwise wait for a fixed package.";

        return head + @" See C:\ProgramData\chocolatey\logs\chocolatey.log for details.";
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
