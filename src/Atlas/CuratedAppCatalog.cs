using Winstall.Models;

namespace Atlas;

/// <summary>One catalog app: a verified winget id plus presentation. <see cref="Source"/> is the
/// winget source ("winget"/"msstore"). <see cref="IconKey"/> names the bundled official icon
/// (<c>Assets/icons/&lt;IconKey&gt;.png</c>); empty means "no bundled art - fall back to the
/// emoji <see cref="Glyph"/>".</summary>
/// <param name="Pinned">Ships this app HELD by default: never updated automatically, but still
/// badged. Catalog-level because it is a property of the app, not of one machine - so it reaches
/// every device through the normal catalog, and a one-time migration seeds it into the settings
/// of machines that already have a settings file. The user can always unpin.</param>
public sealed record CuratedApp(
    string WingetId, string DisplayName, string Category, string Glyph, string IconKey = "", string Source = "winget",
    string Vendor = "", string AboutUrl = "", bool Pinned = false);

/// <summary>The STARTER catalog shown before any search: a small, deliberately unopinionated set
/// of common Windows apps mapped to VERIFIED winget ids (each confirmed with
/// `winget show --id &lt;id&gt; --exact` - ids are never guessed). Authored in category order
/// (GroupBy preserves it).
///
/// Kept short on purpose. This list is what a stranger sees on first run, so it carries no
/// personal picks and nothing held; a real catalog is one person's choices, and those belong in
/// their %APPDATA%\Atlas\catalog.custom.json, not compiled into the build. Add an app here only
/// when it would belong on almost anyone's machine - everything else is a customization.
///
/// Deliberately omitted: anything with no winget package, year-pinned packages where no single id
/// is right (Trimble.SketchUp.&lt;year&gt;), runtimes / redistributables / drivers / SDK components,
/// individual games as opposed to their launchers, and VS Code extension packages.
///
/// The <see cref="CuratedApp.IconKey"/> values point at the bundled official-icon pack under
/// Assets/icons. Apps with no bundled art intentionally fall back to their emoji glyph.
///
/// At runtime this is the BASE layer: <see cref="Load"/> applies
/// %APPDATA%\Atlas\catalog.custom.json over it (add / override / remove), and an existing
/// catalog.json replaces it outright. Adding an app therefore needs no rebuild and no MSI
/// release. See <see cref="CatalogStore"/> and <see cref="CatalogOverlay"/>.</summary>
public static class CuratedAppCatalog
{
    /// <summary>The list compiled into this build. Used when there's no catalog file, and as the
    /// fallback whenever one can't be read - so a typo in a hand-edited file never leaves the user
    /// staring at an empty catalog. Also the content of the starter file written on first run.</summary>
    public static readonly IReadOnlyList<CuratedApp> Builtin = new List<CuratedApp>
    {
        // Browsers
        new("Brave.Brave", "Brave", "Browsers", "\U0001F981", "brave"),
        new("Mozilla.Firefox", "Firefox", "Browsers", "\U0001F98A", "firefox"),
        new("Google.Chrome", "Google Chrome", "Browsers", "🌍"),

        // Communication
        new("Discord.Discord", "Discord", "Communication", "\U0001F4AC", "discord"),
        new("Mozilla.Thunderbird", "Thunderbird", "Communication", "\U0001F4E7", "thunderbird"),

        // Media
        new("VideoLAN.VLC", "VLC media player", "Media", "\U0001F3AC", "vlc"),
        new("OBSProject.OBSStudio", "OBS Studio", "Media", "\U0001F3A5", "obs-studio"),
        new("HandBrake.HandBrake", "HandBrake", "Media", "\U0001F39E", "handbrake"),
        new("Spotify.Spotify", "Spotify", "Media", "\U0001F3B5", "spotify"),

        // Office & productivity
        new("TheDocumentFoundation.LibreOffice", "LibreOffice", "Office & productivity", "\U0001F4C4", "libreoffice"),
        new("Obsidian.Obsidian", "Obsidian", "Office & productivity", "\U0001FAA8", "obsidian"),
        new("calibre.calibre", "Calibre", "Office & productivity", "\U0001F4DA", "calibre"),

        // Security
        new("KeePassXCTeam.KeePassXC", "KeePassXC", "Security", "\U0001F510", "keepassxc"),
        new("IDRIX.VeraCrypt", "VeraCrypt", "Security", "\U0001F512", "veracrypt"),

        // Developer
        new("Microsoft.VisualStudioCode", "Visual Studio Code", "Developer", "\U0001F4BB", "visual-studio-code"),
        new("Git.Git", "Git", "Developer", "\U0001F500", "git"),
        new("Microsoft.PowerShell", "PowerShell", "Developer", "\U0001F537", "powershell"),
        new("Microsoft.WindowsTerminal", "Windows Terminal", "Developer", "⌨", "windows-terminal"),
        new("Microsoft.PowerToys", "PowerToys", "Developer", "\U0001F6E0", "powertoys"),
        new("Python.Python.3.12", "Python 3.12", "Developer", "\U0001F40D", "python"),

        // Utilities
        new("7zip.7zip", "7-Zip", "Utilities", "\U0001F5C2", "7zip"),
        new("Syncthing.Syncthing", "Syncthing", "Utilities", "\U0001F504", "syncthing"),

        // Maker & creative
        new("GIMP.GIMP", "GIMP", "Maker & creative", "\U0001F58C", "gimp"),
        new("Inkscape.Inkscape", "Inkscape", "Maker & creative", "✒", "inkscape"),

        // Gaming
        new("Valve.Steam", "Steam", "Gaming", "\U0001F3AF", "steam"),
    };

