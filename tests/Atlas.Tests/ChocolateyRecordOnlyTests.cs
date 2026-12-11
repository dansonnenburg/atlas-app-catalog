using System.IO;
using Winstall.Services;
using Xunit;

namespace Atlas.Tests;

/// <summary>Apps that update themselves (paint.net) move past Chocolatey's record. Upgrading them
/// then re-runs the package script just to reinstall the same version, and a broken script
/// (paint.net 5.2.1 names an MSI the package does not contain: exit 1619) fails every run. When the
/// app is already at the available version, Atlas records it with --skip-powershell instead.</summary>
public class ChocolateyRecordOnlyTests
{
    [Fact]
    public void An_app_already_at_the_available_version_is_recorded_only() =>
        Assert.Equal("5.2.1", ChocolateyPackageSource.RecordOnlyVersion("5.1.12", new[] { "5.2.1" }, "5.2.1"));

    [Fact]
    public void A_fix_version_package_counts_as_the_same_app_version() =>
        Assert.Equal("5.2.1", ChocolateyPackageSource.RecordOnlyVersion("5.1.12", new[] { "5.2.1" }, "5.2.1.20261210"));

    [Fact]
    public void An_app_behind_the_available_version_runs_the_package() =>
        Assert.Null(ChocolateyPackageSource.RecordOnlyVersion("5.1.12", new[] { "5.2.0" }, "5.2.1"));

    [Fact]
    public void An_app_not_ahead_of_the_record_runs_the_package() =>
        Assert.Null(ChocolateyPackageSource.RecordOnlyVersion("5.2.1", new[] { "5.2.1" }, "5.2.1"));

    [Fact]
    public void A_version_on_another_scheme_is_not_trusted() =>
        // Major differs from the package's: likely a build number or a date, not the app version.
        Assert.Null(ChocolateyPackageSource.RecordOnlyVersion("5.1.12", new[] { "2026.12" }, "5.2.1"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("latest")]
    public void No_usable_available_version_runs_the_package(string? available) =>
        Assert.Null(ChocolateyPackageSource.RecordOnlyVersion("5.1.12", new[] { "5.2.1" }, available));

    [Theory]
    [InlineData("5.2.1", "5.2.1", 0)]
    [InlineData("5.2.10", "5.2.9", 1)]
    [InlineData("5.1.12", "5.2.1", -1)]
    [InlineData("5.2.1 (x64)", "5.2.1", 0)]
    [InlineData("v1.4", "1.4.0.3", 0)]
    public void Versions_compare_on_their_common_numeric_segments(string a, string b, int sign) =>
        Assert.Equal(sign, System.Math.Sign(ChocolateyPackageSource.CompareVersions(a, b)));

    [Fact]
    public void The_snapshot_and_nuspec_are_read_from_the_chocolatey_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), "atlas-choco-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "lib", "paint.net"));
            File.WriteAllText(Path.Combine(root, "lib", "paint.net", "paint.net.nuspec"),
                "<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2015/06/nuspec.xsd\">"
                + "<metadata><id>paint.net</id><version>5.1.12</version></metadata></package>");
            var snap = Path.Combine(root, ".chocolatey", "paint.net.5.1.12");
            Directory.CreateDirectory(snap);
            // Shape of a real choco 2.x snapshot; the key path is stale after a self-update.
            File.WriteAllText(Path.Combine(snap, ".registry"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><registrySnapshot><user>S-1-5-21-1</user><keys>"
                + "<key installerType=\"Msi\" displayName=\"Paint.NET\" displayVersion=\"5.1.12\"><KeyPath>stale</KeyPath></key>"
                + "</keys></registrySnapshot>");

            Assert.Equal("5.1.12", ChocolateyPackageSource.RecordedVersion(root, "paint.net"));
            Assert.Equal(new[] { "Paint.NET" }, ChocolateyPackageSource.SnapshotDisplayNames(root, "paint.net", "5.1.12"));
            Assert.Empty(ChocolateyPackageSource.SnapshotDisplayNames(root, "paint.net", "9.9"));
            Assert.Null(ChocolateyPackageSource.RecordedVersion(root, "absent"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
