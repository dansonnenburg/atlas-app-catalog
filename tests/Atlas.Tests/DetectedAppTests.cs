using System.Collections.Generic;
using System.Linq;
using Winstall.Models;
using Xunit;

namespace Atlas.Tests;

/// <summary>Apps installed on this machine that a package manager can act on are shown beside the
/// curated catalog. The catalog is what Dan chose; this is what the machine actually has.
///
/// Three things have to hold: the same app never gets two tiles, an app the classifier cannot place
/// looks unplaced rather than silently mis-filed, and a driver or toolchain found for the first
/// time ships held - once, so unholding it sticks.</summary>
public class DetectedAppTests
{
    private static PackageSearchResult Row(string id, string name, string source = "winget", string version = "1.0") =>
        new(id, name, version, source);

    private static CuratedApp Curated(string id, string name, string category = "Utilities") =>
        new(id, name, category, "\U0001F4E6");

    // ---- dedupe -----------------------------------------------------------------

    [Fact]
    public void An_app_already_in_the_catalog_is_not_added_twice()
    {
        var kept = AppCatalogViewModel.DeduplicateAgainstCatalog(
            new[] { Row("7zip.7zip", "7-Zip"), Row("Anthropic.Claude", "Claude") },
            new[] { Curated("7zip.7zip", "7-Zip") });

        Assert.Equal(new[] { "Anthropic.Claude" }, kept.Select(r => r.Id));
    }

    /// <summary>The real case this exists for: VLC is installed here from the Microsoft Store as
    /// XPDM1ZW6815MQM, while the catalog knows it as VideoLAN.VLC. Id matching alone gives two VLC
    /// tiles showing two versions.</summary>
    [Fact]
    public void The_same_app_under_a_different_id_is_matched_by_name()
    {
        var kept = AppCatalogViewModel.DeduplicateAgainstCatalog(
            new[] { Row("XPDM1ZW6815MQM", "VLC media player", "msstore") },
            new[] { Curated("VideoLAN.VLC", "VLC media player", "Media") });

        Assert.Empty(kept);
    }

    [Fact]
    public void Name_matching_ignores_case_and_surrounding_space()
    {
        var kept = AppCatalogViewModel.DeduplicateAgainstCatalog(
            new[] { Row("Some.Other.Id", "  obs studio  ") },
            new[] { Curated("OBSProject.OBSStudio", "OBS Studio", "Media") });

        Assert.Empty(kept);
    }

    [Fact]
    public void Two_managers_reporting_the_same_id_yield_one_tile()
    {
        var kept = AppCatalogViewModel.DeduplicateAgainstCatalog(
            new[] { Row("Git.Git", "Git", "winget"), Row("Git.Git", "Git", "chocolatey") },
            System.Array.Empty<CuratedApp>());

        Assert.Single(kept);
    }

    /// <summary>Chocolatey has no display name: its id doubles as one, so "discord.install" arrives
    /// as both. Without normalising, Discord gets a second tile beside the curated Discord.Discord -
    /// which is exactly what the first live run produced.</summary>
    [Theory]
    [InlineData("discord.install", "Discord")]
    [InlineData("googlechrome", "Google.Chrome")]
    [InlineData("7zip.install", "7-Zip")]
    [InlineData("vlc", "VideoLAN.VLC")]
    public void A_chocolatey_package_collapses_into_its_curated_twin(string chocoId, string curatedKey)
    {
        var curated = curatedKey.Contains('.')
            ? Curated(curatedKey, "Something Else Entirely")
            : Curated("Vendor.Thing", curatedKey);

        var kept = AppCatalogViewModel.DeduplicateAgainstCatalog(
            new[] { Row(chocoId, chocoId, "chocolatey") }, new[] { curated });

        Assert.Empty(kept);
    }

    [Fact]
    public void The_same_app_from_two_managers_yields_one_tile()
    {
        var kept = AppCatalogViewModel.DeduplicateAgainstCatalog(
            new[] { Row("Acme.Widget", "Acme Widget"), Row("acme-widget", "acme-widget", "chocolatey") },
            System.Array.Empty<CuratedApp>());

        Assert.Single(kept);
    }

    [Fact]
    public void A_genuinely_different_app_is_not_collapsed()
    {
        var kept = AppCatalogViewModel.DeduplicateAgainstCatalog(
            new[] { Row("GitHub.GitHubDesktop", "GitHub Desktop") },
            new[] { Curated("Git.Git", "Git", "Developer") });

        Assert.Single(kept);
    }

    [Theory]
    [InlineData("7-Zip", "7zip")]
    [InlineData("discord.install", "discord")]
    [InlineData("Google.Chrome", "googlechrome")]
    [InlineData("nvidia-broadcast", "nvidiabroadcast")]
    public void Squash_makes_the_managers_comparable(string input, string expected) =>
        Assert.Equal(expected, DetectedAppClassifier.Squash(input));

