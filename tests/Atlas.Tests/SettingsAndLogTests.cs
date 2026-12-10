using Winstall.Models;
using Xunit;

namespace Atlas.Tests;

public class ExclusionTests
{
    private static AppCatalogSettings With(params string[] exclusions) =>
        new() { Exclusions = exclusions.ToList() };

    [Fact]
    public void An_id_with_no_version_excludes_the_whole_app()
    {
        var settings = With("Mozilla.Firefox");

        Assert.True(settings.IsExcluded("Mozilla.Firefox"));
        Assert.True(settings.IsExcluded("Mozilla.Firefox", "999.0"));
        Assert.False(settings.IsExcluded("VideoLAN.VLC", "3.0.24"));
    }

    /// <summary>The improvement over PatchMyPC, which is all-or-nothing per app: pinning a version
    /// skips one bad release and offers the next one.</summary>
    [Fact]
    public void A_pinned_version_excludes_only_that_version()
    {
        var settings = With("Mozilla.Firefox@128.0");

        Assert.True(settings.IsExcluded("Mozilla.Firefox", "128.0"));
        Assert.False(settings.IsExcluded("Mozilla.Firefox", "129.0"));
        // No version to compare against: the pin cannot match, so nothing is hidden.
        Assert.False(settings.IsExcluded("Mozilla.Firefox"));
    }

