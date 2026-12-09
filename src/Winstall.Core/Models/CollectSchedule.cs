namespace Winstall.Models;

public enum ScheduleMode
{
    Daily,
    Weekly,
    HourlyInterval,
}

/// <summary>A cadence for the scheduled fleet inventory collect, mapped onto a Windows
/// Scheduled Task. Daily runs once at <see cref="TimeOfDay"/>; Weekly runs at that time on
/// each listed day; HourlyInterval runs every <see cref="IntervalHours"/> hours starting at
/// that time.</summary>
public sealed record CollectSchedule
{
    public ScheduleMode Mode { get; init; } = ScheduleMode.Daily;

    public TimeOnly TimeOfDay { get; init; } = new(2, 0);

    public IReadOnlyList<DayOfWeek> Days { get; init; } = new[] { DayOfWeek.Monday };

    public int IntervalHours { get; init; } = 6;
}
