using System;
using System.Collections.Generic;
using System.IO;

namespace Atlas;

/// <summary>Where the catalog came from, for the status line.</summary>
public enum CatalogOrigin
{
    /// <summary>The list compiled into this build.</summary>
    Builtin,

    /// <summary>A catalog.json the user can edit.</summary>
    File,
}

/// <summary>The outcome of loading the catalog: the apps, where they came from, and anything the
/// user should know about the file.</summary>
/// <param name="Warning">A problem worth surfacing even though the load succeeded - a malformed file
/// that was ignored in favour of the built-in list, or rows that were skipped.</param>
public sealed record CatalogLoadResult(
    IReadOnlyList<CuratedApp> Apps, CatalogOrigin Origin, string Path, string? Warning);

/// <summary>Loads the editable app catalog from %APPDATA%\Atlas\catalog.json, falling back to the
/// list compiled into the build. Ctor-injectable root so tests never touch the real profile, the
/// same shape as <see cref="AppCatalogSettingsStore"/>.
///
/// On first run the built-in list is written out as a starter file, so "edit the catalog" is
/// discoverable rather than something you have to know the schema for.</summary>
public sealed class CatalogStore
{
    private readonly IReadOnlyList<CuratedApp> _builtin;

    public CatalogStore(string? appDataRoot = null, IReadOnlyList<CuratedApp>? builtin = null)
    {
        _builtin = builtin ?? CuratedAppCatalog.Builtin;
        var root = appDataRoot ?? AppCatalogSettingsStore.DefaultRoot();
        Path = System.IO.Path.Combine(root, CatalogFile.FileName);
    }

    /// <summary>Full path of the catalog file, whether or not it exists.</summary>
    public string Path { get; }

    public bool Exists => File.Exists(Path);

    /// <summary>Read the catalog. Never throws: any problem falls back to the built-in list with a
    /// warning, because a typo in a hand-edited file must not leave the user with no catalog.</summary>
    public CatalogLoadResult Load()
    {
        if (!Exists)
        {
            // Best-effort: a failure to write the starter file is not worth bothering the user about,
            // the built-in list still works.
            var seeded = TryWriteSeed(out var seedError);
            return new CatalogLoadResult(
                _builtin, CatalogOrigin.Builtin, Path,
                seeded || seedError is null ? null : $"Couldn't write a starter catalog: {seedError}");
        }

        string json;
        try
        {
            json = File.ReadAllText(Path);
        }
        catch (Exception ex)
        {
            return new CatalogLoadResult(
                _builtin, CatalogOrigin.Builtin, Path,
                $"Couldn't read {CatalogFile.FileName} ({ex.Message}); using the built-in catalog.");
        }

        var parsed = CatalogFile.Parse(json);
        if (!parsed.Ok)
            return new CatalogLoadResult(
                _builtin, CatalogOrigin.Builtin, Path,
                $"{parsed.Error} Using the built-in catalog.");

        var warning = parsed.SkippedRows > 0
            ? $"Skipped {parsed.SkippedRows} catalog {(parsed.SkippedRows == 1 ? "entry" : "entries")} with no id or name."
            : null;
        return new CatalogLoadResult(parsed.Apps, CatalogOrigin.File, Path, warning);
    }

    /// <summary>Write the built-in list out as a starting point for hand-editing.</summary>
    public bool TryWriteSeed(out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, CatalogFile.Serialize(_builtin));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
