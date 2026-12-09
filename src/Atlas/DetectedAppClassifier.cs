using System;
using System.Linq;

namespace Atlas;

/// <summary>Decides where an app DETECTED on this machine belongs and whether it should ship held.
///
/// Detected apps arrive from `winget list` with an id, a name and a version - no category, no icon
/// and no policy. The curated catalog carries all three by hand; these cannot, so this makes a
/// best-effort guess from the id.
///
/// Pure and static, like PendingUpdateVersion / IsAutoUpdateTarget / FilterGroups, because it is
/// policy worth testing rather than behaviour worth mocking. It lives in code, not catalog.json:
/// catalog.json is only seeded when absent, so a rule change shipped there would never reach a
/// machine that already has one - and the hold list is a safety decision that should not be
/// editable by accident.</summary>
internal static class DetectedAppClassifier
{
    /// <summary>Where runtimes, redistributables and SDK components go. They are shown and managed
    /// like anything else; they just do not belong among the apps you actually use. On a typical
    /// box this is the largest single category - 27 of 46 detected apps here.</summary>
    internal const string ComponentCategory = "Runtimes & components";

    /// <summary>Fallback for an app no rule places. Deliberately a visible, honestly-named category
    /// rather than dumping it in Utilities: an unplaceable app should look unplaced, which is also
    /// how you see which rules are worth adding.</summary>
    internal const string FallbackCategory = "Detected on this PC";

    /// <summary>Runtimes, redistributables, SDK components and frameworks - things installed because
    /// something else needed them, not because anyone chose them.</summary>
    private static readonly string[] ComponentPatterns =
    {
        "VCRedist", "VCLibs", "WindowsAppRuntime", "UI.Xaml", "DirectX", "GameInput",
        "AppInstaller", "WinLibs", "LLVM-MinGW", "EdgeWebView", "XNA", "DesktopRuntime",
        "DotNet.Runtime", "DotNet.Native", "DotNet.SDK", "DotNet.AspNetCore", "OpenJDK",
        "VSTools", "Redistributable", "Runtime",
    };

    /// <summary>Component families identified by how the squashed id STARTS, not what it contains.
    ///
    /// The distinction matters: "dotnet-10.0-sdk" squashes to "dotnet100sdk", which no "DotNet.SDK"
    /// substring reaches, while a plain contains-"dotnet" rule would file dotPDN's Paint.NET
    /// ("dotpdnpaintdotnet") as a runtime. A prefix test gets the first and not the second.
    ///
    /// "chocolatey" covers Chocolatey's own *.extension helper packages, which are plumbing for the
    /// package manager rather than apps anyone installed on purpose.</summary>
    private static readonly string[] ComponentPrefixes =
    {
        "dotnet", "chocolatey", "vcredist", "windowsappruntime", "openjdk",
        "microsoftvisualcpp", "msvc", "kb",
    };

    /// <summary>Apps that ship HELD: kernel-mode drivers and build toolchains, where an unattended
    /// 3am version change is a bad trade for a convenience nobody asked for. Extends the LightBurn
    /// precedent - held apps still badge and can still be updated deliberately.</summary>
    private static readonly string[] DefaultHoldPatterns =
    {
        "ViGEm", "PhysX", "Nvidia", "BuildTools", "Microsoft.WSL", "Driver",
    };

