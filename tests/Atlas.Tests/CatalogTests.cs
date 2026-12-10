using Xunit;

namespace Atlas.Tests;

/// <summary>CuratedAppCatalog is global mutable state (AppIcons and every tile read it statically),
/// so the tests that swap the loaded catalog must not run alongside each other. xunit parallelises
/// test classes by default; sharing one collection serializes them.</summary>
[CollectionDefinition(CatalogCollection.Name, DisableParallelization = true)]
public sealed class CatalogCollection
{
    public const string Name = "curated-catalog";
}

/// <summary>Parsing is where a hand-edited file meets the app, so it has to be forgiving about
/// whitespace, comments and unknown fields, and firm about rows it cannot use.</summary>
public sealed class CatalogFileTests
{
    private const string Minimal = """
        { "version": 1, "apps": [ { "wingetId": "Foo.Bar", "displayName": "Foo" } ] }
        """;

    [Fact]
    public void Reads_a_minimal_app_and_defaults_the_rest()
    {
        var result = CatalogFile.Parse(Minimal);

        Assert.True(result.Ok);
        var app = Assert.Single(result.Apps);
        Assert.Equal("Foo.Bar", app.WingetId);
        Assert.Equal("Foo", app.DisplayName);
        Assert.Equal("Other", app.Category);   // defaulted, not dropped
        Assert.Equal("winget", app.Source);
    }

    [Fact]
    public void Round_trips_every_field()
    {
        var original = new CuratedApp(
            "OBSProject.OBSStudio", "OBS Studio", "Media", "\U0001F3A5", "obs-studio", "winget",
            "OBS Project", "https://obsproject.com");

        var result = CatalogFile.Parse(CatalogFile.Serialize(new[] { original }));

        Assert.True(result.Ok);
        Assert.Equal(original, Assert.Single(result.Apps));
    }

    [Fact]
    public void Preserves_file_order_so_categories_stay_in_the_authored_sequence()
    {
        var apps = new[]
        {
            new CuratedApp("A.A", "A", "Browsers", ""),
            new CuratedApp("B.B", "B", "Gaming", ""),
            new CuratedApp("C.C", "C", "Browsers", ""),
        };

        var result = CatalogFile.Parse(CatalogFile.Serialize(apps));

        Assert.Equal(new[] { "A", "B", "C" }, result.Apps.Select(a => a.DisplayName));
    }

    [Fact]
    public void Ignores_unknown_fields_so_a_newer_file_still_loads()
    {
        var json = """
            { "version": 1, "apps": [
              { "wingetId": "Foo.Bar", "displayName": "Foo", "somethingFromTheFuture": 42 } ] }
            """;

        Assert.True(CatalogFile.Parse(json).Ok);
    }

    [Fact]
    public void Allows_comments_and_trailing_commas_because_people_edit_this_by_hand()
    {
        var json = """
            {
              // the apps I actually care about
              "version": 1,
              "apps": [ { "wingetId": "Foo.Bar", "displayName": "Foo" }, ]
            }
            """;

        Assert.True(CatalogFile.Parse(json).Ok);
    }

    [Fact]
    public void Field_names_are_case_insensitive()
    {
        var json = """{ "Version": 1, "Apps": [ { "WingetID": "Foo.Bar", "DISPLAYNAME": "Foo" } ] }""";

        Assert.True(CatalogFile.Parse(json).Ok);
    }

    [Theory]
    [InlineData("""{ "version": 1, "apps": [ { "displayName": "No id" } ] }""")]
    [InlineData("""{ "version": 1, "apps": [ { "wingetId": "No.Name" } ] }""")]
    [InlineData("""{ "version": 1, "apps": [ { "wingetId": "  ", "displayName": "  " } ] }""")]
    public void A_row_without_an_id_and_a_name_is_unusable(string json)
    {
        var result = CatalogFile.Parse(json);

        // Every row was dropped, so there is nothing to show - report it rather than go blank.
        Assert.False(result.Ok);
    }

