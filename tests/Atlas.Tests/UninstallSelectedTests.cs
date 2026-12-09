using Xunit;

namespace Atlas.Tests;

/// <summary>The rule behind "Uninstall selected": which of the ticked tiles the bulk command acts
/// on. Pure, so it runs without winget or a window.</summary>
public class UninstallSelectedTests
{
    [Theory]
    // selected + installed + idle is the only combination that gets uninstalled.
    [InlineData(true, true, false, true)]
    // Not ticked: never touched, however installed it is.
    [InlineData(false, true, false, false)]
    // Ticked but not installed: skipped, not failed - a mixed selection is normal.
    [InlineData(true, false, false, false)]
    // Already mid-operation: leave it to the queue rather than double-queueing it.
    [InlineData(true, true, true, false)]
    [InlineData(false, false, false, false)]
    public void Only_selected_installed_idle_tiles_are_uninstalled(
        bool isSelected, bool isInstalled, bool busy, bool expected) =>
        Assert.Equal(expected, AppCatalogViewModel.IsUninstallTarget(isSelected, isInstalled, busy));
}