    /// <summary>A Chocolatey id has to reach the same category rule as its winget equivalent, or
    /// every choco package lands in the fallback - 48 of them did on the first live run.</summary>
    [Theory]
    [InlineData("googlechrome", "Browsers")]
    [InlineData("discord.install", "Communication")]
    [InlineData("nodejs-lts", "Developer")]
    public void Chocolatey_ids_reach_the_category_rules(string id, string expected) =>
        Assert.Equal(expected, DetectedAppClassifier.MapCategory(id));

    // ---- classification ---------------------------------------------------------

    [Theory]
    [InlineData("Microsoft.VCRedist.2015+.x64")]
    [InlineData("Microsoft.WindowsAppRuntime.1.7")]
    [InlineData("Microsoft.OpenJDK.21")]
    [InlineData("Microsoft.UI.Xaml.2.8")]
    [InlineData("Microsoft.DotNet.DesktopRuntime.6")]
    [InlineData("Microsoft.DirectX")]
    public void Runtimes_and_redistributables_land_in_their_own_category(string id)
    {
        Assert.True(DetectedAppClassifier.IsComponent(id));
        Assert.Equal(DetectedAppClassifier.ComponentCategory, DetectedAppClassifier.MapCategory(id));
    }

    [Theory]
    [InlineData("OpenJS.NodeJS.LTS", "Developer")]
    [InlineData("Microsoft.WSL", "Developer")]
    [InlineData("Microsoft.OneDrive", "Office & productivity")]
    [InlineData("Anthropic.Claude", "Office & productivity")]
    [InlineData("EpicGames.EpicGamesLauncher", "Gaming")]
    [InlineData("ArtCraft.PhotoCraft", "Maker & creative")]
    [InlineData("Nvidia.PhysX", "Utilities")]
    public void Known_apps_map_into_a_real_category(string id, string expected)
    {
        Assert.Equal(expected, DetectedAppClassifier.MapCategory(id));
    }

    /// <summary>An app no rule places goes to a visibly-named category rather than being quietly
    /// filed under Utilities, so a wrong guess is never disguised as a deliberate one.</summary>
    [Fact]
    public void An_unplaceable_app_falls_back_visibly()
    {
        Assert.Equal(DetectedAppClassifier.FallbackCategory, DetectedAppClassifier.MapCategory("SomeVendor.Unknown"));
        Assert.Equal(DetectedAppClassifier.FallbackCategory, DetectedAppClassifier.MapCategory("Acme.Widget"));
        // A vendor rule that DOES match is not a fallback: MSI Center is a hardware utility.
        Assert.Equal("Utilities", DetectedAppClassifier.MapCategory("MSI.MSICenter"));
    }

    [Theory]
    [InlineData("ViGEm.ViGEmBus")]
    [InlineData("Nvidia.PhysX")]
    [InlineData("Microsoft.VisualStudio.2022.BuildTools")]
    [InlineData("Microsoft.WSL")]
    public void Drivers_and_toolchains_ship_held(string id) =>
        Assert.True(DetectedAppClassifier.ShouldDefaultHold(id));

    /// <summary>A redistributable updating unattended is harmless; holding all 27 of them would make
    /// the held count meaningless.</summary>
    [Theory]
    [InlineData("Microsoft.VCRedist.2015+.x64")]
    [InlineData("OpenJS.NodeJS.LTS")]
    [InlineData("Anthropic.Claude")]
    public void Ordinary_apps_and_redists_do_not_ship_held(string id) =>
        Assert.False(DetectedAppClassifier.ShouldDefaultHold(id));

    [Theory]
    [InlineData("Epic Online Services", "EO")]
    [InlineData("Claude", "C")]
    [InlineData("7-Zip 26.06 (x64)", "7Z")]
    [InlineData("", "?")]
    public void Monogram_reads_as_initials(string name, string expected) =>
        Assert.Equal(expected, DetectedAppClassifier.Monogram(name));

    /// <summary>Chocolatey's own *.extension packages and dash-versioned SDKs are components, and
    /// neither is reachable by a substring rule written for winget ids.</summary>
    [Theory]
    [InlineData("chocolatey-core.extension")]
    [InlineData("chocolatey-windowsupdate.extension")]
    [InlineData("chocolatey")]
    [InlineData("dotnet-10.0-sdk")]
    [InlineData("dotnet-runtime")]
    public void Package_manager_plumbing_is_a_component(string id) =>
        Assert.Equal(DetectedAppClassifier.ComponentCategory, DetectedAppClassifier.MapCategory(id));

    /// <summary>The reason the component prefixes are a STARTS-WITH test: Paint.NET's id squashes to
    /// "dotpdnpaintdotnet", so a contains-"dotnet" rule would file a paint program as a runtime.</summary>
    [Fact]
    public void Paint_dot_net_is_not_mistaken_for_a_dotnet_runtime()
    {
        Assert.False(DetectedAppClassifier.IsComponent("dotPDN.PaintDotNet"));
        Assert.Equal("Maker & creative", DetectedAppClassifier.MapCategory("dotPDN.PaintDotNet"));
    }