    [Fact]
    public void Matching_ignores_case_and_surrounding_space()
    {
        var settings = With("  mozilla.firefox @ 128.0 ".Replace(" @ ", "@"));

        Assert.True(settings.IsExcluded("Mozilla.Firefox", "128.0"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void An_empty_id_is_never_excluded(string? id) => Assert.False(With("Mozilla.Firefox").IsExcluded(id));

    [Fact]
    public void Blank_entries_are_ignored() => Assert.False(With("", "   ").IsExcluded("Mozilla.Firefox"));

    /// <summary>A winget id never contains '@', but an entry could be typed with a leading one.
    /// Treating that as "whole app named @x" rather than crashing is the safe reading.</summary>
    [Fact]
    public void A_leading_at_is_part_of_the_id_not_a_version_pin() =>
        Assert.True(With("@weird").IsExcluded("@weird"));

    [Fact]
    public void Several_entries_are_all_considered()
    {
        var settings = With("A.One", "B.Two@2.0");

        Assert.True(settings.IsExcluded("A.One"));
        Assert.True(settings.IsExcluded("B.Two", "2.0"));
        Assert.False(settings.IsExcluded("B.Two", "3.0"));
        Assert.False(settings.IsExcluded("C.Three"));
    }
}

public class ExclusionRowTests
{
    [Fact]
    public void Splits_an_entry_into_id_and_version()
    {
        var row = Assert.Single(SettingsViewModel.ToRows(new[] { "Mozilla.Firefox@128.0" }));

        Assert.Equal("Mozilla.Firefox", row.AppId);
        Assert.Equal("128.0", row.Version);
        Assert.Contains("128.0", row.Label);
    }

    [Fact]
    public void A_bare_id_has_no_version()
    {
        var row = Assert.Single(SettingsViewModel.ToRows(new[] { "VideoLAN.VLC" }));

        Assert.Equal("VideoLAN.VLC", row.AppId);
        Assert.Equal("", row.Version);
        Assert.Equal("VideoLAN.VLC", row.Label);
    }

    [Fact]
    public void Drops_blanks_and_duplicates()
    {
        var rows = SettingsViewModel.ToRows(new[] { "A.One", "", "  ", "a.one", "B.Two" });

        Assert.Equal(new[] { "A.One", "B.Two" }, rows.Select(r => r.Entry));
    }

    [Fact]
    public void Sorts_by_app_id() =>
        Assert.Equal(new[] { "A.One", "M.Mid", "Z.Last" },
            SettingsViewModel.ToRows(new[] { "Z.Last", "A.One", "M.Mid" }).Select(r => r.AppId));
}

public class NotifyThrottleTests
{
    [Fact]
    public void A_positive_setting_becomes_a_timespan() =>
        Assert.Equal(TimeSpan.FromHours(6), new AppCatalogSettings { NotifyThrottleHours = 6 }.NotifyThrottle);

    /// <summary>Zero means "tell me every time", which is a real choice - not six hours by accident.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Zero_or_less_means_no_throttle(int hours) =>
        Assert.Null(new AppCatalogSettings { NotifyThrottleHours = hours }.NotifyThrottle);
}

public class ScheduleSettingsMappingTests
{
    [Fact]
    public void Check_schedule_is_always_an_interval()
    {
        var schedule = new AppCatalogSettings
        {
            Mode = ScheduleMode.Weekly,     // the install cadence; the check ignores it
            TimeOfDay = "07:30",
            CheckIntervalHours = 4,
        }.ToCheckSchedule();

        Assert.Equal(ScheduleMode.HourlyInterval, schedule.Mode);
        Assert.Equal(4, schedule.IntervalHours);
        Assert.Equal(new TimeOnly(7, 30), schedule.TimeOfDay);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(100, 24)]
    public void Check_interval_is_clamped_to_a_day(int given, int expected) =>
        Assert.Equal(expected, new AppCatalogSettings { CheckIntervalHours = given }.ToCheckSchedule().IntervalHours);

    [Fact]
    public void Schedule_options_carry_the_two_task_flags()
    {
        var options = new AppCatalogSettings
        {
            RunWhetherLoggedOn = true,
            StartWhenAvailable = false,
        }.ToScheduleOptions();

        Assert.True(options.RunWhetherLoggedOn);
        Assert.False(options.StartWhenAvailable);
    }

    /// <summary>Catch-up defaults on: without it, a machine never awake at the scheduled time never
    /// updates, and nothing tells you.</summary>
    [Fact]
    public void Catch_up_is_on_by_default() =>
        Assert.True(new AppCatalogSettings().ToScheduleOptions().StartWhenAvailable);

    /// <summary>Chocolatey will not run unelevated at all, so an unattended install run has to hold
    /// admin - there is nobody at the keyboard to answer a UAC prompt at 02:00.</summary>
    [Fact]
    public void An_unattended_install_run_is_elevated() =>
        Assert.True(new AppCatalogSettings { AutoInstall = true }.ToScheduleOptions().Elevated);

    /// <summary>Notify-only needs no rights, so it does not get them - neither in the unsplit
    /// single-task shape nor as the split-out check task.</summary>
    [Fact]
    public void A_notify_only_run_is_not_elevated()
    {
        Assert.False(new AppCatalogSettings { AutoInstall = false }.ToScheduleOptions().Elevated);
        Assert.False(new AppCatalogSettings { AutoInstall = true }.ToCheckScheduleOptions().Elevated);
    }

    /// <summary>Elevation only reaches the task through the registration XML, so it has to force that
    /// path. Nothing today can make NeedsXml false, but a later default change must not silently drop
    /// admin rights from the install task.</summary>
    [Fact]
    public void Elevation_forces_the_xml_registration_path() =>
        Assert.True(new ScheduleOptions { Elevated = true, ExecutionTimeLimit = null }.NeedsXml);
}

public class AtlasLogTests
{
    [Fact]
    public void A_line_carries_the_level_the_time_and_the_message()
    {
        var line = AtlasLog.Format(AtlasLogLevel.Warn, "winget exited 1",
            new DateTimeOffset(2026, 12, 8, 14, 5, 6, 789, TimeSpan.Zero));

        Assert.StartsWith("2026-12-08 14:05:06.789", line);
        Assert.Contains("WARN", line);
        Assert.Contains("winget exited 1", line);
    }

    /// <summary>One log line must be one event, or a winget transcript turns the file into something
    /// no grep can read.</summary>
    [Theory]
    [InlineData("a\r\nb", "a | b")]
    [InlineData("a\nb", "a|b")]
    [InlineData("a\rb", "a|b")]
    [InlineData("  padded  ", "padded")]
    [InlineData("", "")]
    public void Multi_line_messages_are_folded_onto_one_line(string message, string expected) =>
        Assert.Equal(expected, AtlasLog.Collapse(message));

    [Fact]
    public void Writes_and_respects_the_level()
    {
        var dir = Path.Combine(Path.GetTempPath(), "atlas-log-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "atlas.log");
        try
        {
            AtlasLog.Configure(path, AtlasLogLevel.Warn);

            AtlasLog.Debug("should not appear");
            AtlasLog.Info("should not appear either");
            AtlasLog.Warn("kept");
            AtlasLog.Error("also kept", new InvalidOperationException("boom"));

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("should not appear", text);
            Assert.Contains("kept", text);
            Assert.Contains("boom", text);
            Assert.Contains("InvalidOperationException", text);
        }
        finally
        {
            AtlasLog.Configure(Path.Combine(Path.GetTempPath(), "atlas-log-discard.log"), AtlasLogLevel.Off);
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    /// <summary>Off must silence everything, including errors - it is the setting for "never write to
    /// my disk", not "write a bit less".</summary>
    [Fact]
    public void Off_writes_nothing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "atlas-log-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "atlas.log");
        try
        {
            AtlasLog.Configure(path, AtlasLogLevel.Off);
            AtlasLog.Error("nope");
            Assert.False(File.Exists(path));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    /// <summary>Logging must never be the reason an operation fails, so an unwritable path is
    /// swallowed rather than thrown.</summary>
    [Fact]
    public void An_unwritable_path_does_not_throw()
    {
        try
        {
            AtlasLog.Configure(Path.Combine(Path.GetTempPath(), "atlas\0bad", "x.log"), AtlasLogLevel.Info);
            AtlasLog.Info("this cannot be written anywhere");
        }
        finally
        {
            AtlasLog.Configure(Path.Combine(Path.GetTempPath(), "atlas-log-discard.log"), AtlasLogLevel.Off);
        }
    }
}

public class SingleInstanceTests
{
    /// <summary>A slot name of this test's own. These tests used the production name, so the whole
    /// suite failed on any machine with Atlas open - which looked like a regression and was not one.
    /// A kernel object name is global state; a test that wants one has to bring its own.</summary>
    private static string Slot() => $@"Local\Atlas.Tests.{Guid.NewGuid():N}";

    [Fact]
    public void Claiming_the_slot_marks_the_ui_as_open()
    {
        var slot = Slot();
        Assert.False(SingleInstance.IsUiOpen(slot));

        using (var first = SingleInstance.Claim(slot))
        {
            Assert.True(first.Acquired);
            Assert.True(SingleInstance.IsUiOpen(slot));

            // A second launch must not get the slot - that is what stops two rival queues.
            using var second = SingleInstance.Claim(slot);
            Assert.False(second.Acquired);
        }

        Assert.False(SingleInstance.IsUiOpen(slot));
    }

    /// <summary>Probing must not itself claim the slot, or the first probe would lock out the UI.</summary>
    [Fact]
    public void Probing_does_not_claim_the_slot()
    {
        var slot = Slot();
        Assert.False(SingleInstance.IsUiOpen(slot));
        Assert.False(SingleInstance.IsUiOpen(slot));

        using var instance = SingleInstance.Claim(slot);
        Assert.True(instance.Acquired);
    }
}
