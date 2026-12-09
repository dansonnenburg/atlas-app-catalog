using System.Diagnostics;
using Winstall.Models;

namespace Winstall.Services;

/// <summary>Live package search over winget's sources (the winget community repo and the MS Store)
/// for the standalone App Catalog mini-store. Shells `winget search` per source and parses its
/// fixed-width table by the header column offsets - winget has no stable machine-readable search
/// output, so the header positions of Id/Version/Match are used to slice each row (the documented
/// winget-table technique). The parser is a pure static method so it is unit-tested against canned
/// output with no winget present. Reusable by a future in-console browse page.</summary>
public sealed class PackageSearchService
{
    /// <summary>winget source ids this service queries. The MS Store rides on winget's `msstore`
    /// source, so a single tool covers both.</summary>
    public static readonly IReadOnlyList<string> Sources = new[] { "winget", "msstore" };

    /// <summary>Searches every source and returns the merged, de-duplicated results (dedupe is by
    /// id+source, so the same app offered by both winget and the Store stays as two choices - the
    /// user picks which source to install from).</summary>
    public async Task<IReadOnlyList<PackageSearchResult>> SearchAsync(
        string query, IEnumerable<string>? sources = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<PackageSearchResult>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var merged = new List<PackageSearchResult>();
        foreach (var source in (sources ?? Sources))
        {
            var (ok, output) = await RunSearchAsync(query, source, ct);
            if (!ok) continue;
            foreach (var r in ParseWingetTable(output, source))
            {
                if (seen.Add($"{r.Source}{r.Id}")) merged.Add(r);
            }
        }
        return merged;
    }

    private static async Task<(bool Ok, string Output)> RunSearchAsync(string query, string source, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("winget")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[]
        {
            "search", "--query", query, "--source", source,
            "--accept-source-agreements", "--disable-interactivity",
        })
        {
            psi.ArgumentList.Add(a);
        }

        Process proc;
        try { proc = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start returned null."); }
        catch { return (false, ""); } // winget missing / not on PATH - caller skips this source

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        _ = proc.StandardError.ReadToEndAsync(ct); // drained, ignored
        try { await proc.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch { } throw; }

        // winget exits non-zero when nothing matched; that's an empty result, not a failure.
        return (true, await stdoutTask);
    }