    [Fact]
    public void Keeps_the_good_rows_and_counts_the_bad_ones()
    {
        var json = """
            { "version": 1, "apps": [
              { "wingetId": "Good.One", "displayName": "Good" },
              { "displayName": "Broken" },
              { "wingetId": "Good.Two", "displayName": "Also good" } ] }
            """;

        var result = CatalogFile.Parse(json);

        Assert.True(result.Ok);
        Assert.Equal(2, result.Apps.Count);
        Assert.Equal(1, result.SkippedRows);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_input_is_an_error_not_an_empty_catalog(string? json) =>
        Assert.False(CatalogFile.Parse(json).Ok);

    [Fact]
    public void Malformed_json_reports_an_error_instead_of_throwing()
    {
        var result = CatalogFile.Parse("{ not json at all");

        Assert.False(result.Ok);
        Assert.Contains("valid JSON", result.Error);
    }

    [Fact]
    public void A_file_from_a_future_format_version_is_refused_rather_than_misread()
    {
        var json = """{ "version": 99, "apps": [ { "wingetId": "Foo.Bar", "displayName": "Foo" } ] }""";

        var result = CatalogFile.Parse(json);

        Assert.False(result.Ok);
        Assert.Contains("version 99", result.Error);
    }

    [Fact]
    public void An_empty_app_list_is_treated_as_a_mistake()
    {
        var result = CatalogFile.Parse("""{ "version": 1, "apps": [] }""");

        Assert.False(result.Ok);
        Assert.Contains("no usable apps", result.Error);
    }
}

/// <summary>The store's job is to never leave the user without a catalog.</summary>
public sealed class CatalogStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atlas-catalog-" + Guid.NewGuid().ToString("N"));

    private static readonly IReadOnlyList<CuratedApp> Builtin = new[]
    {
        new CuratedApp("Builtin.One", "Builtin One", "Utilities", ""),
        new CuratedApp("Builtin.Two", "Builtin Two", "Utilities", ""),
    };

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private CatalogStore Store() => new(_root, Builtin);