    private static IReadOnlyList<CuratedApp> _all = Builtin;
    private static IReadOnlyDictionary<string, CuratedApp> _byId = IndexById(Builtin);
    private static IReadOnlyDictionary<string, string> _iconKeys = IndexIcons(Builtin);

    /// <summary>The catalog in use: the file's apps when one loaded, else <see cref="Builtin"/>.</summary>
    public static IReadOnlyList<CuratedApp> All => _all;

    /// <summary>Where <see cref="All"/> came from, and what to tell the user about it.</summary>
    public static CatalogLoadResult? LastLoad { get; private set; }

    /// <summary>Load (or reload) the catalog from disk. Returns what happened so the caller can
    /// surface a warning; the catalog is left usable either way.</summary>
    public static CatalogLoadResult Load(CatalogStore? store = null)
    {
        var result = (store ?? new CatalogStore()).Load();
        Apply(result.Apps);
        LastLoad = result;
        return result;
    }

    /// <summary>Swap in a catalog directly. Exposed for tests and for callers that have already
    /// parsed a file; <see cref="Load"/> is the normal path.</summary>
    public static void Apply(IReadOnlyList<CuratedApp> apps)
    {
        // Last one wins per id: a hand-edited file may well repeat an app.
        _all = apps;
        _byId = IndexById(apps);
        _iconKeys = IndexIcons(apps);
    }

    /// <summary>Restore the compiled-in list (used to isolate tests from each other).</summary>
    public static void ResetToBuiltin()
    {
        Apply(Builtin);
        LastLoad = null;
    }

    /// <summary>The catalog entry for a winget id, or null when the id isn't one of ours. Lets any
    /// tile - curated grid or live search hit - recover the curated category, vendor and link.</summary>
    public static CuratedApp? ByWingetId(string? wingetId) =>
        string.IsNullOrEmpty(wingetId) ? null : _byId.GetValueOrDefault(wingetId);

    /// <summary>The category names in display order (first appearance in <see cref="All"/>).</summary>
    public static IReadOnlyList<string> Categories =>
        All.Select(a => a.Category).Distinct().ToList();

    private static IReadOnlyDictionary<string, CuratedApp> IndexById(IReadOnlyList<CuratedApp> apps) =>
        apps.GroupBy(a => a.WingetId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, string> IndexIcons(IReadOnlyList<CuratedApp> apps) =>
        apps.Where(a => !string.IsNullOrEmpty(a.IconKey))
            .GroupBy(a => a.WingetId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().IconKey, StringComparer.OrdinalIgnoreCase);

    /// <summary>Projects one curated app to a <see cref="PackageSearchResult"/> so it installs through
    /// the same path as a live-search hit. Version is blank (winget resolves the newest at install)
    /// and the glyph is carried for the tile. Publisher carries the real vendor: the tile recovers the
    /// category from the catalog by id, so it no longer has to ride in the Publisher field.</summary>
    public static PackageSearchResult ToResult(CuratedApp a) =>
        new(a.WingetId, a.DisplayName, "", a.Source, string.IsNullOrWhiteSpace(a.Vendor) ? null : a.Vendor, a.Glyph);

    public static IReadOnlyList<PackageSearchResult> AsResults() => All.Select(ToResult).ToList();

    /// <summary>Winget id -&gt; bundled icon key, for apps that ship official art. Lets any tile
    /// (curated grid or live search) resolve its icon by id. Apps without art are simply absent.</summary>
    public static IReadOnlyDictionary<string, string> IconKeysById => _iconKeys;
}
