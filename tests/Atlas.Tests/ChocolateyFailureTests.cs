using Winstall.Services;
using Xunit;

namespace Atlas.Tests;

/// <summary>A failed choco run must name its real cause. Every failure used to end with "Chocolatey
/// actions require an elevated process", including a broken dependency elsewhere in the lib folder
/// and a package whose script points at a misnamed MSI (both seen live on paint.net 5.2.1).</summary>
public class ChocolateyFailureTests
{
    [Fact]
    public void A_missing_dependency_is_named_and_not_blamed_on_elevation()
    {
        var output = new[]
        {
            "You have paint.net v5.1.12 installed. Version 5.2.1 is available based on your source(s).",
            "[NuGet] One or more unresolved package dependency constraints detected in the Chocolatey lib folder.",
            "Unable to resolve dependency 'telegram.install'. Source(s) used: 'https://community.chocolatey.org/api/v2/'.",
            "Chocolatey upgraded 0/1 packages. 1 packages failed.",
        };

        var message = ChocolateyPackageSource.DescribeFailure(1, "upgrade paint.net", output);

        Assert.StartsWith("choco exited with code 1 (upgrade paint.net).", message);
        Assert.Contains("'telegram.install'", message);
        Assert.Contains("choco install telegram.install --skip-powershell", message);
        Assert.DoesNotContain("elevated process", message);
    }

    [Fact]
    public void A_package_that_cannot_find_its_own_msi_is_called_a_broken_package()
    {
        var output = new[]
        {
            "WARNING: MSI could not be found - it is possibly corrupt or not an MSI at all.",
            "The upgrade of paint.net was NOT successful.",
        };

        var message = ChocolateyPackageSource.DescribeFailure(1619, "upgrade paint.net", output);

        Assert.Contains("package is broken", message);
        Assert.Contains("--skip-powershell", message);
        Assert.DoesNotContain("elevated", message);
    }

    [Fact]
    public void Exit_1619_alone_is_enough_to_spot_a_broken_package() =>
        Assert.Contains("package is broken",
            ChocolateyPackageSource.DescribeFailure(1619, "upgrade x", System.Array.Empty<string>()));

    [Theory]
    [InlineData("Chocolatey detected you are not running from an elevated command shell")]
    [InlineData(@"Access to the path 'C:\ProgramData\chocolatey\lib-bad' is denied.")]
    public void Elevation_is_blamed_only_when_choco_says_so(string line)
    {
        var message = ChocolateyPackageSource.DescribeFailure(1, "upgrade x", new[] { line });
        Assert.Contains("needs an elevated process", message);
    }

    [Fact]
    public void An_unknown_failure_points_at_the_chocolatey_log()
    {
        var message = ChocolateyPackageSource.DescribeFailure(1, "upgrade x", new[] { "something else" });
        Assert.Equal(@"choco exited with code 1 (upgrade x). See C:\ProgramData\chocolatey\logs\chocolatey.log for details.", message);
    }
}
