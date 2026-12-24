namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Marks a message sent by the scheduler, with the entry that sent it and the occurrence it belongs to.</summary>
/// <remarks>It travels with the message, so a handler in another worker can read it.</remarks>
public sealed record ScheduledStamp : ISendableStamp
{
    /// <summary>Creates a scheduled stamp.</summary>
    /// <param name="name">The name of the schedule entry.</param>
    /// <param name="scheduledAt">The occurrence the message was sent for, in the entry's time zone.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
    public ScheduledStamp(string name, DateTimeOffset scheduledAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        Name = name;
        ScheduledAt = scheduledAt;
    }

    /// <summary>The name of the schedule entry.</summary>
    public string Name { get; }

    /// <summary>The occurrence the message was sent for, in the entry's time zone.</summary>
    public DateTimeOffset ScheduledAt { get; }
}