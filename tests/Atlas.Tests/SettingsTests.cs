using Xunit;
using Winstall.Models;

namespace Atlas.Tests;

/// <summary>Round-trip and defaulting behaviour for the persisted settings file. The store takes a
/// ctor-injectable root, so these never touch the real %APPDATA%.</summary>
public sealed class AppCatalogSettingsStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "atlas-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void Load_returns_defaults_when_no_file_exists()
    {
        var settings = new AppCatalogSettingsStore(_root).Load();

        Assert.False(settings.ScheduleEnabled);
        Assert.Equal(ScheduleMode.Daily, settings.Mode);
        Assert.Equal("09:00", settings.TimeOfDay);
        Assert.False(settings.AutoInstall); // notify-only by default
    }

    [Fact]
    public void Save_then_Load_round_trips_every_field()
    {
        var store = new AppCatalogSettingsStore(_root);
        var saved = new AppCatalogSettings
        {
            ScheduleEnabled = true,
            Mode = ScheduleMode.Weekly,
            TimeOfDay = "23:45",
            Days = new List<DayOfWeek> { DayOfWeek.Tuesday, DayOfWeek.Saturday },
            IntervalHours = 12,
            AutoInstall = true,
            LastCheckUtc = new DateTime(2026, 12, 8, 10, 30, 0, DateTimeKind.Utc),
            LastNotifiedUtc = new DateTime(2026, 12, 8, 11, 0, 0, DateTimeKind.Utc),
            LastUpdateCount = 7,
        };

        store.Save(saved);
        var loaded = new AppCatalogSettingsStore(_root).Load();

        Assert.True(loaded.ScheduleEnabled);
        Assert.Equal(ScheduleMode.Weekly, loaded.Mode);
        Assert.Equal("23:45", loaded.TimeOfDay);
        Assert.Equal(new[] { DayOfWeek.Tuesday, DayOfWeek.Saturday }, loaded.Days);
        Assert.Equal(12, loaded.IntervalHours);
        Assert.True(loaded.AutoInstall);
        Assert.Equal(saved.LastCheckUtc, loaded.LastCheckUtc);
        Assert.Equal(saved.LastNotifiedUtc, loaded.LastNotifiedUtc);
        Assert.Equal(7, loaded.LastUpdateCount);
    }

    [Fact]
    public void Enums_are_written_by_name_so_the_file_stays_readable()
    {
        new AppCatalogSettingsStore(_root).Save(new AppCatalogSettings { Mode = ScheduleMode.HourlyInterval });

        var json = File.ReadAllText(Path.Combine(_root, "settings.json"));

        Assert.Contains("HourlyInterval", json);
    }

    [Fact]
    public void Load_recovers_from_a_corrupt_file_instead_of_throwing()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "settings.json"), "{ this is not json");

        var settings = new AppCatalogSettingsStore(_root).Load();

        Assert.Equal(ScheduleMode.Daily, settings.Mode);
    }
}

/// <summary>The flat persisted fields are reconstituted into the engine's CollectSchedule; the
/// mapping is where bad persisted values have to be clamped rather than passed to schtasks.</summary>
public sealed class ToScheduleTests
{
    [Fact]
    public void Maps_the_flat_fields_onto_the_engine_schedule()
    {
        var schedule = new AppCatalogSettings
        {
            Mode = ScheduleMode.Weekly,
            TimeOfDay = "18:30",
            Days = new List<DayOfWeek> { DayOfWeek.Friday },
            IntervalHours = 4,
        }.ToSchedule();

        Assert.Equal(ScheduleMode.Weekly, schedule.Mode);
        Assert.Equal(new TimeOnly(18, 30), schedule.TimeOfDay);
        Assert.Equal(new[] { DayOfWeek.Friday }, schedule.Days);
        Assert.Equal(4, schedule.IntervalHours);
    }

    [Theory]
    [InlineData("not a time")]
    [InlineData("")]
    [InlineData("25:99")]
    public void Falls_back_to_0900_when_the_stored_time_is_unparseable(string stored)
    {
        var schedule = new AppCatalogSettings { TimeOfDay = stored }.ToSchedule();

        Assert.Equal(new TimeOnly(9, 0), schedule.TimeOfDay);
    }

    [Fact]
    public void Empty_day_list_falls_back_to_Monday_so_a_weekly_task_is_always_valid()
    {
        var schedule = new AppCatalogSettings { Days = new List<DayOfWeek>() }.ToSchedule();

        Assert.Equal(new[] { DayOfWeek.Monday }, schedule.Days);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(6, 6)]
    public void Interval_hours_are_clamped_to_at_least_one(int stored, int expected)
    {
        var schedule = new AppCatalogSettings { IntervalHours = stored }.ToSchedule();

        Assert.Equal(expected, schedule.IntervalHours);
    }
}
