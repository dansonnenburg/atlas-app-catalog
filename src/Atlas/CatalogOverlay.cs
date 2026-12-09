using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Atlas;

/// <summary>What a customization file did to the catalog, for the status line.</summary>
/// <param name="Added">Rows whose id was not in the base list, appended.</param>
/// <param name="Overridden">Rows that replaced a base entry, in place.</param>
/// <param name="Removed">Base entries dropped by a <c>"remove": true</c> row.</param>
/// <param name="Skipped">Rows with no id, or a new app with no name.</param>
public sealed record CatalogOverlayStats(int Added, int Overridden, int Removed, int Skipped)
{
    public static readonly CatalogOverlayStats None = new(0, 0, 0, 0);

    public bool Changed => Added > 0 || Overridden > 0 || Removed > 0;

    /// <summary>A short human summary, or null when the file changed nothing worth reporting.</summary>
    public string? Describe()
    {
        if (!Changed) return null;
        var parts = new List<string>();
        if (Added > 0) parts.Add($"{Added} added");
        if (Overridden > 0) parts.Add($"{Overridden} changed");
        if (Removed > 0) parts.Add($"{Removed} removed");
        return string.Join(", ", parts);
    }
}

/// <summary>What came back from reading a customization file.</summary>
public sealed record CatalogOverlayParseResult(
    IReadOnlyList<CuratedAppDto> Rows, string? Error)
{
    public bool Ok => Error is null;

    public static CatalogOverlayParseResult Failed(string error) =>
        new(Array.Empty<CuratedAppDto>(), error);
}

/// <summary>The customization layer: <c>%APPDATA%\Atlas\catalog.custom.json</c>, applied OVER
/// whatever base catalog loaded (the built-in starter set, or a catalog.json that replaced it).
///
/// Why a second file rather than editing the first. A catalog.json is written once and then owned
/// by the user, so an app added to a later build never reaches a machine that already has one -
/// the trap that made a catalog change invisible on the dev machine, and the reason
/// <see cref="PinMigration.DefaultPinnedIds"/> has to read the compiled list as well. An overlay
/// inverts that: Atlas keeps shipping its own list, the user's file says only what is DIFFERENT,
/// and both move forward independently.
///
/// Three verbs, all keyed on the winget id, matched case-insensitively:
/// <list type="bullet">
/// <item>an id the base list does not have is ADDED, at the end of its category;</item>
/// <item>an id it does have is OVERRIDDEN field by field - only the fields present in the row
/// change, so renaming an app does not also clear its icon;</item>
/// <item><c>"remove": true</c> DROPS the base entry, which is how the shipped list gets curated
/// down as well as up.</item>
/// </list>
/// Removing an id that is not there is not an error - a customization file is allowed to outlive
/// the app it was written for.</summary>
public static class CatalogOverlay
{
    /// <summary>The file name Atlas looks for under %APPDATA%\Atlas.</summary>
    public const string FileName = "catalog.custom.json";

    /// <summary>Parse a customization file. Unlike <see cref="CatalogFile.Parse"/>, an EMPTY app
    /// list is valid rather than a mistake: that is exactly what the starter template is, and an
    /// overlay that adds nothing is a legitimate state to leave the file in.</summary>
    public static CatalogOverlayParseResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return CatalogOverlayParseResult.Failed($"{FileName} is empty.");

        CatalogDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<CatalogDocument>(json, CatalogFile.Options);
        }
        catch (JsonException ex)
        {
            return CatalogOverlayParseResult.Failed($"{FileName} isn't valid JSON: {ex.Message}");
        }

        if (doc is null)
            return CatalogOverlayParseResult.Failed($"{FileName} is empty.");

        if (doc.Version > CatalogFile.CurrentVersion)
            return CatalogOverlayParseResult.Failed(
                $"{FileName} is version {doc.Version}, but this build of Atlas only understands {CatalogFile.CurrentVersion}.");

        return new CatalogOverlayParseResult(doc.Apps.Where(r => r is not null).ToList(), null);
    }

    /// <summary>Apply the rows to a base catalog, returning the merged list. Pure: the base list is
    /// not modified, so a caller can keep it to fall back on.</summary>
    public static (IReadOnlyList<CuratedApp> Apps, CatalogOverlayStats Stats) Apply(
        IReadOnlyList<CuratedApp> baseApps, IReadOnlyList<CuratedAppDto> rows)
    {
        var merged = baseApps.ToList();
        int added = 0, overridden = 0, removed = 0, skipped = 0;

        foreach (var row in rows)
        {
            var id = row.WingetId?.Trim();
            if (string.IsNullOrWhiteSpace(id)) { skipped++; continue; }

            var at = merged.FindIndex(a => string.Equals(a.WingetId, id, StringComparison.OrdinalIgnoreCase));

            if (row.Remove == true)
            {
                if (at >= 0) { merged.RemoveAt(at); removed++; }
                continue;   // removing an id that was never there is a no-op, not an error
            }

            if (at >= 0)
            {
                merged[at] = row.ApplyTo(merged[at]);
                overridden++;
                continue;
            }

            // A brand-new app still needs a name - there is nothing to inherit one from.
            var fresh = row.ToApp();
            if (fresh is null) { skipped++; continue; }
            merged.Add(fresh);
            added++;
        }

        return (merged, new CatalogOverlayStats(added, overridden, removed, skipped));
    }

    /// <summary>The commented, empty file written on first run. Its job is to make the format
    /// discoverable without anyone having to read the README, so it carries the schema in comments
    /// rather than a working example that would silently add an app nobody asked for.</summary>
    public static string Template() =>
        """
        {
          // Atlas customization file. Your apps, layered over the catalog Atlas ships with.
          //
          // Matched on "wingetId", case-insensitively:
          //   - an id Atlas does not ship  -> added ("displayName" required)
          //   - an id Atlas does ship      -> only the fields you list here are changed
          //   - "remove": true             -> dropped from the catalog
          //
          // Atlas never writes to this file, so it survives every upgrade.
          // Reload it from the Catalog button in the toolbar; no restart needed.
          "version": 1,
          "apps": [
            // {
            //   "wingetId": "LightBurnSoftware.LightBurn",
            //   "displayName": "LightBurn",
            //   "category": "Maker & creative",
            //   "glyph": "*",
            //   "pinned": true          // held: still badges an update, never installs one on its own
            // },
            // { "wingetId": "Spotify.Spotify", "remove": true }
          ]
        }
        """;
}