    /// <summary>Id fragment → category. First match wins, so order is significance order, not
    /// alphabetical. Checked against the id only: display names are inconsistent across publishers
    /// ("Microsoft Windows Desktop Runtime - 6.0.36") while ids are structured.</summary>
    private static readonly (string Fragment, string Category)[] CategoryRules =
    {
        // Browsers
        ("Mozilla.Firefox", "Browsers"), ("Google.Chrome", "Browsers"), ("Brave.", "Browsers"),
        ("Microsoft.Edge", "Browsers"), ("Opera.", "Browsers"), ("Vivaldi", "Browsers"),
        ("Chromium", "Browsers"), ("TorProject", "Browsers"),

        // Communication
        ("Discord", "Communication"), ("Telegram", "Communication"), ("SlackTechnologies", "Communication"),
        ("Zoom.", "Communication"), ("Microsoft.Teams", "Communication"), ("Mozilla.Thunderbird", "Communication"),
        ("Signal", "Communication"), ("Mumble", "Communication"), ("Element", "Communication"),

        // Gaming
        ("EpicGames", "Gaming"), ("Valve.Steam", "Gaming"), ("Blizzard", "Gaming"),
        ("ElectronicArts", "Gaming"), ("GOG.", "Gaming"), ("Ubisoft", "Gaming"),
        ("Nexusmods", "Gaming"), ("Playnite", "Gaming"),

        // Maker & creative
        ("Blender", "Maker & creative"), ("Bambulab", "Maker & creative"), ("Prusa", "Maker & creative"),
        ("Autodesk", "Maker & creative"), ("FreeCAD", "Maker & creative"), ("Inkscape", "Maker & creative"),
        ("GIMP", "Maker & creative"), ("darktable", "Maker & creative"), ("ArtCraft", "Maker & creative"),
        ("KDE.digiKam", "Maker & creative"), ("Ultimaker", "Maker & creative"), ("LightBurn", "Maker & creative"),
        ("dotPDN", "Maker & creative"), ("Krita", "Maker & creative"),

        // Media
        ("VideoLAN", "Media"), ("OBSProject", "Media"), ("Spotify", "Media"),
        ("Audacity", "Media"), ("Plex", "Media"), ("Jellyfin", "Media"), ("HandBrake", "Media"),
        ("Gyan.FFmpeg", "Media"), ("MPC", "Media"), ("foobar", "Media"),

        // Office & productivity
        ("Microsoft.Office", "Office & productivity"), ("Microsoft.365", "Office & productivity"),
        ("Microsoft.OneDrive", "Office & productivity"), ("Adobe.Acrobat", "Office & productivity"),
        ("Notion", "Office & productivity"), ("Obsidian", "Office & productivity"),
        ("LibreOffice", "Office & productivity"), ("Anthropic.Claude", "Office & productivity"),
        ("OpenAI", "Office & productivity"), ("calibre", "Office & productivity"),

        // Security
        ("Bitwarden", "Security"), ("Malwarebytes", "Security"), ("KeePass", "Security"),
        ("WiresharkFoundation", "Security"), ("Yubico", "Security"), ("VeraCrypt", "Security"),

        // Developer - after the specific app rules above so Microsoft.WSL does not fall to a
        // broader Microsoft rule, and deliberately before Utilities.
        ("OpenJS.NodeJS", "Developer"), ("Python.", "Developer"), ("Git.", "Developer"),
        ("GitHub.", "Developer"), ("Microsoft.VisualStudio", "Developer"), ("Microsoft.VisualStudioCode", "Developer"),
        ("Docker.", "Developer"), ("JetBrains", "Developer"), ("Microsoft.WSL", "Developer"),
        ("Microsoft.PowerShell", "Developer"), ("Rustlang", "Developer"), ("GoLang", "Developer"),
        ("Kubernetes", "Developer"), ("Postman", "Developer"), ("WinMerge", "Developer"),
        ("Notepad++", "Developer"), ("webosbrew", "Developer"), ("Arduino", "Developer"),
        ("GrafanaLabs", "Developer"), ("BrechtSanders", "Developer"), ("MartinStorsjo", "Developer"),

        // Bare product names, for managers that publish without a vendor prefix: Chocolatey ships
        // "nodejs-lts" and "vlc" where winget has "OpenJS.NodeJS.LTS" and "VideoLAN.VLC", and the
        // vendor-prefixed rules above cannot see those.
        ("NodeJS", "Developer"), ("Golang", "Developer"), ("OpenSSH", "Developer"),
        ("VSCode", "Developer"), ("Firefox", "Browsers"), ("Chrome", "Browsers"),
        ("Thunderbird", "Communication"), ("Steam", "Gaming"), ("Blender", "Maker & creative"),
        ("Audacity", "Media"), ("VLC", "Media"), ("FFmpeg", "Media"),
        ("PowerShell", "Developer"), ("VisualStudio", "Developer"),
        ("TDesktop", "Communication"), ("RyzenMaster", "Utilities"),

        // Utilities - the broad vendor catch-alls go last
        ("7zip", "Utilities"), ("RARLab", "Utilities"), ("ViGEm", "Utilities"),
        ("Nvidia", "Utilities"), ("MSI.", "Utilities"), ("Logitech", "Utilities"),
        ("Realtek", "Utilities"), ("CPUID", "Utilities"), ("Rufus", "Utilities"),
        ("ShareX", "Utilities"), ("voidtools", "Utilities"), ("Microsoft.PowerToys", "Utilities"),
    };

