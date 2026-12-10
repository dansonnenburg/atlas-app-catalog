using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using Winstall.Models;
using Xunit;

namespace Atlas.Tests;

/// <summary>Saving settings must not re-scan the machine.
///
/// It used to: ApplySettings fired RefreshInstalledAsync, which asks every package manager on the box
/// what is installed and what is outdated - 7-11s in the real log, on every save. Nothing in the
/// settings panel can change what is installed; pins and exclusions only change what is SHOWN. So the
/// last scan is still valid and only the derivation needs redoing.
///
/// These tests pin the observable consequence rather than the implementation: a recompute is
/// synchronous, so the counts are right the moment ApplySettings returns. A background rescan could
/// not be, which is what made the old behaviour feel slow.</summary>
public class ApplySettingsTests
{
    /// <summary>A scan result with one outdated app, built for whichever app the catalog actually
    /// ships - hard-coding an id would break the day the starter set changes.</summary>
    private static (AppCatalogViewModel Vm, string Id) WithOneOutdatedApp()
    {
        var vm = new AppCatalogViewModel();
        var id = vm.Categories.SelectMany(c => c.Apps).First().Id;

        vm.SeedDetection(
            new Dictionary<string, string> { [id] = "1.0" },
            new Dictionary<string, PackageUpgrade>
            {
                [id] = new PackageUpgrade(id, id, "1.0", "2.0", "winget"),
            });

        return (vm, id);
    }

    [AvaloniaFact]
    public void A_seeded_scan_badges_the_outdated_app()
    {
        var (vm, _) = WithOneOutdatedApp();

        Assert.Equal(1, vm.UpdateCount);
        Assert.Equal(0, vm.HeldCount);
    }

    /// <summary>The headline: holding an app through a settings save is reflected immediately, with no
    /// rescan in between. A held app still badges - that is the point of a hold - so UpdateCount stays
    /// 1 and HeldCount becomes 1.</summary>
    [AvaloniaFact]
    public void Saving_a_pin_updates_the_counts_without_a_rescan()
    {
        var (vm, id) = WithOneOutdatedApp();

        var settings = new AppCatalogSettings();
        settings.Pins.Add(id);
        vm.ApplySettings(settings);

        Assert.Equal(1, vm.UpdateCount);
        Assert.Equal(1, vm.HeldCount);
    }

    /// <summary>An exclusion means "stop telling me about this app", so the badge goes away entirely -
    /// again without asking a package manager anything.</summary>
    [AvaloniaFact]
    public void Saving_an_exclusion_clears_the_badge_without_a_rescan()
    {
        var (vm, id) = WithOneOutdatedApp();

        var settings = new AppCatalogSettings();
        settings.Exclusions.Add(id);
        vm.ApplySettings(settings);

        Assert.Equal(0, vm.UpdateCount);
        Assert.Equal(0, vm.HeldCount);
    }

    /// <summary>Unholding has to work the same way round, or a hold would be one-way until the next
    /// full scan.</summary>
    [AvaloniaFact]
    public void Removing_a_pin_is_applied_just_as_directly()
    {
        var (vm, id) = WithOneOutdatedApp();

        var held = new AppCatalogSettings();
        held.Pins.Add(id);
        vm.ApplySettings(held);
        Assert.Equal(1, vm.HeldCount);

        vm.ApplySettings(new AppCatalogSettings());
        Assert.Equal(0, vm.HeldCount);
        Assert.Equal(1, vm.UpdateCount);
    }

    /// <summary>Saving before the first scan has finished must still be safe. There is nothing cached
    /// to derive from, so this falls back to a real refresh; the assertion is only that it does not
    /// throw and leaves the counts coherent.</summary>
    [AvaloniaFact]
    public void Saving_before_any_scan_does_not_throw()
    {
        var vm = new AppCatalogViewModel();

        vm.ApplySettings(new AppCatalogSettings());

        Assert.True(vm.UpdateCount >= 0);
        Assert.True(vm.HeldCount >= 0);
    }
}
