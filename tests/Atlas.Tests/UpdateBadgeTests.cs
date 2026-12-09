using Xunit;

namespace Atlas.Tests;

/// <summary>Covers the two bugs behind "I updated the app and the tile still says Update".
///
/// Both were reported from a screenshot showing "Update - 7.5.1 -> 7.5.1" on Telegram: the arrow
/// pointing at the same version on both sides is the tell. See
/// <see cref="AppCatalogViewModel.PendingUpdateVersion"/>.</summary>
public class UpdateBadgeTests
{
    private static string? Pending(bool installed, string? have, string? offered, bool excluded = false)
        => AppCatalogViewModel.PendingUpdateVersion(installed, have, offered, excluded);

    [Fact]
    public void Badges_a_genuinely_newer_version()
        => Assert.Equal("7.6.0", Pending(true, "7.5.1", "7.6.0"));

    // THE BUG: the source still lists the app as upgradable right after you updated it, offering
    // the version you now have. That is not an update.
    [Fact]
    public void Does_not_badge_when_the_offered_version_is_the_one_installed()
        => Assert.Null(Pending(true, "7.5.1", "7.5.1"));

    [Fact]
    public void Does_not_badge_an_older_offered_version()
        => Assert.Null(Pending(true, "7.5.1", "7.4.0"));

    // THE OTHER BUG: with no upgrade on offer this must return null rather than "no opinion", because
    // the caller feeds the result straight to SetUpdate. Returning null is what clears a stale badge.
    [Fact]
    public void Clears_the_badge_when_nothing_is_offered()
        => Assert.Null(Pending(true, "7.5.1", null));

    [Fact]
    public void Does_not_badge_an_app_that_is_not_installed()
        => Assert.Null(Pending(false, "", "7.6.0"));

    [Fact]
    public void Does_not_badge_an_excluded_app()
        => Assert.Null(Pending(true, "7.5.1", "7.6.0", excluded: true));

    // A source that reports no version at all must not light the tile up: there is nothing to show
    // in the arrow and no way to know it is newer.
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Does_not_badge_a_blank_offered_version(string offered)
        => Assert.Null(Pending(true, "7.5.1", offered));

    // Unparseable but DIFFERENT strings still count: a channel rename is better surfaced than hidden.
    [Fact]
    public void Badges_differing_unparseable_versions()
        => Assert.Equal("nightly-b", Pending(true, "nightly-a", "nightly-b"));

    // ...but identical unparseable strings are up to date, which is the same bug as 7.5.1 -> 7.5.1.
    [Fact]
    public void Does_not_badge_identical_unparseable_versions()
        => Assert.Null(Pending(true, "nightly-a", "nightly-a"));
}
