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

/// <summary>The app catalog shown before any search: a curated set of common Windows apps mapped
/// to VERIFIED winget ids (each confirmed with `winget show --id &lt;id&gt; --exact` - ids are never
/// guessed). Authored in category order (GroupBy preserves it).
///
/// Deliberately omitted: anything with no winget package, year-pinned packages where no single id
/// is right (Trimble.SketchUp.&lt;year&gt;), runtimes / redistributables / drivers / SDK components,
/// individual games as opposed to their launchers, and VS Code extension packages.
///
/// The <see cref="CuratedApp.IconKey"/> values point at the bundled official-icon pack under
/// Assets/icons. Apps with no bundled art intentionally fall back to their emoji glyph.
///
/// At runtime this list is only the FALLBACK: <see cref="Load"/> prefers an editable
/// %APPDATA%\Atlas\catalog.json (written from this list on first run), so adding an app no
/// longer needs a rebuild and an MSI release. See <see cref="CatalogStore"/>.</summary>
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
        new("Microsoft.Edge", "Microsoft Edge", "Browsers", "\U0001F310", "microsoft-edge"),
        new("Google.Chrome", "Google Chrome", "Browsers", "🌍"),

        // Communication
        new("Discord.Discord", "Discord", "Communication", "\U0001F4AC", "discord"),
        new("Telegram.TelegramDesktop", "Telegram", "Communication", "✈", "telegram"),
        new("Microsoft.Teams", "Microsoft Teams", "Communication", "\U0001F465", "microsoft-teams"),
        new("Mozilla.Thunderbird", "Thunderbird", "Communication", "\U0001F4E7", "thunderbird"),
        new("Mumble.Mumble.Client", "Mumble", "Communication", "🎧"),

        // Media
        new("VideoLAN.VLC", "VLC media player", "Media", "\U0001F3AC", "vlc"),
        new("OBSProject.OBSStudio", "OBS Studio", "Media", "\U0001F3A5", "obs-studio"),
        new("HandBrake.HandBrake", "HandBrake", "Media", "\U0001F39E", "handbrake"),
        new("Spotify.Spotify", "Spotify", "Media", "\U0001F3B5", "spotify"),
        new("XBMCFoundation.Kodi", "Kodi", "Media", "📺"),
        new("Apple.iTunes", "iTunes", "Media", "🎶"),
        new("Avidemux.Avidemux", "Avidemux", "Media", "✂"),
        new("GuinpinSoft.MakeMKV", "MakeMKV", "Media", "💿"),
        new("ByteDance.CapCut", "CapCut", "Media", "🎬"),

        // Office & productivity
        new("TheDocumentFoundation.LibreOffice", "LibreOffice", "Office & productivity", "\U0001F4C4", "libreoffice"),
        new("Obsidian.Obsidian", "Obsidian", "Office & productivity", "\U0001FAA8", "obsidian"),
        new("calibre.calibre", "Calibre", "Office & productivity", "\U0001F4DA", "calibre"),
        new("GnuCash.GnuCash", "GnuCash", "Office & productivity", "\U0001F4B0"),
        new("PDFsam.PDFsam", "PDFsam Basic", "Office & productivity", "📑"),
        new("OpenAI.ChatGPT", "ChatGPT", "Office & productivity", "💭"),

        // Security
        new("KeePassXCTeam.KeePassXC", "KeePassXC", "Security", "\U0001F510", "keepassxc"),
        new("IDRIX.VeraCrypt", "VeraCrypt", "Security", "\U0001F512", "veracrypt"),
        new("Proton.ProtonVPN", "Proton VPN", "Security", "\U0001F6E1", "proton-vpn"),
        new("Malwarebytes.Malwarebytes", "Malwarebytes", "Security", "🦠"),

        // Developer
        new("Microsoft.VisualStudioCode", "Visual Studio Code", "Developer", "\U0001F4BB", "visual-studio-code"),
        new("Git.Git", "Git", "Developer", "\U0001F500", "git"),
        new("Microsoft.PowerShell", "PowerShell", "Developer", "\U0001F537", "powershell"),
        new("Microsoft.WindowsTerminal", "Windows Terminal", "Developer", "⌨", "windows-terminal"),
        new("Microsoft.PowerToys", "PowerToys", "Developer", "\U0001F6E0", "powertoys"),
        new("GLab.GLab", "GitLab CLI", "Developer", "\U0001F98A", "gitlab"),
        new("PuTTY.PuTTY", "PuTTY", "Developer", "\U0001F50C", "putty"),
        new("Postman.Postman", "Postman", "Developer", "\U0001F4EE", "postman"),
        new("Oracle.MySQLWorkbench", "MySQL Workbench", "Developer", "\U0001F42C", "mysql-workbench"),
        new("Docker.DockerDesktop", "Docker Desktop", "Developer", "\U0001F433", "docker"),
        new("Ollama.Ollama", "Ollama", "Developer", "\U0001F999", "ollama"),
        new("Python.Python.3.12", "Python 3.12", "Developer", "\U0001F40D", "python"),
        new("OpenJS.NodeJS", "Node.js", "Developer", "🟩"),
        new("GitHub.cli", "GitHub CLI", "Developer", "🐙"),
        new("Microsoft.VisualStudio.2022.Community", "Visual Studio 2022 Community", "Developer", "🟪"),
        new("SUSE.RancherDesktop", "Rancher Desktop", "Developer", "🐮"),
        new("Rustlang.Rustup", "Rustup", "Developer", "🦀"),
        new("JRSoftware.InnoSetup", "Inno Setup", "Developer", "📦"),
        new("WerWolv.ImHex", "ImHex", "Developer", "🔍"),
        new("Google.PlatformTools", "Android SDK Platform-Tools", "Developer", "🤖"),

        // Utilities
        new("7zip.7zip", "7-Zip", "Utilities", "\U0001F5C2", "7zip"),
        new("Syncthing.Syncthing", "Syncthing", "Utilities", "\U0001F504", "syncthing"),
        new("TeamViewer.TeamViewer", "TeamViewer", "Utilities", "\U0001F5A5", "teamviewer"),
        new("Rem0o.FanControl", "FanControl", "Utilities", "\U0001F321"),
        new("AutoHotkey.AutoHotkey", "AutoHotkey", "Utilities", "⌨"),
        new("rocksdanister.LivelyWallpaper", "Lively Wallpaper", "Utilities", "🖼"),
        new("flux.flux", "f.lux", "Utilities", "🔅"),
        new("LizardByte.Sunshine", "Sunshine", "Utilities", "☀"),
        new("Hass.Agent", "HASS.Agent", "Utilities", "🏡"),
        new("joncampbell123.DOSBox-X", "DOSBox-X", "Utilities", "🖲"),

        // Maker & creative
        new("Bambulab.Bambustudio", "Bambu Studio", "Maker & creative", "\U0001F9CA", "bambu-studio"),
        new("BlenderFoundation.Blender", "Blender", "Maker & creative", "\U0001F9F1", "blender"),
        new("GodotEngine.GodotEngine", "Godot", "Maker & creative", "\U0001F3AE", "godot"),
        new("GIMP.GIMP", "GIMP", "Maker & creative", "\U0001F58C", "gimp"),
        new("Inkscape.Inkscape", "Inkscape", "Maker & creative", "✒", "inkscape"),
        new("ArduinoSA.IDE.stable", "Arduino IDE", "Maker & creative", "\U0001F527", "arduino"),
        // Held by default: the LightBurn version has to match the laser controller's firmware, so
        // an automatic upgrade can take the cutter out of service. It stays in the catalog and
        // still badges when a release lands - you just take it deliberately. Pinned: true.
        new("LightBurnSoftware.LightBurn", "LightBurn", "Maker & creative", "\U0001F525",
            "", "winget", "", "", true),
        new("XnSoft.XnViewMP", "XnView MP", "Maker & creative", "\U0001F5BC"),
        new("darktable.darktable", "darktable", "Maker & creative", "🌑"),
        new("KDE.digiKam", "digiKam", "Maker & creative", "📸"),
        new("dotPDN.PaintDotNet", "Paint.NET", "Maker & creative", "🎨"),
        new("FreeCAD.FreeCAD", "FreeCAD", "Maker & creative", "📐"),
        new("Ultimaker.Cura", "UltiMaker Cura", "Maker & creative", "🧵"),
        new("Adobe.CreativeCloud", "Adobe Creative Cloud", "Maker & creative", "🔵"),
        new("Silhouette.SilhouetteStudio", "Silhouette Studio", "Maker & creative", "✄"),
        new("Carbide3D.CarbideCreate", "Carbide Create", "Maker & creative", "🛠"),

        // Gaming
        new("Valve.Steam", "Steam", "Gaming", "\U0001F3AF", "steam"),
        new("Mojang.MinecraftLauncher", "Minecraft Launcher", "Gaming", "⛏", "minecraft"),
        new("Ubisoft.Connect", "Ubisoft Connect", "Gaming", "\U0001F3B2", "ubisoft-connect"),
        new("Roblox.Roblox", "Roblox", "Gaming", "\U0001F7E5", "roblox"),
        // No bundled icon art, so this one falls back to its glyph (like the four noted above).
        new("Overwolf.CurseForge", "CurseForge", "Gaming", "\U0001F525", "", "winget",
            "Overwolf", "https://curseforge.overwolf.com/"),
        new("EpicGames.EpicGamesLauncher", "Epic Games Launcher", "Gaming", "🎮"),
        new("Blizzard.BattleNet", "Battle.net", "Gaming", "💠"),
        new("ElectronicArts.EADesktop", "EA app", "Gaming", "🏈"),
        new("MedalB.V.Medal", "Medal", "Gaming", "🏅"),
        new("Google.PlayGames", "Google Play Games", "Gaming", "🎯"),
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
