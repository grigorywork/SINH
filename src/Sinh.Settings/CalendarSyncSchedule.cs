namespace Sinh.Settings;

public enum CalendarFrequency { Daily, EveryOtherDay, Weekly }

public sealed record CalendarSyncSchedule(CalendarFrequency Frequency, TimeOnly Time, DateOnly FirstDay)
{
    private int DaysBetween => Frequency switch
    {
        CalendarFrequency.EveryOtherDay => 2,
        CalendarFrequency.Weekly => 7,
        _ => 1
    };

    public static CalendarSyncSchedule Create(CalendarFrequency frequency, TimeOnly time, DayOfWeek weekday,
        DateTimeOffset now, TimeZoneInfo zone)
    {
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        if (frequency == CalendarFrequency.Weekly)
            first = first.AddDays(((int)weekday - (int)first.DayOfWeek + 7) % 7);
        var schedule = new CalendarSyncSchedule(frequency, time, first);
        if (schedule.At(first, zone) < now)
            schedule = schedule with { FirstDay = first.AddDays(frequency == CalendarFrequency.Weekly ? 7 : 1) };
        return schedule;
    }

    // Return the latest missed slot at most once, or the next slot when all due slots have been handled.
    public (DateOnly Day, DateTimeOffset At) NextSlot(DateTimeOffset now, TimeZoneInfo zone, DateOnly? lastDay)
    {
        var localDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var days = Math.Max(0, localDay.DayNumber - FirstDay.DayNumber);
        var offset = days - days % DaysBetween;
        var day = FirstDay.AddDays(offset);
        if (offset > 0 && At(day, zone) > now) day = day.AddDays(-DaysBetween);
        if (lastDay is { } last && last >= day)
            day = FirstDay.AddDays(((last.DayNumber - FirstDay.DayNumber) / DaysBetween + 1) * DaysBetween);
        return (day, At(day, zone));
    }

    private DateTimeOffset At(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(Time);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new(local, offset);
    }
}
