using ArielEspinoza.Messenger.Abstractions;

using Cronos;

namespace ArielEspinoza.Messenger.Scheduling;

// A validated schedule entry. From and To are the optional Between(...) range, in the entry's time zone.
internal sealed record ScheduleEntry(
    string Name,
    Type MessageType,
    string Expression,
    CronExpression Cron,
    TimeZoneInfo TimeZone,
    TimeOnly? From,
    TimeOnly? To,
    MissedRuns MissedRuns,
    Func<ScheduledRun, object?> Factory)
{
    // How many times the time range may push the search to another day before the entry is considered to have no
    // occurrence in it, such as DailyAt(3, 0) between 08:00 and 17:00.
    private const int MaxRangeJumps = 1000;

    // The first occurrence after the given instant, in the entry's time zone; null when there is none.
    public DateTimeOffset? Next(DateTimeOffset after)
    {
        var candidate = Cron.GetNextOccurrence(after, TimeZone);
        for (var jumps = 0; candidate is { } occurrence && !InRange(occurrence); jumps++)
        {
            if (jumps == MaxRangeJumps)
                return null;

            candidate = Cron.GetNextOccurrence(RangeStartAfter(occurrence), TimeZone, inclusive: true);
        }

        return candidate;
    }

    // The last occurrence before (or at, when inclusive) the given instant; null when there is none.
    public DateTimeOffset? Previous(DateTimeOffset before, bool inclusive = false)
    {
        var candidate = Cron.GetPreviousOccurrence(before, TimeZone, inclusive);
        for (var jumps = 0; candidate is { } occurrence && !InRange(occurrence); jumps++)
        {
            if (jumps == MaxRangeJumps)
                return null;

            candidate = Cron.GetPreviousOccurrence(RangeEndBefore(occurrence), TimeZone, inclusive: true);
        }

        return candidate;
    }

    private bool InRange(DateTimeOffset occurrence)
    {
        if (From is not { } from || To is not { } to)
            return true;

        var time = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(occurrence, TimeZone).DateTime);
        return from < to ? time >= from && time <= to : time >= from || time <= to;
    }

    private DateTimeOffset RangeStartAfter(DateTimeOffset occurrence)
    {
        var local = TimeZoneInfo.ConvertTime(occurrence, TimeZone).DateTime;
        var start = local.Date + From!.Value.ToTimeSpan();
        if (start <= local)
            start = start.AddDays(1);

        return new DateTimeOffset(start, TimeZone.GetUtcOffset(start));
    }

    private DateTimeOffset RangeEndBefore(DateTimeOffset occurrence)
    {
        var local = TimeZoneInfo.ConvertTime(occurrence, TimeZone).DateTime;
        var end = local.Date + To!.Value.ToTimeSpan();
        if (end >= local)
            end = end.AddDays(-1);

        return new DateTimeOffset(end, TimeZone.GetUtcOffset(end));
    }
}