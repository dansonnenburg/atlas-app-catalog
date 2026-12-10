using Atlas;
using Avalonia.Headless.XUnit;
using Winstall.Models;
using Winstall.Services;
using Xunit;

namespace Atlas.Tests;

/// <summary>An app installed for all users cannot be updated by an unelevated winget, and until this
/// feature nothing said so.
///
/// The failure was invisible from winget's output: unelevated winget can only install per-user, so it
/// passes <c>MSIINSTALLPERUSER=1</c>, and an MSI whose app is already installed machine-wide refuses
/// in its own launch conditions (1603 -&gt; <c>0x8A150049</c>). Atlas reported "winget reported error
/// 0x8A150049" six times in a row and left the user with no idea that one UAC prompt was the fix.
/// Verified on five machine-scope MSI apps 2026-12-09; <c>--scope machine</c> does not help.</summary>
public class ElevationScopeTests
{
    /// <summary>Elevated, nothing is out of reach - so the check must not claim otherwise, or an
    /// elevated Atlas would skip every machine-wide app it is perfectly able to update.</summary>
    [Fact]
    public void Nothing_needs_elevation_when_already_elevated() =>
        Assert.False(MachineScopeDetector.NeedsElevationToUpdate("Blender", isElevated: true));

    /// <summary>No name, no claim. The name comes from winget's output, which can be blank for a
    /// package it matched by id alone, and "needs admin" must never be the guess we make on nothing.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_app_with_no_display_name_is_never_assumed_to_need_elevation(string? name) =>
        Assert.False(MachineScopeDetector.NeedsElevationToUpdate(name, isElevated: false));

    /// <summary>A name nothing on this box is registered under cannot be machine-scoped. Guards the
    /// direction of the match: an implementation that returned true on "not found" would skip every
    /// update.</summary>
    [Fact]
    public void An_app_that_is_not_installed_is_not_machine_scoped() =>
        Assert.False(MachineScopeDetector.IsMachineScoped("Atlas Test No Such App 7f3a1c"));

    /// <summary>The bulk scan backs the per-app check, so the two must agree. Whatever this machine
    /// actually has installed, every name the set reports has to pass the single-app predicate.</summary>
    [Fact]
    public void The_bulk_scan_agrees_with_the_per_app_check()
    {
        var names = MachineScopeDetector.MachineOnlyDisplayNames();

        foreach (var name in names)
            Assert.True(MachineScopeDetector.IsMachineScoped(name), name);
    }

    /// <summary>"Update all" must leave these alone. Queueing them is what produced a wall of
    /// failures: each one downloads an installer, runs it, and comes back with an opaque code.</summary>
    [Theory]
    [InlineData(true, false, false, false, true)]  // outdated, idle, reachable -> update it
    [InlineData(true, false, false, true, false)]  // outdated but needs admin -> leave it alone
    [InlineData(true, true, false, true, false)]   // held AND needs admin -> still left alone
    public void Update_all_leaves_apps_that_need_administrator_rights_alone(
        bool updateAvailable, bool isPinned, bool busy, bool needsAdmin, bool expected) =>
        Assert.Equal(expected,
            AppCatalogViewModel.IsAutoUpdateTarget(updateAvailable, isPinned, busy, needsAdmin));

    /// <summary>A skip is not a failure: nothing ran and nothing changed, and the batch summary has to
    /// be able to tell the user which of the two happened.</summary>
    [Fact]
    public void A_skip_is_neither_success_nor_failure()
    {
        var skip = ActionResult.Skip("Needs administrator rights.");

        Assert.True(skip.Skipped);
        Assert.False(skip.Success);
        Assert.False(ActionResult.Fail("boom").Skipped);
        Assert.False(ActionResult.Ok("done").Skipped);
    }

    /// <summary>The two codes behind the real-world failures. Before this they fell through to
    /// "winget reported error 0x8A150049", which names the problem to nobody.</summary>
    [Theory]
    [InlineData(unchecked((int)0x8A150049))]
    [InlineData(unchecked((int)0x8A150030))]
    public void The_elevation_codes_say_what_to_do(int code)
    {
        var text = WingetExitCodes.Describe(code);

        Assert.Contains("administrator", text);
        Assert.DoesNotContain("0x", text);
    }

    /// <summary>Only winget-family upgrades are pre-flighted. Chocolatey refuses every operation
    /// unelevated and has its own blanket notice, and an install or uninstall is not the case this
    /// check is about - claiming otherwise would block work that succeeds.</summary>
    [AvaloniaFact]
    public void Only_winget_upgrades_are_pre_flighted()
    {
        var choco = Tile("chocolatey");
        var winget = Tile("winget");

        Assert.Null(PackageOperationExecutor.WhyUpdateCannotRun(
            new AppOperation(choco, DeployOperation.Upgrade)));
        Assert.Null(PackageOperationExecutor.WhyUpdateCannotRun(
            new AppOperation(winget, DeployOperation.Install)));
        Assert.Null(PackageOperationExecutor.WhyUpdateCannotRun(
            new AppOperation(winget, DeployOperation.Uninstall)));
    }

    /// <summary>A blocked row says what is in the way instead of offering an Update that cannot land,
    /// and drops out of the amber "act on this" state - the work is not the user's to do by clicking
    /// Update again.</summary>
    [AvaloniaFact]
    public void A_blocked_row_says_it_needs_admin_instead_of_offering_an_update()
    {
        var tile = Tile("winget");
        tile.SetInstalled(true, "1.0");
        tile.SetUpdate(true, "2.0");

        Assert.True(tile.NeedsUpdate);

        tile.NeedsAdminToUpdate = true;

        Assert.False(tile.NeedsUpdate);
        Assert.Contains("Needs admin", tile.StatusText);
    }

    /// <summary>One notice covers both reasons, and names the one that applies: the user's next step
    /// is the same single UAC prompt, but what it unblocks is not.</summary>
    [AvaloniaFact]
    public void The_notice_counts_the_apps_that_cannot_be_updated()
    {
        var catalog = new AppCatalogViewModel { NeedsAdminCount = 3 };

        Assert.True(catalog.ShowElevationNotice);
        Assert.Contains("3 apps", catalog.ElevationNoticeText);
        Assert.Contains("all users", catalog.ElevationNoticeText);

        catalog.NeedsAdminCount = 1;
        Assert.Contains("1 app is", catalog.ElevationNoticeText);
    }

    /// <summary>Dismissal still wins, and the count alone must not resurrect it for the rest of the
    /// run - the notice is a one-off, not a nag.</summary>
    [AvaloniaFact]
    public void Dismissing_still_hides_the_notice_when_apps_need_admin()
    {
        var catalog = new AppCatalogViewModel { NeedsAdminCount = 2 };

        catalog.DismissElevationNoticeCommand.Execute(null);

        Assert.False(catalog.ShowElevationNotice);
        Assert.True(catalog.NeedsElevationForAnything);
    }

    private static AppTileViewModel Tile(string source) =>
        new(new PackageSearchResult("Test.App", "Test App", "1.0", source, null, "2.0"), new StubTileHost());
}
