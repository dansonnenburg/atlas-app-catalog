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
/// user should know about the files.</summary>
/// <param name="Apps">The catalog in use, base plus customization.</param>
/// <param name="Origin">Where the BASE list came from, before the overlay.</param>
/// <param name="Path">The catalog.json path, whether or not it exists.</param>
/// <param name="Warning">A problem worth surfacing even though the load succeeded - a malformed
/// file that was ignored, or rows that were skipped.</param>
/// <param name="CustomPath">The customization file's path, whether or not it exists.</param>
/// <param name="Overlay">What the customization file changed.</param>
public sealed record CatalogLoadResult(
    IReadOnlyList<CuratedApp> Apps, CatalogOrigin Origin, string Path, string? Warning,
    string CustomPath = "", CatalogOverlayStats? Overlay = null);

/// <summary>Loads the app catalog in two layers.
///
/// BASE: the list compiled into this build, or %APPDATA%\Atlas\catalog.json when that file exists -
/// a full replacement, the original behaviour, kept so an install that already has one is not
/// disturbed.
///
/// OVERLAY: %APPDATA%\Atlas\catalog.custom.json, applied on top. This is the layer meant for
/// hand-editing, and Atlas never writes to it after creating the empty template, so it survives
/// every upgrade while the shipped list underneath keeps moving. See <see cref="CatalogOverlay"/>.
///
/// Ctor-injectable root so tests never touch the real profile, the same shape as
/// <see cref="AppCatalogSettingsStore"/>.</summary>
public sealed class CatalogStore
{
    private readonly IReadOnlyList<CuratedApp> _builtin;

    public CatalogStore(string? appDataRoot = null, IReadOnlyList<CuratedApp>? builtin = null)
    {
        _builtin = builtin ?? CuratedAppCatalog.Builtin;
        var root = appDataRoot ?? AppCatalogSettingsStore.DefaultRoot();
        Path = System.IO.Path.Combine(root, CatalogFile.FileName);
        CustomPath = System.IO.Path.Combine(root, CatalogOverlay.FileName);
    }

    /// <summary>Full path of the base catalog file, whether or not it exists.</summary>
    public string Path { get; }

    /// <summary>Full path of the customization file, whether or not it exists.</summary>
    public string CustomPath { get; }

    public bool Exists => File.Exists(Path);

    public bool CustomExists => File.Exists(CustomPath);

    /// <summary>Read the catalog. Never throws: any problem falls back to the layer below it with a
    /// warning, because a typo in a hand-edited file must not leave the user with no catalog.</summary>
    public CatalogLoadResult Load()
    {
        var (apps, origin, warning) = LoadBase();

        // Best-effort: a failure to write the template is not worth bothering the user about.
        if (!CustomExists) TryWriteCustomTemplate(out _);

        var (merged, stats, overlayWarning) = ApplyCustom(apps);
        return new CatalogLoadResult(
            merged, origin, Path, Join(warning, overlayWarning), CustomPath, stats);
    }

    private (IReadOnlyList<CuratedApp> Apps, CatalogOrigin Origin, string? Warning) LoadBase()
    {
        if (!Exists) return (_builtin, CatalogOrigin.Builtin, null);

        string json;
        try
        {
            json = File.ReadAllText(Path);
        }
        catch (Exception ex)
        {
            return (_builtin, CatalogOrigin.Builtin,
                $"Couldn't read {CatalogFile.FileName} ({ex.Message}); using the built-in catalog.");
        }

        var parsed = CatalogFile.Parse(json);
        if (!parsed.Ok)
            return (_builtin, CatalogOrigin.Builtin, $"{parsed.Error} Using the built-in catalog.");

        var warning = parsed.SkippedRows > 0
            ? $"Skipped {parsed.SkippedRows} catalog {(parsed.SkippedRows == 1 ? "entry" : "entries")} with no id or name."
            : null;
        return (parsed.Apps, CatalogOrigin.File, warning);
    }

    private (IReadOnlyList<CuratedApp> Apps, CatalogOverlayStats Stats, string? Warning) ApplyCustom(
        IReadOnlyList<CuratedApp> baseApps)
    {
        if (!CustomExists) return (baseApps, CatalogOverlayStats.None, null);

        string json;
        try
        {
            json = File.ReadAllText(CustomPath);
        }
        catch (Exception ex)
        {
            return (baseApps, CatalogOverlayStats.None,
                $"Couldn't read {CatalogOverlay.FileName} ({ex.Message}); ignoring it.");
        }

        var parsed = CatalogOverlay.Parse(json);
        if (!parsed.Ok)
            return (baseApps, CatalogOverlayStats.None, $"{parsed.Error} Ignoring it.");

        var (merged, stats) = CatalogOverlay.Apply(baseApps, parsed.Rows);

        // An overlay that empties the catalog is a mistake, not an instruction: keep the base and
        // say so, the same judgement CatalogFile.Parse makes about an empty catalog.json.
        if (merged.Count == 0)
            return (baseApps, CatalogOverlayStats.None,
                $"{CatalogOverlay.FileName} would leave no apps at all; ignoring it.");

        var warning = stats.Skipped > 0
            ? $"Skipped {stats.Skipped} {CatalogOverlay.FileName} {(stats.Skipped == 1 ? "entry" : "entries")} with no id, or a new app with no name."
            : null;
        return (merged, stats, warning);
    }

    /// <summary>Write the empty, commented customization template, so the format is discoverable
    /// without reading the docs. Only ever called when the file is absent - Atlas must never write
    /// over something the user has edited.</summary>
    public bool TryWriteCustomTemplate(out string? error)
    {
        error = null;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CustomPath)!);
            File.WriteAllText(CustomPath, CatalogOverlay.Template());
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Write the built-in list out as a catalog.json, for someone who would rather edit a
    /// full list than an overlay. Not part of the normal path: Atlas no longer seeds this file,
    /// because a seeded copy stops tracking the shipped catalog the moment it is written.</summary>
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

    private static string? Join(string? a, string? b) =>
        (a, b) switch
        {
            (null or "", null or "") => null,
            (null or "", _) => b,
            (_, null or "") => a,
            _ => $"{a} {b}",
        };
}
