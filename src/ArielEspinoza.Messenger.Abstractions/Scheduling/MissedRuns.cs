namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>What a schedule entry does with the occurrences missed while no scheduler was running.</summary>
/// <remarks>
/// Missed runs are known only through a persistent <see cref="IScheduleStateStore"/>. An entry without state catches up
/// nothing: it starts at its next occurrence.
/// </remarks>
public enum MissedRuns
{
    /// <summary>Skips them; the entry continues at its next occurrence.</summary>
    Skip,

    /// <summary>Runs the last one only, once.</summary>
    RunLast,

    /// <summary>Runs every one of them, oldest first.</summary>
    RunAll,
}