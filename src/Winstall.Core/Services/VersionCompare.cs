using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Winstall.Services;

/// <summary>Decides whether one version string is newer than another.
///
/// winget hands us a verdict ("these packages have upgrades available"), but Chocolatey, Homebrew
/// and APT only report raw version strings, so something has to decide. Version strings in the wild
/// are not <see cref="Version"/>-parseable: <c>v1.2</c>, <c>2.0-beta3</c>, <c>1.2.3.4.5</c>,
/// <c>25.01</c>, <c>1.0.0+build7</c>. So we normalize to the leading numeric run, pad to four
/// components, and compare those.
///
/// Modelled on PatchMyPC Home Updater's VersionHelper, with its fail-safe directions kept - unknown
/// on either side means "no update to show" (never nag about something we cannot see), and a pair we
/// cannot parse means "show the update" (let the user decide rather than silently hide one) - but
/// three of its behaviours deliberately changed:
///
/// <list type="bullet">
/// <item>A single-component version (<c>"5"</c>) parses. PMPC's regex required a dot, so <c>"5"</c>
/// fell into its catch-all and reported outdated forever.</item>
/// <item>More than four components truncates instead of throwing (PMPC's pad computed a negative
/// repeat count, which threw and reported outdated).</item>
/// <item>Two textually identical strings are up to date even if unparseable. PMPC would report such
/// an app outdated on every scan.</item>
/// </list>
///
/// Known and intentional caveat: comparison is component-wise, not chronological, so date-style
/// versions behave arithmetically - <c>25.01</c> and <c>25.1</c> are the same version, and
/// <c>25.9</c> is older than <c>25.10</c> (which is right for dates and for semver alike, but only
/// by luck of the numbering). Nothing here understands pre-release ordering: <c>2.0-beta</c> and
/// <c>2.0</c> both normalize to <c>2.0.0.0</c>, so a beta is never offered an upgrade to its own
/// release. That is the conservative direction.</summary>
public static class VersionCompare
{
    /// <summary>The leading numeric run: digits, optionally dot-separated. Anchored at the first
    /// digit so a <c>v</c> prefix, a vendor name or build metadata around it is ignored.</summary>
    private static readonly Regex NumericRun = new(@"\d+(?:\.\d+)*", RegexOptions.Compiled);

    private const int Components = 4;

    /// <summary>True when <paramref name="available"/> is a newer version than
    /// <paramref name="installed"/> - i.e. when an update should be offered.</summary>
    public static bool IsNewer(string? available, string? installed)
    {
        if (string.IsNullOrWhiteSpace(available) || string.IsNullOrWhiteSpace(installed)) return false;
        if (string.Equals(available.Trim(), installed.Trim(), StringComparison.OrdinalIgnoreCase)) return false;

        var a = TryNormalize(available);
        var i = TryNormalize(installed);

        // They differ textually but we cannot read them as numbers. Surfacing an update the user can
        // ignore beats hiding one they needed.
        if (a is null || i is null) return true;

        return a > i;
    }

    /// <summary>-1 / 0 / +1 comparing <paramref name="left"/> to <paramref name="right"/>. Anything
    /// unparseable compares equal, so callers that sort don't get an exception; use
    /// <see cref="IsNewer"/> for the update decision, which has the fail-safe directions.</summary>
    public static int Compare(string? left, string? right)
    {
        var l = TryNormalize(left);
        var r = TryNormalize(right);
        if (l is null || r is null) return 0;
        return l.CompareTo(r);
    }

    /// <summary>The leading numeric run of a version string, padded to four components, or
    /// <c>null</c> when there is no numeric run at all. Pure + static for unit testing.</summary>
    public static Version? TryNormalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var match = NumericRun.Match(raw);
        if (!match.Success) return null;

        var parts = match.Value.Split('.')
                         .Take(Components)   // 1.2.3.4.5 -> 1.2.3.4; Version holds no more
                         .ToList();

        var numbers = new int[Components];
        for (var i = 0; i < parts.Count; i++)
        {
            // A component wider than int (a 12-digit build stamp) is not something we can compare.
            if (!int.TryParse(parts[i], out var n) || n < 0) return null;
            numbers[i] = n;
        }

        return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
    }
}
