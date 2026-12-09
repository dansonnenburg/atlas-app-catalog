using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Atlas.Tests;

/// <summary>Clicking the "N updates available" chip filters the catalog down to the outdated apps.
///
/// The rule it has to hold is that this is a VIEW filter only: the badge counts and "Update all"
/// are selected from the full tile list, so looking at a subset must never change what an update
/// run would take. That is the part worth locking down - the filtering itself is the easy half.</summary>
public class UpdateFilterTests
{
    private static List<(string Name, IReadOnlyList<string> Items)> Groups() => new()
    {
        ("Browsers", new[] { "firefox!", "chrome" }),
        ("Media", new[] { "vlc", "obs" }),          // nothing outdated here
        ("Tools", new[] { "git!" }),
    };

    // "!" marks an item the predicate matches, so the fixture reads at a glance.
    private static bool Outdated(string s) => s.EndsWith("!");

    private static List<(string Name, IReadOnlyList<string> Items)> Filter(bool on) =>
        AppCatalogViewModel.FilterGroups(Groups(), on, Outdated);

    [Fact]
    public void Off_keeps_every_group_and_item()
    {
        var kept = Filter(false);
        Assert.Equal(new[] { "Browsers", "Media", "Tools" }, kept.Select(g => g.Name));
        Assert.Equal(5, kept.Sum(g => g.Items.Count));
    }

    [Fact]
    public void On_keeps_only_the_matching_items()
    {
        var kept = Filter(true);
        Assert.All(kept.SelectMany(g => g.Items), i => Assert.True(Outdated(i)));
        Assert.Equal(new[] { "firefox!", "git!" }, kept.SelectMany(g => g.Items));
    }

    /// <summary>A category with nothing outdated in it is dropped, not shown as an empty header.</summary>
    [Fact]
    public void On_drops_a_group_that_empties_out()
        => Assert.DoesNotContain("Media", Filter(true).Select(g => g.Name));

    /// <summary>Toggling must not reshuffle the category rail under the user.</summary>
    [Fact]
    public void Group_order_is_preserved()
        => Assert.Equal(new[] { "Browsers", "Tools" }, Filter(true).Select(g => g.Name));

    [Fact]
    public void On_with_nothing_matching_yields_nothing()
        => Assert.Empty(AppCatalogViewModel.FilterGroups(Groups(), true, _ => false));

    /// <summary>The whole point of the filter being a view concern: hiding apps must not shrink the
    /// badge count or the set "Update all" would act on. Both are read off the unfiltered tile list,
    /// so this asserts the counts survive a toggle.
    ///
    /// Synchronous body under AvaloniaFact on purpose: the view model kicks off detection in its
    /// constructor, and holding the dispatcher keeps that continuation from landing mid-test.</summary>
    [AvaloniaFact]
    public void Filtering_the_view_does_not_change_the_update_count()
    {
        var vm = new AppCatalogViewModel();
        var tiles = vm.Categories.SelectMany(c => c.Apps).ToList();
        Assert.NotEmpty(tiles);

        // Badge two apps by hand, so the test does not depend on what this machine has installed.
        tiles[0].SetInstalled(true, "1.0");
        tiles[0].SetUpdate(true, "2.0");
        tiles[^1].SetInstalled(true, "1.0");
        tiles[^1].SetUpdate(true, "2.0");
        var badged = tiles.Count(t => t.UpdateAvailable);

        vm.ToggleUpdatesOnlyCommand.Execute(null);

        Assert.True(vm.UpdatesOnly);
        var shown = vm.Categories.SelectMany(c => c.Apps).ToList();
        Assert.Equal(badged, shown.Count);
        Assert.All(shown, t => Assert.True(t.UpdateAvailable));
        // The tiles themselves are reused, not rebuilt - a rebuild would lose detected state.
        Assert.Contains(tiles[0], shown);

        vm.ToggleUpdatesOnlyCommand.Execute(null);
        Assert.False(vm.UpdatesOnly);
        Assert.Equal(tiles.Count, vm.Categories.SelectMany(c => c.Apps).Count());
    }

    /// <summary>The rail leads with "All apps", holding every tile the real categories hold between
    /// them - and the grid must NOT gain that entry, or it would draw every app twice.</summary>
    [AvaloniaFact]
    public void The_rail_leads_with_an_all_apps_category()
    {
        var vm = new AppCatalogViewModel();

        Assert.Equal(AppCatalogViewModel.AllCategoryName, vm.RailCategories[0].Name);
        Assert.Equal(vm.Categories.Sum(c => c.Apps.Count), vm.RailCategories[0].Apps.Count);
        Assert.Equal(vm.Categories.Count + 1, vm.RailCategories.Count);
        Assert.DoesNotContain(AppCatalogViewModel.AllCategoryName, vm.Categories.Select(c => c.Name));
        // It is what the explorer opens on, so the first thing you see is the whole catalog.
        Assert.Equal(AppCatalogViewModel.AllCategoryName, vm.SelectedCategory?.Name);
    }

    /// <summary>"All apps" is built from the filtered categories, so it narrows with them rather than
    /// quietly staying the one place the whole catalog is still visible.</summary>
    [AvaloniaFact]
    public void All_apps_follows_the_updates_filter()
    {
        var vm = new AppCatalogViewModel();
        var tiles = vm.Categories.SelectMany(c => c.Apps).ToList();
        tiles[^1].SetInstalled(true, "1.0");
        tiles[^1].SetUpdate(true, "2.0");

        vm.ToggleUpdatesOnlyCommand.Execute(null);

        var all = vm.RailCategories[0];
        Assert.Equal(AppCatalogViewModel.AllCategoryName, all.Name);
        Assert.All(all.Apps, t => Assert.True(t.UpdateAvailable));
        Assert.Equal(vm.Categories.Sum(c => c.Apps.Count), all.Apps.Count);
    }

    /// <summary>The explorer detail pane must never be left pointing at a hidden app.</summary>
    [AvaloniaFact]
    public void The_selected_app_stays_inside_the_filtered_view()
    {
        var vm = new AppCatalogViewModel();
        var tiles = vm.Categories.SelectMany(c => c.Apps).ToList();
        tiles[^1].SetInstalled(true, "1.0");
        tiles[^1].SetUpdate(true, "2.0");

        vm.SelectedApp = tiles[0];      // not outdated, so the filter will hide it
        vm.ToggleUpdatesOnlyCommand.Execute(null);

        Assert.NotNull(vm.SelectedApp);
        Assert.Contains(vm.SelectedApp!, vm.Categories.SelectMany(c => c.Apps));
    }
}
