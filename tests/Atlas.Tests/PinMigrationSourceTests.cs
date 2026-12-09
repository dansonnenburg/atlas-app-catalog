using System.Linq;
using Xunit;

namespace Atlas.Tests;

/// <summary>Where the default pins are read FROM. This is the part that is easy to get wrong and
/// impossible to notice.
///
/// Two sources, because either can be stale. The compiled-in list is the shipped policy. The
/// loaded catalog is the merged one - base plus %APPDATA%\Atlas\catalog.custom.json - and since
/// the starter set ships nothing held, a hold now normally arrives from there. A machine whose
/// catalog.json predates a pin would miss it if only the loaded catalog were read; a hold written
/// in a customization file would be missed if only the compiled list were read. Hence the
/// union.</summary>
[Collection(CatalogCollection.Name)]
public class PinMigrationSourceTests
{
    [Fact]
    public void A_hold_written_in_a_customization_file_is_honoured()
    {
        var custom = new[]
        {
            new CuratedApp("LightBurnSoftware.LightBurn", "LightBurn", "Maker & creative", "L",
                "", "winget", "", "", true),
            new CuratedApp("VideoLAN.VLC", "VLC", "Media", "V"),
        };
        CuratedAppCatalog.Apply(custom);
        try
        {
            Assert.Contains("LightBurnSoftware.LightBurn", PinMigration.DefaultPinnedIds());
            Assert.DoesNotContain("VideoLAN.VLC", PinMigration.DefaultPinnedIds());
        }
        finally
        {
            CuratedAppCatalog.Apply(CuratedAppCatalog.Builtin);
        }
    }

    /// <summary>The compiled list is still read, so a default pin added to a future build reaches a
    /// machine whose own catalog file predates it. The starter set has no pins today, which is why
    /// this test supplies one rather than naming a real app.</summary>
    [Fact]
    public void The_compiled_in_list_is_a_source_too_even_when_the_loaded_catalog_lacks_the_pin()
    {
        var shipped = new[]
        {
            new CuratedApp("Contoso.Held", "Held", "Other", "H", "", "winget", "", "", true),
        };
        var stale = new[]
        {
            new CuratedApp("Contoso.Held", "Held", "Other", "H"),   // same app, not pinned
        };
        CuratedAppCatalog.Apply(stale);
        try
        {
            Assert.False(CuratedAppCatalog.All.Single().Pinned);
            Assert.Contains("Contoso.Held", PinMigration.DefaultPinnedIds(shipped));
        }
        finally
        {
            CuratedAppCatalog.Apply(CuratedAppCatalog.Builtin);
        }
    }

    [Fact]
    public void The_starter_set_contributes_no_default_pins()
    {
        CuratedAppCatalog.Apply(CuratedAppCatalog.Builtin);
        Assert.Empty(PinMigration.DefaultPinnedIds());
    }

    [Fact]
    public void The_same_app_pinned_in_both_places_is_listed_once()
    {
        var both = new[]
        {
            new CuratedApp("Contoso.Held", "Held", "Other", "H", "", "winget", "", "", true),
        };
        CuratedAppCatalog.Apply(both);
        try
        {
            var defaults = PinMigration.DefaultPinnedIds(both).ToList();
            Assert.Equal(defaults.Count, defaults.Distinct(System.StringComparer.OrdinalIgnoreCase).Count());
            Assert.Single(defaults);
        }
        finally
        {
            CuratedAppCatalog.Apply(CuratedAppCatalog.Builtin);
        }
    }
}