    private void WriteCatalog(string json)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, CatalogFile.FileName), json);
    }

    private void WriteCustom(string json)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, CatalogOverlay.FileName), json);
    }

    [Fact]
    public void First_run_uses_the_builtin_list_and_leaves_an_empty_customization_template()
    {
        var store = Store();

        var result = store.Load();

        Assert.Equal(CatalogOrigin.Builtin, result.Origin);
        Assert.Equal(Builtin, result.Apps);
        Assert.Null(result.Warning);
        Assert.True(store.CustomExists);
        Assert.True(CatalogOverlay.Parse(File.ReadAllText(store.CustomPath)).Ok);
    }

    /// <summary>The seeded catalog.json is what froze an install at the build that wrote it, so
    /// first run must NOT write one. The overlay is the editable layer now.</summary>
    [Fact]
    public void First_run_does_not_write_a_catalog_file()
    {
        var store = Store();

        store.Load();

        Assert.False(store.Exists);
    }

    [Fact]
    public void The_template_adds_no_apps_of_its_own()
    {
        var store = Store();
        store.Load();

        var result = store.Load();   // second run: the template is now on disk

        Assert.Equal(Builtin, result.Apps);
        Assert.False(result.Overlay!.Changed);
    }

    /// <summary>Atlas writes the template once and never again - an edited file must survive every
    /// subsequent launch, which is the whole promise of the overlay.</summary>
    [Fact]
    public void An_existing_customization_file_is_never_overwritten()
    {
        WriteCustom("""{ "version": 1, "apps": [ { "wingetId": "Mine.App", "displayName": "Mine" } ] }""");
        var store = Store();

        store.Load();

        Assert.Contains("Mine.App", File.ReadAllText(store.CustomPath));
    }

    [Fact]
    public void A_customization_file_adds_an_app_to_the_builtin_list()
    {
        WriteCustom("""{ "version": 1, "apps": [ { "wingetId": "Mine.App", "displayName": "Mine", "category": "Utilities" } ] }""");

        var result = Store().Load();

        Assert.Equal(3, result.Apps.Count);
        Assert.Equal("Mine.App", result.Apps[^1].WingetId);    // appended, base order kept
        Assert.Equal(1, result.Overlay!.Added);
    }

    [Fact]
    public void A_customization_file_overrides_only_the_fields_it_names()
    {
        WriteCustom("""{ "version": 1, "apps": [ { "wingetId": "Builtin.One", "displayName": "Renamed", "pinned": true } ] }""");

        var result = Store().Load();

        var app = Assert.Single(result.Apps, a => a.WingetId == "Builtin.One");
        Assert.Equal("Renamed", app.DisplayName);
        Assert.True(app.Pinned);
        Assert.Equal("Utilities", app.Category);              // inherited, not blanked
        Assert.Equal(2, result.Apps.Count);                   // overridden in place, not appended
        Assert.Equal(1, result.Overlay!.Overridden);
    }

    /// <summary>A hold on an app the overlay ADDS has to survive into the loaded catalog, and from
    /// there into the default-pin list. This is how a personal hold travels to another machine: the
    /// starter set has never heard of the app, so if the flag were only honoured on an override the
    /// hold would silently not apply - and a held app quietly updating itself is the failure that
    /// matters, since you find out after the version has already moved.</summary>
    [Fact]
    public void A_customization_file_can_add_an_app_already_held()
    {
        WriteCustom("""
            { "version": 1, "apps": [
              { "wingetId": "Mine.Held", "displayName": "Held", "category": "Utilities", "pinned": true }
            ] }
            """);

        var result = Store().Load();

        var app = Assert.Single(result.Apps, a => a.WingetId == "Mine.Held");
        Assert.True(app.Pinned);
        Assert.Equal(1, result.Overlay!.Added);

        CuratedAppCatalog.Apply(result.Apps);
        try
        {
            Assert.Contains("Mine.Held", PinMigration.DefaultPinnedIds());
        }
        finally
        {
            CuratedAppCatalog.Apply(CuratedAppCatalog.Builtin);
        }
    }

    [Fact]
    public void A_customization_file_removes_a_builtin_app()
    {
        WriteCustom("""{ "version": 1, "apps": [ { "wingetId": "Builtin.Two", "remove": true } ] }""");

        var result = Store().Load();

        Assert.Equal("Builtin.One", Assert.Single(result.Apps).WingetId);
        Assert.Equal(1, result.Overlay!.Removed);
    }

    /// <summary>A customization file is allowed to outlive the app it was written for.</summary>
    [Fact]
    public void Removing_an_app_that_is_not_there_is_not_an_error()
    {
        WriteCustom("""{ "version": 1, "apps": [ { "wingetId": "Gone.App", "remove": true } ] }""");

        var result = Store().Load();

        Assert.Equal(Builtin, result.Apps);
        Assert.Null(result.Warning);
    }

    [Fact]
    public void A_customization_file_layers_over_a_catalog_file_not_the_builtin_list()
    {
        WriteCatalog("""{ "version": 1, "apps": [ { "wingetId": "Mine.App", "displayName": "Mine" } ] }""");
        WriteCustom("""{ "version": 1, "apps": [ { "wingetId": "Extra.App", "displayName": "Extra" } ] }""");

        var result = Store().Load();

        Assert.Equal(CatalogOrigin.File, result.Origin);
        Assert.Equal(new[] { "Mine.App", "Extra.App" }, result.Apps.Select(a => a.WingetId));
    }

    [Fact]
    public void A_broken_customization_file_keeps_the_base_catalog_and_explains_why()
    {
        WriteCustom("{ oops");

        var result = Store().Load();

        Assert.Equal(Builtin, result.Apps);
        Assert.Contains(CatalogOverlay.FileName, result.Warning);
    }

    /// <summary>Removing everything is a mistake, not an instruction - the same judgement an empty
    /// catalog.json gets.</summary>
    [Fact]
    public void A_customization_file_that_empties_the_catalog_is_ignored()
    {
        WriteCustom("""
            { "version": 1, "apps": [
              { "wingetId": "Builtin.One", "remove": true },
              { "wingetId": "Builtin.Two", "remove": true } ] }
            """);

        var result = Store().Load();

        Assert.Equal(Builtin, result.Apps);
        Assert.Contains("no apps at all", result.Warning);
    }

    [Fact]
    public void A_new_app_with_no_name_is_skipped_and_counted()
    {
        WriteCustom("""{ "version": 1, "apps": [ { "wingetId": "Nameless.App" } ] }""");

        var result = Store().Load();

        Assert.Equal(Builtin, result.Apps);
        Assert.Equal(1, result.Overlay!.Skipped);
        Assert.Contains("Skipped 1", result.Warning);
    }

    [Fact]
    public void An_existing_file_wins_over_the_builtin_list()
    {
        WriteCatalog("""{ "version": 1, "apps": [ { "wingetId": "Mine.App", "displayName": "Mine" } ] }""");

        var result = Store().Load();

        Assert.Equal(CatalogOrigin.File, result.Origin);
        Assert.Equal("Mine.App", Assert.Single(result.Apps).WingetId);
    }

    [Fact]
    public void A_broken_file_keeps_the_builtin_catalog_and_explains_why()
    {
        WriteCatalog("{ oops");

        var result = Store().Load();

        Assert.Equal(CatalogOrigin.Builtin, result.Origin);
        Assert.Equal(Builtin, result.Apps);
        Assert.Contains("built-in catalog", result.Warning);
    }

    [Fact]
    public void Skipped_rows_are_surfaced_as_a_warning()
    {
        WriteCatalog("""
            { "version": 1, "apps": [
              { "wingetId": "Good.One", "displayName": "Good" },
              { "displayName": "Broken" } ] }
            """);

        var result = Store().Load();

        Assert.Equal(CatalogOrigin.File, result.Origin);
        Assert.Contains("Skipped 1", result.Warning);
    }
}

