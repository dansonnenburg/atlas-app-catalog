using System.Linq;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Atlas.Tests;

/// <summary>The explorer rail shows an amber badge per category counting the apps that need updating.
///
/// The hard part is not the count, it is that the count is LIVE. Categories are built before
/// detection has run, so a plain computed property with no change notification would render 0
/// forever and the badge would look broken rather than absent. These tests pin the notification
/// path, the held-apps-are-counted rule that keeps the rail reconciling with the toolbar, and the
/// unsubscribe that stops a filter toggle leaking listeners onto reused tiles.
///
/// Synchronous bodies under AvaloniaFact on purpose, as in UpdateFilterTests: the view model kicks
/// off detection in its constructor, and holding the dispatcher keeps that continuation from
/// landing mid-test.</summary>
public class CategoryUpdateCountTests
{
    [AvaloniaFact]
    public void A_category_counts_an_update_that_lands_after_it_was_built()
    {
        var vm = new AppCatalogViewModel();
        var category = vm.Categories.First(c => c.Apps.Count > 0);
        Assert.Equal(0, category.UpdateCount);
        Assert.False(category.HasUpdates);

        // Exactly the ordering that matters: the category already exists, detection flips the tile.
        var raised = 0;
        category.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CatalogCategory.UpdateCount)) raised++;
        };

        category.Apps[0].SetInstalled(true, "1.0");
        category.Apps[0].SetUpdate(true, "2.0");

        Assert.Equal(1, category.UpdateCount);
        Assert.True(category.HasUpdates);
        Assert.True(raised > 0, "the badge never refreshes without a PropertyChanged for UpdateCount");
    }

    /// <summary>Held apps count towards the badge. If they did not, the rail's pills would sum to one
    /// less than the toolbar's "N updates available" and the difference would read as a bug - which
    /// is the reconciliation problem the "N held" chip exists to solve.</summary>
    [AvaloniaFact]
    public void A_held_app_still_counts_towards_the_badge()
    {
        var vm = new AppCatalogViewModel();
        var category = vm.Categories.First(c => c.Apps.Count > 0);
        var tile = category.Apps[0];

        tile.SetInstalled(true, "1.0");
        tile.SetUpdate(true, "2.0");
        tile.IsPinned = true;

        Assert.True(tile.IsHeldUpdate);
        Assert.False(tile.NeedsUpdate);
        Assert.Equal(1, category.UpdateCount);   // still counted, just drawn in slate
    }

    /// <summary>The whole point of the amber pills: they have to add up to the toolbar's count, across
    /// the real categories (not "All apps", which would double every app).</summary>
    [AvaloniaFact]
    public void The_category_badges_sum_to_the_toolbar_update_count()
    {
        var vm = new AppCatalogViewModel();
        var tiles = vm.Categories.SelectMany(c => c.Apps).ToList();

        tiles[0].SetInstalled(true, "1.0");
        tiles[0].SetUpdate(true, "2.0");
        tiles[^1].SetInstalled(true, "1.0");
        tiles[^1].SetUpdate(true, "2.0");
        tiles[^1].IsPinned = true;              // one held, one not: both must count

        var badged = tiles.Count(t => t.UpdateAvailable);
        Assert.Equal(badged, vm.Categories.Sum(c => c.UpdateCount));
        Assert.Equal(badged, vm.RailCategories.First(c => c.Name == AppCatalogViewModel.AllCategoryName).UpdateCount);
    }

    /// <summary>A tile's colour state is two booleans, and they must be mutually exclusive: amber
    /// means "automation will take this", slate means "you chose to hold it".</summary>
    [AvaloniaFact]
    public void Needs_update_and_held_update_are_exclusive()
    {
        var vm = new AppCatalogViewModel();
        var tile = vm.Categories.First(c => c.Apps.Count > 0).Apps[0];

        Assert.False(tile.NeedsUpdate);         // not installed, nothing to update
        Assert.False(tile.IsHeldUpdate);

        tile.SetInstalled(true, "1.0");
        tile.SetUpdate(true, "2.0");
        Assert.True(tile.NeedsUpdate);
        Assert.False(tile.IsHeldUpdate);

        tile.IsPinned = true;
        Assert.False(tile.NeedsUpdate);
        Assert.True(tile.IsHeldUpdate);

        // Held but current: neither colour, because there is no update to describe.
        tile.SetUpdate(false, "");
        Assert.False(tile.NeedsUpdate);
        Assert.False(tile.IsHeldUpdate);
    }

    /// <summary>ApplyFilter builds new categories over the SAME reused tiles, so a dropped category
    /// has to unsubscribe or every toggle adds another dead listener per tile.</summary>
    [AvaloniaFact]
    public void A_disposed_category_stops_listening_to_its_tiles()
    {
        var vm = new AppCatalogViewModel();
        var category = vm.Categories.First(c => c.Apps.Count > 0);
        var tile = category.Apps[0];

        var raised = 0;
        category.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CatalogCategory.UpdateCount)) raised++;
        };

        category.Dispose();
        tile.SetInstalled(true, "1.0");
        tile.SetUpdate(true, "2.0");

        Assert.Equal(0, raised);
    }

    /// <summary>End to end through the real filter path: toggling the chip replaces the categories,
    /// and the fresh ones still report live counts over the tiles they inherited.</summary>
    [AvaloniaFact]
    public void Badges_stay_live_across_a_filter_toggle()
    {
        var vm = new AppCatalogViewModel();
        var tiles = vm.Categories.SelectMany(c => c.Apps).ToList();
        tiles[0].SetInstalled(true, "1.0");
        tiles[0].SetUpdate(true, "2.0");

        vm.ToggleUpdatesOnlyCommand.Execute(null);   // rebuilds Categories + RailCategories
        vm.ToggleUpdatesOnlyCommand.Execute(null);   // and back again

        var category = vm.Categories.First(c => c.Apps.Contains(tiles[0]));
        Assert.Equal(1, category.UpdateCount);

        // A second update on a rebuilt category must still notify.
        var raised = 0;
        category.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(CatalogCategory.UpdateCount)) raised++;
        };
        var other = category.Apps.First(t => !t.UpdateAvailable);
        other.SetInstalled(true, "1.0");
        other.SetUpdate(true, "2.0");

        Assert.Equal(2, category.UpdateCount);
        Assert.True(raised > 0);
    }
}
