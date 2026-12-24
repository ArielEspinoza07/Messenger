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
    Func<ScheduledRun, object?> Factory);