/// <summary>The example file shipped in docs/ is copied by hand into %APPDATA% by anyone adopting
/// the feature, so a typo in it is a support problem. Tested like code.</summary>
public class ExampleCustomizationFileTests
{
    private static readonly IReadOnlyList<CuratedApp> Base = new[]
    {
        new CuratedApp("Spotify.Spotify", "Spotify", "Media", "S", "spotify"),
        new CuratedApp("Syncthing.Syncthing", "Syncthing", "Utilities", "Y", "syncthing"),
    };

    private static (IReadOnlyList<CuratedApp> Apps, CatalogOverlayStats Stats) Merged()
    {
        var parsed = CatalogOverlay.Parse(File.ReadAllText("example-catalog.custom.json"));
        Assert.True(parsed.Ok, parsed.Error);
        return CatalogOverlay.Apply(Base, parsed.Rows);
    }

    [Fact]
    public void It_parses_despite_the_comments_that_explain_it()
    {
        var (_, stats) = Merged();
        Assert.Equal(0, stats.Skipped);
    }

    [Fact]
    public void It_demonstrates_all_four_verbs()
    {
        var (apps, stats) = Merged();

        Assert.Equal(2, stats.Added);        // Blender, LightBurn
        Assert.Equal(1, stats.Overridden);   // Spotify's category
        Assert.Equal(1, stats.Removed);      // Syncthing

        Assert.True(Assert.Single(apps, a => a.WingetId == "LightBurnSoftware.LightBurn").Pinned);
        Assert.Equal("Media & music", Assert.Single(apps, a => a.WingetId == "Spotify.Spotify").Category);
        Assert.Equal("spotify", Assert.Single(apps, a => a.WingetId == "Spotify.Spotify").IconKey);  // inherited
        Assert.DoesNotContain(apps, a => a.WingetId == "Syncthing.Syncthing");
    }
}

/// <summary>The static catalog the rest of the app reads. These tests mutate global state, so each
/// one restores the built-in list afterwards.</summary>
[Collection(CatalogCollection.Name)]
public sealed class CuratedAppCatalogTests : IDisposable
{
    public void Dispose() => CuratedAppCatalog.ResetToBuiltin();

    [Fact]
    public void Defaults_to_the_builtin_list()
    {
        CuratedAppCatalog.ResetToBuiltin();

        Assert.Equal(CuratedAppCatalog.Builtin, CuratedAppCatalog.All);
    }

