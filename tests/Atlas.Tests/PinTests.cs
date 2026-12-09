using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Atlas.Tests;

/// <summary>Holding an app at its installed version. The distinction that matters throughout:
/// an EXCLUSION hides an app ("stop telling me"), a PIN keeps telling you and only blocks the
/// automatic paths ("I'll choose the moment"). LightBurn is the motivating case.</summary>
public class PinTests
{
    private static AppCatalogSettings With(params string[] pins) =>
        new() { Pins = pins.ToList() };

    [Fact]
    public void A_pinned_app_is_pinned()
    {
        var s = With("LightBurnSoftware.LightBurn");
        Assert.True(s.IsPinned("LightBurnSoftware.LightBurn"));
        Assert.True(s.IsPinned("lightburnsoftware.lightburn"));   // ids are case-insensitive
        Assert.True(s.IsPinned("  LightBurnSoftware.LightBurn  ")); // and trimmed, like IsExcluded
        Assert.False(s.IsPinned("VideoLAN.VLC"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_id_is_never_pinned(string? id) =>
        Assert.False(With("LightBurnSoftware.LightBurn").IsPinned(id));

    [Fact]
    public void Blank_pin_entries_are_ignored() =>
        Assert.False(With("", "   ").IsPinned("LightBurnSoftware.LightBurn"));

    /// <summary>The whole feature in one assertion: a pin blocks automation and nothing else.
    /// If this ever starts suppressing the badge, pins have collapsed back into exclusions.</summary>
    [Fact]
    public void A_pin_blocks_automation_but_still_badges()
    {
        var s = With("LightBurnSoftware.LightBurn");

        Assert.False(s.MayAutoUpdate("LightBurnSoftware.LightBurn", "1.8.00"));
        // PendingUpdateVersion takes isExcluded, NOT isPinned - so the badge survives.
        Assert.Equal("1.8.00", AppCatalogViewModel.PendingUpdateVersion(
            isInstalled: true, installedVersion: "1.7.06", availableVersion: "1.8.00",
            isExcluded: s.IsExcluded("LightBurnSoftware.LightBurn", "1.8.00")));
    }

    [Fact]
    public void An_exclusion_blocks_automation_AND_hides_the_badge()
    {
        var s = new AppCatalogSettings { Exclusions = { "VideoLAN.VLC" } };

        Assert.False(s.MayAutoUpdate("VideoLAN.VLC", "3.0.24"));
        Assert.Null(AppCatalogViewModel.PendingUpdateVersion(
            isInstalled: true, installedVersion: "3.0.21", availableVersion: "3.0.24",
            isExcluded: s.IsExcluded("VideoLAN.VLC", "3.0.24")));
    }

    [Fact]
    public void An_app_that_is_neither_may_auto_update() =>
        Assert.True(new AppCatalogSettings().MayAutoUpdate("VideoLAN.VLC", "3.0.24"));

    /// <summary>The Update all selection rule. The middle case is the regression this whole
    /// feature turns on: badged AND held must NOT be picked up.</summary>
    [Theory]
    [InlineData(true, false, false, true)]   // outdated, not held, idle -> update it
    [InlineData(true, true, false, false)]   // outdated and HELD -> leave it alone
    [InlineData(false, false, false, false)] // nothing to do
    [InlineData(true, false, true, false)]   // already mid-operation
    [InlineData(false, true, false, false)]
    public void Update_all_takes_outdated_unheld_idle_tiles_only(
        bool updateAvailable, bool isPinned, bool busy, bool expected) =>
        Assert.Equal(expected, AppCatalogViewModel.IsAutoUpdateTarget(updateAvailable, isPinned, busy));

    [Fact]
    public void Pins_are_whole_app_only_so_an_at_version_entry_does_not_match()
    {
        // Skipping a single bad release is what an exclusion entry is for; a pin is version-free.
        var s = With("Mozilla.Firefox@128.0");
        Assert.False(s.IsPinned("Mozilla.Firefox"));
    }
}

/// <summary>The one-time migration that gets catalog-level default pins onto a machine whose
/// settings.json already exists.</summary>
public class PinMigrationTests
{
    [Fact]
    public void It_adds_the_default_pin_on_a_settings_file_that_predates_pins()
    {
        var s = new AppCatalogSettings();   // SettingsVersion 0

        var changed = PinMigration.Apply(s, new[] { "LightBurnSoftware.LightBurn" });

        Assert.True(changed);
        Assert.True(s.IsPinned("LightBurnSoftware.LightBurn"));
        Assert.Equal(PinMigration.CurrentVersion, s.SettingsVersion);
    }

    [Fact]
    public void It_is_idempotent_because_it_runs_on_every_launch_and_every_cli_call()
    {
        var s = new AppCatalogSettings();
        PinMigration.Apply(s, new[] { "LightBurnSoftware.LightBurn" });

        var changedAgain = PinMigration.Apply(s, new[] { "LightBurnSoftware.LightBurn" });

        Assert.False(changedAgain);
        Assert.Single(s.Pins);
    }

    [Fact]
    public void It_never_drops_a_pin_the_user_set_themselves()
    {
        var s = new AppCatalogSettings { Pins = { "Valve.Steam" } };

        PinMigration.Apply(s, new[] { "LightBurnSoftware.LightBurn" });

        Assert.True(s.IsPinned("Valve.Steam"));
        Assert.True(s.IsPinned("LightBurnSoftware.LightBurn"));
    }

    /// <summary>Once migrated, unpinning has to stick - otherwise the next launch silently
    /// re-pins it and the Unhold button looks broken.</summary>
    [Fact]
    public void It_does_not_re_add_a_default_the_user_deliberately_released()
    {
        var s = new AppCatalogSettings();
        PinMigration.Apply(s, new[] { "LightBurnSoftware.LightBurn" });
        s.Pins.Clear();                                   // the user pressed Unhold

        PinMigration.Apply(s, new[] { "LightBurnSoftware.LightBurn" });

        Assert.False(s.IsPinned("LightBurnSoftware.LightBurn"));
    }

    [Fact]
    public void It_does_not_duplicate_a_default_the_user_had_already_pinned()
    {
        var s = new AppCatalogSettings { Pins = { "LightBurnSoftware.LightBurn" } };

        PinMigration.Apply(s, new[] { "LightBurnSoftware.LightBurn" });

        Assert.Single(s.Pins);
    }

    [Fact]
    public void Blank_defaults_are_ignored()
    {
        var s = new AppCatalogSettings();
        PinMigration.Apply(s, new[] { "", "   " });
        Assert.Empty(s.Pins);
    }
}

/// <summary>The catalog ships LightBurn held, and that has to survive a round-trip through the
/// editable catalog.json or the default never reaches a machine.</summary>
public class DefaultPinCatalogTests
{
    /// <summary>A hold travels as catalog DATA, so it can arrive from a customization file without
    /// a rebuild. LightBurn is the motivating case and now lives in one, which is why this test
    /// builds the row rather than reading it out of the shipped list.</summary>
    [Fact]
    public void A_held_app_is_a_normal_installable_catalog_app()
    {
        var app = new CuratedApp("LightBurnSoftware.LightBurn", "LightBurn", "Maker & creative",
            "L", "", "winget", "", "", true);

        Assert.True(app.Pinned);
        Assert.Equal("Maker & creative", app.Category);
    }

    /// <summary>Nothing ships held. The starter set is everyone's first run, and a hold is one
    /// person's policy about one machine - see BuiltinCatalogTests.No_app_ships_held.</summary>
    [Fact]
    public void The_shipped_catalog_holds_nothing()
    {
        Assert.DoesNotContain(CuratedAppCatalog.Builtin, a => a.Pinned);
    }

    [Fact]
    public void Pinned_survives_a_catalog_file_round_trip()
    {
        var apps = new[]
        {
            new CuratedApp("LightBurnSoftware.LightBurn", "LightBurn", "Maker & creative",
                "L", "", "winget", "", "", true),
        };

        var reparsed = CatalogFile.Parse(CatalogFile.Serialize(apps));

        var app = Assert.Single(reparsed.Apps, a => a.WingetId == "LightBurnSoftware.LightBurn");
        Assert.True(app.Pinned);
    }

    [Fact]
    public void An_older_catalog_file_without_the_field_simply_means_not_pinned()
    {
        var json = """
        { "version": 1, "apps": [
          { "wingetId": "VideoLAN.VLC", "displayName": "VLC", "category": "Media", "glyph": "V" }
        ] }
        """;

        var app = Assert.Single(CatalogFile.Parse(json).Apps);
        Assert.False(app.Pinned);
    }
}
