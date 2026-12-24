using ArielEspinoza.Messenger.Abstractions;

namespace ArielEspinoza.Messenger;

/// <summary>
/// Adds recurring messages. Each one is sent through the bus, so its route decides whether it is handled right away
/// or queued; route jobs to a queue to get retries and the failure queue.
/// </summary>
public sealed class ScheduleBuilder
{
    private readonly MessengerBuilder _messenger;

    internal ScheduleBuilder(MessengerBuilder messenger) => _messenger = messenger;

    /// <summary>Sets the time zone of every entry that does not set its own. UTC by default.</summary>
    /// <param name="timeZone">The time zone.</param>
    /// <returns>The schedule builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="timeZone"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The schedule already has a time zone.</exception>
    public ScheduleBuilder UseTimeZone(TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        _messenger.SetScheduleTimeZone(timeZone);
        return this;
    }

    /// <summary>
    /// Sends <paramref name="message"/> on every occurrence. The same instance is sent each time, so it should be
    /// immutable and hold no run-time data; use the factory overload for messages that need the time they run for.
    /// </summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="message">The message.</param>
    /// <returns>A builder to set the frequency.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
    public ScheduleEntryBuilder Send<TMessage>(TMessage message)
        where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(message);
        return _messenger.AddScheduleEntry(new ScheduleEntryBuilder(typeof(TMessage), _ => message));
    }

    /// <summary>
    /// Sends a message built by <paramref name="factory"/> on every occurrence, from the occurrence it is sent for
    /// rather than the current time, so a missed run caught up later still uses its own time.
    /// </summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="factory">Builds the message of an occurrence.</param>
    /// <returns>A builder to set the frequency.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public ScheduleEntryBuilder Send<TMessage>(Func<ScheduledRun, TMessage> factory)
        where TMessage : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        return _messenger.AddScheduleEntry(new ScheduleEntryBuilder(typeof(TMessage), run => factory(run)));
    }
}