    [Fact]
    public void The_builtin_list_has_no_duplicate_ids()
    {
        var duplicates = CuratedAppCatalog.Builtin
            .GroupBy(a => a.WingetId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void Every_builtin_app_has_an_id_a_name_and_a_category()
    {
        Assert.All(CuratedAppCatalog.Builtin, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(a.WingetId));
            Assert.False(string.IsNullOrWhiteSpace(a.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(a.Category));
        });
    }

    [Fact]
    public void The_builtin_list_survives_a_round_trip_through_the_file_format()
    {
        var reparsed = CatalogFile.Parse(CatalogFile.Serialize(CuratedAppCatalog.Builtin));

        Assert.True(reparsed.Ok);
        Assert.Equal(CuratedAppCatalog.Builtin, reparsed.Apps);
    }

    [Fact]
    public void Applying_a_catalog_reindexes_lookups_and_icons()
    {
        CuratedAppCatalog.Apply(new[]
        {
            new CuratedApp("New.App", "New App", "Fresh", "*", "new-icon", "winget", "New Co"),
        });

        Assert.Equal("New App", CuratedAppCatalog.ByWingetId("New.App")?.DisplayName);
        Assert.Equal("new-icon", CuratedAppCatalog.IconKeysById["New.App"]);
        Assert.Equal(new[] { "Fresh" }, CuratedAppCatalog.Categories);
        // The old catalog is gone, not merged.
        Assert.Null(CuratedAppCatalog.ByWingetId("Brave.Brave"));
    }

    [Fact]
    public void Lookup_by_id_ignores_case_and_tolerates_nothing_to_look_up()
    {
        CuratedAppCatalog.ResetToBuiltin();

        Assert.NotNull(CuratedAppCatalog.ByWingetId("brave.brave"));
        Assert.Null(CuratedAppCatalog.ByWingetId("Not.In.Catalog"));
        Assert.Null(CuratedAppCatalog.ByWingetId(null));
        Assert.Null(CuratedAppCatalog.ByWingetId(""));
    }

    [Fact]
    public void A_repeated_id_resolves_to_the_last_one_so_a_file_can_override_an_entry()
    {
        CuratedAppCatalog.Apply(new[]
        {
            new CuratedApp("Dup.App", "First", "A", ""),
            new CuratedApp("Dup.App", "Second", "B", ""),
        });

        Assert.Equal("Second", CuratedAppCatalog.ByWingetId("Dup.App")?.DisplayName);
    }

    [Fact]
    public void Apps_without_art_are_absent_from_the_icon_index_rather_than_mapped_to_nothing()
    {
        CuratedAppCatalog.Apply(new[]
        {
            new CuratedApp("With.Art", "With", "A", "*", "some-icon"),
            new CuratedApp("Without.Art", "Without", "A", "*"),
        });

        Assert.True(CuratedAppCatalog.IconKeysById.ContainsKey("With.Art"));
        Assert.False(CuratedAppCatalog.IconKeysById.ContainsKey("Without.Art"));
    }

    [Fact]
    public void ToResult_puts_the_vendor_in_Publisher_not_the_category()
    {
        var app = new CuratedApp("Foo.Bar", "Foo", "Utilities", "*", "", "winget", "Foo Inc");

        var result = CuratedAppCatalog.ToResult(app);

        Assert.Equal("Foo Inc", result.Publisher);
        Assert.Equal("Foo.Bar", result.Id);
        Assert.Equal("winget", result.Source);
        Assert.Equal("", result.Version);        // winget resolves the newest at install time
    }

    [Fact]
    public void ToResult_leaves_Publisher_null_when_no_vendor_is_recorded()
    {
        var result = CuratedAppCatalog.ToResult(new CuratedApp("Foo.Bar", "Foo", "Utilities", "*"));

        Assert.Null(result.Publisher);
    }
}

/// <summary>A tile recovers its curated details by id, which is what replaced smuggling the category
/// through the Publisher field.</summary>
[Collection(CatalogCollection.Name)]
public sealed class AppTileCatalogTests : IDisposable
{
    public void Dispose() => CuratedAppCatalog.ResetToBuiltin();

    private static AppTileViewModel Tile(Winstall.Models.PackageSearchResult package) =>
        new(package, new StubTileHost());

    [Fact]
    public void A_catalog_app_shows_its_curated_category_and_vendor()
    {
        CuratedAppCatalog.Apply(new[]
        {
            new CuratedApp("Foo.Bar", "Foo", "Maker & creative", "*", "", "winget", "Foo Inc", "https://foo.example"),
        });

        var tile = Tile(new Winstall.Models.PackageSearchResult("Foo.Bar", "Foo", "", "winget", null, "*"));

        Assert.Equal("Maker & creative", tile.Category);
        Assert.Equal("Foo Inc", tile.Vendor);
        Assert.True(tile.HasVendor);
        Assert.Equal("https://foo.example", tile.AboutUrl);
        Assert.True(tile.HasAboutUrl);
    }

