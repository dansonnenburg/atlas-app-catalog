using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atlas;

/// <summary>The JSON shape of a catalog file: a version stamp plus the apps. The stamp exists so a
/// future format change can be migrated rather than guessed at.</summary>
public sealed class CatalogDocument
{
    /// <summary>Format version. 1 is the only version so far.</summary>
    public int Version { get; set; } = CatalogFile.CurrentVersion;

    public List<CuratedAppDto> Apps { get; set; } = new();
}

/// <summary>A catalog row as it appears on disk. Deliberately all-nullable and mutable rather than
/// reusing the <see cref="CuratedApp"/> record: a hand-edited file will have missing fields and
/// typos, and this way a bad row is skipped instead of failing the whole load.</summary>
public sealed class CuratedAppDto
{
    public string? WingetId { get; set; }
    public string? DisplayName { get; set; }
    public string? Category { get; set; }
    public string? Glyph { get; set; }
    public string? IconKey { get; set; }
    public string? Source { get; set; }
    public string? Vendor { get; set; }
    public string? AboutUrl { get; set; }

    /// <summary>Held at its installed version by default. Nullable so an older hand-edited
    /// file, which has no such field, simply means "not pinned" rather than failing the row.</summary>
    public bool? Pinned { get; set; }

    /// <summary>Drop this app from the catalog. Only meaningful in a customization file, where a
    /// row names an app Atlas ships and says what to do with it; in a plain catalog.json a row IS
    /// the app, so there is nothing to remove it from and the flag is ignored.</summary>
    public bool? Remove { get; set; }

    /// <summary>Overlay this row onto an app the catalog already has: only the fields PRESENT here
    /// change, everything else is inherited. Field-level rather than whole-row replacement because
    /// a row that only renames an app must not also clear its icon, its category and its hold -
    /// the common edit is one field, and the surprising outcome is the rest silently resetting.
    ///
    /// Empty string is treated as absent, so "glyph": "" cannot blank a tile by accident. Clearing
    /// a field deliberately is the one thing this cannot express; remove the app and add it back.</summary>
    public CuratedApp ApplyTo(CuratedApp app) => app with
    {
        DisplayName = Or(DisplayName, app.DisplayName),
        Category = Or(Category, app.Category),
        Glyph = Or(Glyph, app.Glyph),
        IconKey = Or(IconKey, app.IconKey),
        Source = Or(Source, app.Source),
        Vendor = Or(Vendor, app.Vendor),
        AboutUrl = Or(AboutUrl, app.AboutUrl),
        Pinned = Pinned ?? app.Pinned,
    };

    private static string Or(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    /// <summary>A row is usable if it has an id to install and a name to show. Everything else has a
    /// sensible default.</summary>
    public CuratedApp? ToApp()
    {
        if (string.IsNullOrWhiteSpace(WingetId) || string.IsNullOrWhiteSpace(DisplayName))
            return null;

        return new CuratedApp(
            WingetId.Trim(),
            DisplayName.Trim(),
            string.IsNullOrWhiteSpace(Category) ? "Other" : Category.Trim(),
            Glyph ?? "",
            IconKey ?? "",
            string.IsNullOrWhiteSpace(Source) ? "winget" : Source.Trim(),
            Vendor ?? "",
            AboutUrl ?? "",
            Pinned ?? false);
    }

    /// <summary>Empty optional fields become null so they are omitted from the file entirely - the
    /// starter catalog should read as a short list of apps, not a wall of empty strings.</summary>
    public static CuratedAppDto From(CuratedApp a) => new()
    {
        WingetId = a.WingetId,
        DisplayName = a.DisplayName,
        Category = a.Category,
        Glyph = NullIfEmpty(a.Glyph),
        IconKey = NullIfEmpty(a.IconKey),
        Source = a.Source,
        Vendor = NullIfEmpty(a.Vendor),
        AboutUrl = NullIfEmpty(a.AboutUrl),
        // Only written when true, so the file stays readable and an unpinned app has no noise.
        Pinned = a.Pinned ? true : null,
    };

    private static string? NullIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;
}

/// <summary>What came back from reading a catalog file.</summary>
/// <param name="Apps">The usable rows, in file order.</param>
/// <param name="Version">The file's format version.</param>
/// <param name="Error">Why the file could not be used at all; null on success.</param>
/// <param name="SkippedRows">Rows dropped for want of an id or a name.</param>
public sealed record CatalogParseResult(
    IReadOnlyList<CuratedApp> Apps, int Version, string? Error, int SkippedRows)
{
    public bool Ok => Error is null;

    public static CatalogParseResult Failed(string error) =>
        new(Array.Empty<CuratedApp>(), 0, error, 0);
}

/// <summary>Reads and writes the catalog JSON. Parsing is a pure static so it can be tested without
/// touching a disk, matching how the Winstall engine keeps its parsers testable.</summary>
public static class CatalogFile
{
    public const int CurrentVersion = 1;

    /// <summary>The file name Atlas looks for under %APPDATA%\Atlas.</summary>
    public const string FileName = "catalog.json";

    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Note: the emoji glyphs are written as escaped surrogate pairs. Both stock encoders escape
        // astral-plane characters (UnicodeRanges.All stops at the BMP), and it is not worth a custom
        // encoder: the escapes are valid JSON, round-trip exactly, and an emoji typed straight into
        // the file by hand parses fine.
    };

    /// <summary>Parse a catalog file's contents. Unknown fields are ignored and comments are allowed,
    /// so the file stays hand-editable; an unreadable file reports an error rather than throwing, and
    /// the caller keeps whatever catalog it already had.</summary>
    public static CatalogParseResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return CatalogParseResult.Failed("The catalog file is empty.");

        CatalogDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<CatalogDocument>(json, Options);
        }
        catch (JsonException ex)
        {
            return CatalogParseResult.Failed($"The catalog file isn't valid JSON: {ex.Message}");
        }

        if (doc is null)
            return CatalogParseResult.Failed("The catalog file is empty.");

        if (doc.Version > CurrentVersion)
            return CatalogParseResult.Failed(
                $"The catalog file is version {doc.Version}, but this build of Atlas only understands {CurrentVersion}.");

        var apps = new List<CuratedApp>();
        var skipped = 0;
        foreach (var row in doc.Apps)
        {
            var app = row?.ToApp();
            if (app is null) skipped++;
            else apps.Add(app);
        }

        // A file that parses but yields nothing usable is a mistake, not an intentionally empty
        // catalog - better to keep the built-in list and say so.
        if (apps.Count == 0)
            return CatalogParseResult.Failed("The catalog file has no usable apps.");

        return new CatalogParseResult(apps, doc.Version == 0 ? CurrentVersion : doc.Version, null, skipped);
    }

    /// <summary>Render a catalog back to JSON - used to write the starter file.</summary>
    public static string Serialize(IReadOnlyList<CuratedApp> apps) =>
        JsonSerializer.Serialize(
            new CatalogDocument { Version = CurrentVersion, Apps = apps.Select(CuratedAppDto.From).ToList() },
            Options);
}
