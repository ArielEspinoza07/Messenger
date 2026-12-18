namespace ArielEspinoza.Messenger.EntityFrameworkCore;

/// <summary>Settings of the Entity Framework Core transport.</summary>
public sealed class EntityFrameworkCoreTransportOptions
{
    /// <summary>How long a worker waits before querying again when a queue is empty. 1 second by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to zero or less.</exception>
    public TimeSpan PollingInterval
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How long a received message stays reserved for its worker. If the worker stops before acknowledging it, the
    /// message is delivered again after this time; a handler that takes longer may see it delivered twice. 5 minutes by
    /// default.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to zero or less.</exception>
    public TimeSpan LockDuration
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromMinutes(5);

    /// <summary>How many messages each query reads at most. 10 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Set to less than 1.</exception>
    public int BatchSize
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 10;
}