    /// <summary>Parses a `winget search --source &lt;source&gt;` table into results. winget pads
    /// columns to the widest value and left-aligns the header tokens at the same offsets, so the
    /// header positions of "Id"/"Version"/"Match"(or "Source") are the column boundaries. Rows are
    /// sliced on those offsets; the queried <paramref name="source"/> is stamped on each result
    /// (the single-source table omits the Source column).</summary>
    public static IReadOnlyList<PackageSearchResult> ParseWingetTable(string output, string source)
    {
        var results = new List<PackageSearchResult>();
        if (string.IsNullOrWhiteSpace(output)) return results;

        var lines = output.Replace("\r", "").Split('\n');

        int headerIdx = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Contains("Name", StringComparison.Ordinal)
                && l.Contains("Id", StringComparison.Ordinal)
                && l.Contains("Version", StringComparison.Ordinal))
            {
                headerIdx = i;
                break;
            }
        }
        if (headerIdx < 0) return results; // no table (e.g. "No package found") -> empty

        var header = lines[headerIdx];
        int idStart = header.IndexOf("Id", StringComparison.Ordinal);
        int verStart = header.IndexOf("Version", StringComparison.Ordinal);
        if (idStart < 0 || verStart <= idStart) return results;

        // The Version column ends where the next column begins, if any. `winget list` adds an
        // "Available" column (and "Source") after Version; `winget search` adds "Match"/"Source".
        int tailStart = -1;
        foreach (var token in new[] { "Available", "Match", "Source" })
        {
            var idx = header.IndexOf(token, StringComparison.Ordinal);
            if (idx > verStart && (tailStart < 0 || idx < tailStart)) tailStart = idx;
        }

        for (int i = headerIdx + 1; i < lines.Length; i++)
        {
            var row = lines[i];
            if (string.IsNullOrWhiteSpace(row) || IsSeparator(row)) continue;
            if (row.Length <= idStart) continue; // too short to carry an id

            var name = Slice(row, 0, idStart).Trim();
            var id = Slice(row, idStart, verStart).Trim();
            var version = (tailStart > verStart ? Slice(row, verStart, tailStart) : SliceFrom(row, verStart)).Trim();

            if (name.Length == 0 || id.Length == 0) continue;
            results.Add(new PackageSearchResult(id, name, version, source));
        }
        return results;
    }

    /// <summary>Parses `winget list` output keeping the display NAME and the row's own SOURCE,
    /// which <see cref="ParseInstalled"/> throws away and <see cref="ParseWingetTable"/> overwrites
    /// with the caller's source string.
    ///
    /// Both of those matter to a caller that wants to SHOW what is installed rather than merely
    /// badge a known id: without the name there is nothing to label a row with, and without the real
    /// source an install/upgrade cannot be routed back to the right manager - a Store-sourced app
    /// like VLC's `XPDM1ZW6815MQM` is not actionable through the winget source.
    ///
    /// Rows with a BLANK Source are dropped: `winget list` also reports everything in the uninstall
    /// registry, and an entry no manager claims cannot be installed, upgraded or uninstalled through
    /// one. On a typical box that is the majority of rows.</summary>
    public static IReadOnlyList<PackageSearchResult> ParseInstalledDetailed(string output)
    {
        var results = new List<PackageSearchResult>();
        if (string.IsNullOrWhiteSpace(output)) return results;

        var lines = output.Replace("\r", "").Split('\n');

        int headerIdx = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Contains("Name", StringComparison.Ordinal)
                && l.Contains("Id", StringComparison.Ordinal)
                && l.Contains("Version", StringComparison.Ordinal)
                && l.Contains("Source", StringComparison.Ordinal))
            {
                headerIdx = i;
                break;
            }
        }
        if (headerIdx < 0) return results; // no Source column -> nothing we can route

        var header = lines[headerIdx];
        int idStart = header.IndexOf("Id", StringComparison.Ordinal);
        int verStart = header.IndexOf("Version", StringComparison.Ordinal);
        int srcStart = header.IndexOf("Source", StringComparison.Ordinal);
        if (idStart < 0 || verStart <= idStart || srcStart <= verStart) return results;

        // Version ends at "Available" when winget printed one, otherwise at Source.
        var availIdx = header.IndexOf("Available", StringComparison.Ordinal);
        int verEnd = availIdx > verStart && availIdx < srcStart ? availIdx : srcStart;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = headerIdx + 1; i < lines.Length; i++)
        {
            var row = lines[i];
            if (string.IsNullOrWhiteSpace(row) || IsSeparator(row)) continue;
            if (row.Length <= idStart) continue;

            var source = SliceFrom(row, srcStart).Trim();
            if (source.Length == 0) continue;           // registry-only: not manageable

            var name = Slice(row, 0, idStart).Trim();
            var id = Slice(row, idStart, verStart).Trim();
            var version = Slice(row, verStart, verEnd).Trim();

            if (name.Length == 0 || id.Length == 0) continue;
            if (id.Any(char.IsWhiteSpace)) continue;    // prose/summary lines never have a bare id
            if (!seen.Add(id)) continue;                // same app from two hives

            results.Add(new PackageSearchResult(id, name, version, source));
        }
        return results;
    }

    /// <summary>Parses `winget list` output into an id -&gt; installed-version map (case-insensitive
    /// ids). Used to flag which catalog apps are already installed. Reuses the same header-offset
    /// table parse; the "Available" column boundary keeps the version clean.</summary>
    public static IReadOnlyDictionary<string, string> ParseInstalled(string output)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ParseWingetTable(output, "installed"))
        {
            if (!string.IsNullOrWhiteSpace(r.Id)) map[r.Id] = r.Version;
        }
        return map;
    }

    /// <summary>Parses `winget upgrade` output into the apps that have a newer version available.
    /// Unlike <see cref="ParseInstalled"/>, this keeps BOTH the installed Version and the Available
    /// version, slicing on the Name/Id/Version/Available/Source header offsets. Only genuine updates
    /// are returned: a row is dropped when Available is blank, "Unknown", or equal to the installed
    /// version, and the repeated second-table header / "N upgrades available." summary lines are
    /// skipped (an id never contains whitespace, which filters the prose lines).</summary>
    public static IReadOnlyList<PackageUpgrade> ParseUpgrades(string output)
    {
        var result = new List<PackageUpgrade>();
        if (string.IsNullOrWhiteSpace(output)) return result;

        var lines = output.Replace("\r", "").Split('\n');

        int headerIdx = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Contains("Name", StringComparison.Ordinal)
                && l.Contains("Id", StringComparison.Ordinal)
                && l.Contains("Version", StringComparison.Ordinal)
                && l.Contains("Available", StringComparison.Ordinal))
            {
                headerIdx = i;
                break;
            }
        }
        if (headerIdx < 0) return result;

        var header = lines[headerIdx];
        int idStart = header.IndexOf("Id", StringComparison.Ordinal);
        int verStart = header.IndexOf("Version", StringComparison.Ordinal);
        int availStart = header.IndexOf("Available", StringComparison.Ordinal);
        int srcStart = header.IndexOf("Source", StringComparison.Ordinal);
        if (idStart < 0 || verStart <= idStart || availStart <= verStart) return result;

        for (int i = headerIdx + 1; i < lines.Length; i++)
        {
            var row = lines[i];
            if (string.IsNullOrWhiteSpace(row) || IsSeparator(row)) continue;
            if (row.Length <= idStart) continue;

            var name = Slice(row, 0, idStart).Trim();
            var id = Slice(row, idStart, verStart).Trim();
            var installed = Slice(row, verStart, availStart).Trim();
            var available = (srcStart > availStart ? Slice(row, availStart, srcStart) : SliceFrom(row, availStart)).Trim();
            var src = srcStart > availStart ? SliceFrom(row, srcStart).Trim() : "winget";

            // An id is a single token - this rejects the repeated header ("Id") only if offsets drift,
            // the separator, and the "N upgrades available." / explicit-targeting prose lines.
            if (id.Length == 0 || id.Any(char.IsWhiteSpace)) continue;
            if (name.Length == 0 || available.Length == 0) continue;
            if (available.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) continue;
            if (available.Equals(installed, StringComparison.OrdinalIgnoreCase)) continue;

            result.Add(new PackageUpgrade(id, name, installed, available, src.Length == 0 ? "winget" : src));
        }

        return result;
    }

    private static bool IsSeparator(string line)
    {
        var t = line.Trim();
        return t.Length > 0 && t.All(c => c == '-');
    }

    private static string Slice(string s, int start, int end)
    {
        if (start >= s.Length) return "";
        end = Math.Min(end, s.Length);
        return end <= start ? "" : s.Substring(start, end - start);
    }

    private static string SliceFrom(string s, int start) => start >= s.Length ? "" : s.Substring(start);
}