    [Fact]
    public void A_search_hit_for_a_catalog_app_picks_up_the_curated_category_too()
    {
        CuratedAppCatalog.Apply(new[] { new CuratedApp("Foo.Bar", "Foo", "Developer", "*") });

        // A live winget hit reports its own publisher; the curated category should still win.
        var tile = Tile(new Winstall.Models.PackageSearchResult("Foo.Bar", "Foo", "2.0", "winget", "Someone Else", ""));

        Assert.Equal("Developer", tile.Category);
        Assert.Equal("Someone Else", tile.Vendor);
    }

    [Fact]
    public void An_unknown_app_falls_back_to_the_package_managers_publisher()
    {
        CuratedAppCatalog.Apply(new[] { new CuratedApp("Foo.Bar", "Foo", "Developer", "*") });

        var tile = Tile(new Winstall.Models.PackageSearchResult("random-choco-pkg", "Random", "1.0", "chocolatey", "Some Vendor", ""));

        Assert.Equal("Some Vendor", tile.Category);   // nothing curated, so the sub-label shows the vendor
        Assert.Equal("Some Vendor", tile.Vendor);
        Assert.False(tile.HasAboutUrl);
    }

    [Fact]
    public void A_package_with_no_publisher_at_all_reports_empty_rather_than_null()
    {
        CuratedAppCatalog.Apply(new[] { new CuratedApp("Other.App", "Other", "A", "*") });

        var tile = Tile(new Winstall.Models.PackageSearchResult("unknown", "Unknown", "1.0", "winget", null, ""));

        Assert.Equal("", tile.Category);
        Assert.False(tile.HasVendor);
    }
}

/// <summary>Invariants the hand-maintained built-in list has to keep. The winget ids themselves are
/// verified with `winget show --id &lt;id&gt; --exact` when an app is added; these guard the shape.</summary>
public class BuiltinCatalogTests
{
    [Fact]
    public void Every_app_has_an_id_a_name_a_category_and_something_to_draw()
    {
        foreach (var app in CuratedAppCatalog.Builtin)
        {
            Assert.False(string.IsNullOrWhiteSpace(app.WingetId), $"{app.DisplayName} has no id.");
            Assert.False(string.IsNullOrWhiteSpace(app.DisplayName), $"{app.WingetId} has no name.");
            Assert.False(string.IsNullOrWhiteSpace(app.Category), $"{app.WingetId} has no category.");
            // With neither bundled art nor a glyph a tile renders empty.
            Assert.False(string.IsNullOrWhiteSpace(app.Glyph) && string.IsNullOrWhiteSpace(app.IconKey),
                $"{app.WingetId} has neither an icon nor a glyph.");
        }
    }

    [Fact]
    public void No_duplicate_ids()
    {
        var dupes = CuratedAppCatalog.Builtin
            .GroupBy(a => a.WingetId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(dupes.Count == 0, $"Duplicate ids: {string.Join(", ", dupes)}");
    }

    /// <summary>The starter set ships nothing held. A hold is one person's policy about one
    /// machine, and it belongs in their catalog.custom.json - not in a list every install gets.
    /// This is the test that keeps a personal decision from riding along in a release.</summary>
    [Fact]
    public void No_app_ships_held()
    {
        var pinned = CuratedAppCatalog.Builtin.Where(a => a.Pinned).Select(a => a.WingetId).ToList();
        Assert.True(pinned.Count == 0, $"Ships pinned: {string.Join(", ", pinned)}");
    }

    /// <summary>Kept deliberately short: the starter set is a first-run impression, not a catalog.
    /// If this fails because the list grew, the right fix is usually a customization file.</summary>
    [Fact]
    public void Stays_a_starter_set_rather_than_a_curated_collection()
    {
        Assert.InRange(CuratedAppCatalog.Builtin.Count, 10, 40);
    }

    /// <summary>Every category stays non-empty and known - a typo'd category string would otherwise
    /// silently create a one-app group in the UI.</summary>
    [Fact]
    public void No_app_lands_in_an_unexpected_category()
    {
        string[] known =
        [
            "Browsers", "Communication", "Media", "Office & productivity", "Security",
            "Developer", "Utilities", "Maker & creative", "Gaming",
        ];
        var strays = CuratedAppCatalog.Builtin.Select(a => a.Category).Distinct()
            .Where(c => !known.Contains(c)).ToList();
        Assert.True(strays.Count == 0, $"Unexpected categories: {string.Join(", ", strays)}");
    }
}
