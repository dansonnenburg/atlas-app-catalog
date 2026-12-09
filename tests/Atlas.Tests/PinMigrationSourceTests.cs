using System.Linq;
using Xunit;

namespace Atlas.Tests;

/// <summary>Where the default pins are read FROM. This is the part that is easy to get wrong and
/// impossible to notice: %APPDATA%\Atlas\catalog.json is seeded once and never refreshed, so on
/// every existing install the "loaded catalog" is an older build's list. A default pin read only
/// from there would reach brand-new installs and nobody else - which is precisely how a catalog
/// change went invisible on the dev machine before.</summary>
public class PinMigrationSourceTests
{
    [Fact]
    public void The_defaults_come_from_the_compiled_in_list_not_just_the_loaded_catalog()
    {
        // Simulate a machine whose catalog.json predates the pin: same app, Pinned = false.
        var stale = new[]
        {
            new CuratedApp("LightBurnSoftware.LightBurn", "LightBurn", "Maker & creative", "L"),
            new CuratedApp("VideoLAN.VLC", "VLC", "Media", "V"),
        };
        CuratedAppCatalog.Apply(stale);
        try
        {
            Assert.False(CuratedAppCatalog.All.Single(a => a.WingetId.StartsWith("LightBurn")).Pinned);

            // Still found, because Builtin carries the shipped policy.
            Assert.Contains("LightBurnSoftware.LightBurn", PinMigration.DefaultPinnedIds());
        }
        finally
        {
            CuratedAppCatalog.Apply(CuratedAppCatalog.Builtin);
        }
    }

    [Fact]
    public void A_user_pinned_app_in_their_own_catalog_file_is_honoured_too()
    {
        var custom = new[]
        {
            new CuratedApp("Contoso.Thing", "Thing", "Other", "T", "", "winget", "", "", true),
        };
        CuratedAppCatalog.Apply(custom);
        try
        {
            var defaults = PinMigration.DefaultPinnedIds().ToList();
            Assert.Contains("Contoso.Thing", defaults);                  // from the file
            Assert.Contains("LightBurnSoftware.LightBurn", defaults);    // from the build
        }
        finally
        {
            CuratedAppCatalog.Apply(CuratedAppCatalog.Builtin);
        }
    }

    [Fact]
    public void The_same_app_pinned_in_both_places_is_listed_once()
    {
        var defaults = PinMigration.DefaultPinnedIds().ToList();
        Assert.Equal(defaults.Count, defaults.Distinct(System.StringComparer.OrdinalIgnoreCase).Count());
    }
}