    // ---- grouping ---------------------------------------------------------------

    private static List<(string Category, IReadOnlyList<PackageSearchResult> Apps)> CuratedGroups() => new()
    {
        ("Browsers", new[] { Row("Mozilla.Firefox", "Firefox") }),
        ("Developer", new[] { Row("Git.Git", "Git") }),
    };

    [Fact]
    public void A_detected_app_joins_an_existing_category_after_its_curated_apps()
    {
        var merged = AppCatalogViewModel.MergeGroups(
            CuratedGroups(), new[] { Row("OpenJS.NodeJS.LTS", "Node.js") });

        var developer = merged.Single(g => g.Category == "Developer");
        Assert.Equal(new[] { "Git.Git", "OpenJS.NodeJS.LTS" }, developer.Apps.Select(a => a.Id));
    }

    [Fact]
    public void New_categories_are_appended_so_the_catalog_never_reshuffles()
    {
        var merged = AppCatalogViewModel.MergeGroups(
            CuratedGroups(),
            new[] { Row("Microsoft.VCRedist.2015+.x64", "VC++ Redist"), Row("Acme.Widget", "Acme Widget") });

        Assert.Equal("Browsers", merged[0].Category);
        Assert.Equal("Developer", merged[1].Category);
        Assert.Contains(DetectedAppClassifier.ComponentCategory, merged.Select(g => g.Category));
        Assert.Contains(DetectedAppClassifier.FallbackCategory, merged.Select(g => g.Category));
    }

    [Fact]
    public void Merging_nothing_leaves_the_catalog_exactly_as_it_was()
    {
        var merged = AppCatalogViewModel.MergeGroups(CuratedGroups(), System.Array.Empty<PackageSearchResult>());

        Assert.Equal(2, merged.Count);
        Assert.Equal(new[] { "Browsers", "Developer" }, merged.Select(g => g.Category));
    }

    // ---- first-detection holds --------------------------------------------------

    [Fact]
    public void A_driver_found_for_the_first_time_is_held_and_recorded()
    {
        var settings = new AppCatalogSettings();

        Assert.True(PinMigration.ApplyFirstDetection(settings, new[] { "ViGEm.ViGEmBus", "Anthropic.Claude" }));

        Assert.True(settings.IsPinned("ViGEm.ViGEmBus"));
        Assert.False(settings.IsPinned("Anthropic.Claude"));
        Assert.True(settings.HasSeenDetected("ViGEm.ViGEmBus"));
        Assert.True(settings.HasSeenDetected("Anthropic.Claude"));   // considered, just not held
    }

    /// <summary>The bug the DetectedSeen list exists to prevent: unhold a driver, and it must stay
    /// unheld however many times it is detected afterwards.</summary>
    [Fact]
    public void An_unheld_driver_is_never_re_held()
    {
        var settings = new AppCatalogSettings();
        PinMigration.ApplyFirstDetection(settings, new[] { "ViGEm.ViGEmBus" });

        settings.Pins.RemoveAll(p => p == "ViGEm.ViGEmBus");       // the user unholds it
        Assert.False(settings.IsPinned("ViGEm.ViGEmBus"));

        var changed = PinMigration.ApplyFirstDetection(settings, new[] { "ViGEm.ViGEmBus" });

        Assert.False(changed);
        Assert.False(settings.IsPinned("ViGEm.ViGEmBus"));
    }

    [Fact]
    public void A_newly_appearing_driver_is_still_held_later()
    {
        var settings = new AppCatalogSettings();
        PinMigration.ApplyFirstDetection(settings, new[] { "Anthropic.Claude" });

        // Installed next month: not version-gated, so it still gets its default hold.
        Assert.True(PinMigration.ApplyFirstDetection(settings, new[] { "Anthropic.Claude", "Nvidia.PhysX" }));
        Assert.True(settings.IsPinned("Nvidia.PhysX"));
    }

    [Fact]
    public void Re_running_detection_with_nothing_new_changes_nothing()
    {
        var settings = new AppCatalogSettings();
        var ids = new[] { "ViGEm.ViGEmBus", "Anthropic.Claude" };
        PinMigration.ApplyFirstDetection(settings, ids);
        var pins = settings.Pins.Count;
        var seen = settings.DetectedSeen.Count;

        Assert.False(PinMigration.ApplyFirstDetection(settings, ids));
        Assert.Equal(pins, settings.Pins.Count);
        Assert.Equal(seen, settings.DetectedSeen.Count);
    }

    /// <summary>First detection must not disturb a hold the user set by hand.</summary>
    [Fact]
    public void A_user_pin_survives_first_detection()
    {
        var settings = new AppCatalogSettings();
        settings.Pins.Add("LightBurnSoftware.LightBurn");

        PinMigration.ApplyFirstDetection(settings, new[] { "ViGEm.ViGEmBus" });

        Assert.True(settings.IsPinned("LightBurnSoftware.LightBurn"));
    }
}
