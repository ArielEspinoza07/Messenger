namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>The occurrence a schedule entry is building its message for.</summary>
/// <param name="Name">The name of the schedule entry.</param>
/// <param name="ScheduledAt">
/// The occurrence, in the entry's time zone. A missed run caught up later keeps its own time, not the time it runs.
/// </param>
/// <param name="PreviousAt">
/// The occurrence before this one by the calendar (not the last actual run), or <see langword="null"/> when there is
/// none. Windows from <paramref name="PreviousAt"/> to <paramref name="ScheduledAt"/> are contiguous only when the
/// entry catches up every missed run (<see cref="MissedRuns.RunAll"/>).
/// </param>
public sealed record ScheduledRun(string Name, DateTimeOffset ScheduledAt, DateTimeOffset? PreviousAt);