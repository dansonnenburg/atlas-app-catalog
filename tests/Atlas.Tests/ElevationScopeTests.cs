using Atlas;
using Avalonia.Headless.XUnit;
using Winstall.Models;
using Winstall.Services;
using Xunit;

namespace Atlas.Tests;

/// <summary>An app installed for all users cannot be updated by an unelevated winget, and until this
/// feature nothing said so.
///
/// The failure was invisible from winget's output: winget passes <c>MSIINSTALLPERUSER=1</c> for a
/// manifest that declares no scope, and an MSI whose app is already installed machine-wide refuses in
/// its own launch conditions (1603 -&gt; <c>0x8A150049</c>). Atlas reported "winget reported error
/// 0x8A150049" six times in a row and explained nothing.
///
/// Measured on five machine-scope WiX apps, 2026-12-09/10: plain upgrade 1603; <c>--scope machine</c>
/// 1603; <b>elevated</b> and plain, still 1603 (the log shows <c>AdminUser = 1</c> AND
/// <c>MSIINSTALLPERUSER = 1</c>); elevated with <c>--custom "ALLUSERS=1 MSIINSTALLPERUSER="</c>, all
/// five exit 0. Elevation alone is not the fix - the override is, and elevation is its
/// precondition.</summary>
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
        Assert.False(MachineScopeDetector.IsMachineScopedMsi("Atlas Test No Such App 7f3a1c"));

    /// <summary>The override is what actually lands the update, so it must be exactly the pair that
    /// was measured to work - and must never be handed to an app that does not need it, where
    /// ALLUSERS=1 would change where the app installs.</summary>
    [Fact]
    public void Only_a_machine_scope_msi_gets_the_all_users_override()
    {
        Assert.Empty(MachineScopeDetector.AllUsersOverrideFor("Atlas Test No Such App 7f3a1c"));
        Assert.Empty(MachineScopeDetector.AllUsersOverrideFor(null));

        foreach (var name in MachineScopeDetector.MachineOnlyMsiDisplayNames())
        {
            Assert.Equal(
                new[] { "--custom", "ALLUSERS=1 MSIINSTALLPERUSER=" },
                MachineScopeDetector.AllUsersOverrideFor(name));
            break;
        }
    }

    /// <summary>The override has to reach the command line winget is actually given, and last, since
    /// msiexec takes the final value of a repeated property.</summary>
    [Fact]
    public void The_override_is_appended_to_the_upgrade_arguments()
    {
        var plain = InstalledPackagesService.BuildUpgradeArguments("Foo.Bar");
        var withOverride = InstalledPackagesService.BuildUpgradeArguments(
            "Foo.Bar", new[] { "--custom", "ALLUSERS=1 MSIINSTALLPERUSER=" });

        Assert.DoesNotContain("--custom", plain);
        Assert.Equal(plain.Count + 2, withOverride.Count);
        Assert.Equal("--custom", withOverride[^2]);
        Assert.Equal("ALLUSERS=1 MSIINSTALLPERUSER=", withOverride[^1]);
    }

    /// <summary>The bulk scan backs the per-app check, so the two must agree. Whatever this machine
    /// actually has installed, every name the set reports has to pass the single-app predicate.</summary>
    [Fact]
    public void The_bulk_scan_agrees_with_the_per_app_check()
    {
        var names = MachineScopeDetector.MachineOnlyMsiDisplayNames();

        foreach (var name in names)
            Assert.True(MachineScopeDetector.IsMachineScopedMsi(name), name);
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

    /// <summary>The two codes behind the real-world failures. Before this they both fell through to
    /// "winget reported error 0x...", which names the problem to nobody.
    ///
    /// They are NOT the same fault, and an earlier version of this test asserted they were: both said
    /// "needs administrator". 0x8A150030 turned out to be Blender's orphaned installer registration -
    /// the ARP entry survived but the Windows Installer product did not, so msiexec /X returns 1605
    /// and no amount of elevation helps. Each code now describes its own cause.</summary>
    [Theory]
    [InlineData(unchecked((int)0x8A150049), "administrator")]
    [InlineData(unchecked((int)0x8A150030), "registration")]
    public void The_failure_codes_say_what_is_actually_wrong(int code, string expected)
    {
        var text = WingetExitCodes.Describe(code);

        Assert.Contains(expected, text);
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

    /// <summary>Since 1.8.0 the banner is about the opposite problem: an Atlas STARTED as
    /// administrator. winget refuses per-user apps from an elevated process (0x8A15007D - how the
    /// Claude Code install failed), so the banner tells the user to open Atlas normally, and it is
    /// silent in the normal case.</summary>
    [AvaloniaFact]
    public void The_notice_appears_only_when_Atlas_itself_runs_elevated()
    {
        var catalog = new AppCatalogViewModel { RunningElevated = false };
        Assert.False(catalog.ShowElevationNotice);

        catalog.RunningElevated = true;
        Assert.True(catalog.ShowElevationNotice);
        Assert.Contains("open it normally", catalog.ElevationNoticeText);
        Assert.Contains("just for you", catalog.ElevationNoticeText);
    }

    /// <summary>Dismissal still wins for the rest of the run - a one-off, not a nag.</summary>
    [AvaloniaFact]
    public void Dismissing_still_hides_the_notice_when_running_elevated()
    {
        var catalog = new AppCatalogViewModel { RunningElevated = true };

        catalog.DismissElevationNoticeCommand.Execute(null);

        Assert.False(catalog.ShowElevationNotice);
    }

    private static AppTileViewModel Tile(string source) =>
        new(new PackageSearchResult("Test.App", "Test App", "1.0", source, null, "2.0"), new StubTileHost());
}