    /// <summary>A runtime, redistributable or SDK component rather than an app someone chose.</summary>
    internal static bool IsComponent(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;

        var squashed = Squash(id);
        if (squashed.Length == 0) return false;

        return ComponentPrefixes.Any(p => squashed.StartsWith(p, StringComparison.Ordinal))
               || ComponentPatterns.Any(p => squashed.Contains(Squash(p), StringComparison.Ordinal));
    }

    /// <summary>Ships held: drivers and build toolchains, which should not change unattended.
    /// Components are deliberately NOT held wholesale - a VC++ redist updating in the night is
    /// harmless, a bus driver changing under a running game is not.</summary>
    internal static bool ShouldDefaultHold(string id) =>
        !string.IsNullOrWhiteSpace(id)
        && DefaultHoldPatterns.Any(p => Squash(id).Contains(Squash(p), StringComparison.Ordinal));

    /// <summary>Chocolatey packaging suffixes. `discord.install` and `discord.portable` are the same
    /// app as `Discord.Discord`; the suffix is how the package was built, not what it is.</summary>
    private static readonly string[] ChocoSuffixes =
    {
        ".install", ".portable", ".commandline", ".app", ".tool",
    };

    /// <summary>A comparison key: lower-cased, choco packaging suffix removed, every separator and
    /// space dropped. "7-Zip", "7zip.install" and "7 Zip" all become "7zip".
    ///
    /// Needed because the managers do not agree on anything. winget gives "Discord.Discord" with
    /// the display name "Discord"; Chocolatey has no display name at all, so its id doubles as one
    /// and arrives as "discord.install". Comparing raw strings means Discord gets two tiles and
    /// every Chocolatey package falls through the category rules into the fallback - which is
    /// exactly what happened on this box: 48 unplaced apps and a duplicated Discord.</summary>
    internal static string Squash(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";

        var text = value.Trim().ToLowerInvariant();
        foreach (var suffix in ChocoSuffixes)
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                text = text[..^suffix.Length];
                break;
            }

        return new string(text.Where(char.IsLetterOrDigit).ToArray());
    }

    /// <summary>Best-effort category for a detected app. Components short-circuit to their own
    /// category - a VC++ redist is a component first and a "Microsoft thing" second.
    ///
    /// Matching is done on the squashed form of both sides, so a Chocolatey id reaches the same rule
    /// as its winget equivalent: "googlechrome" matches the "Google.Chrome" rule, which a literal
    /// Contains would miss.</summary>
    internal static string MapCategory(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return FallbackCategory;
        if (IsComponent(id)) return ComponentCategory;

        var squashed = Squash(id);
        if (squashed.Length == 0) return FallbackCategory;

        foreach (var (fragment, category) in CategoryRules)
            if (squashed.Contains(Squash(fragment), StringComparison.Ordinal))
                return category;

        return FallbackCategory;
    }

    /// <summary>Initials for the icon chip, since a detected app has no bundled art. Two letters
    /// when the name has two usable words ("Epic Online Services" → "EO"), otherwise one. Digits
    /// count: "7-Zip" should read as "7", not as nothing.</summary>
    internal static string Monogram(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";

        var words = name
            .Split(new[] { ' ', '-', '_', '.', '(', ')', '[', ']' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsLetterOrDigit(w[0]))
            .ToList();

        if (words.Count == 0) return "?";
        if (words.Count == 1) return words[0][..1].ToUpperInvariant();
        return (words[0][..1] + words[1][..1]).ToUpperInvariant();
    }
}
