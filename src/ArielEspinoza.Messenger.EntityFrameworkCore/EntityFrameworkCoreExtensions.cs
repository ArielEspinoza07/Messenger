using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

/// <summary>Registers everything Messenger keeps in Entity Framework Core, in one call.</summary>
public static class EntityFrameworkCoreExtensions
{
    /// <summary>
    /// Keeps everything in <typeparamref name="TContext"/>: the <see cref="QueueName.Async"/> and
    /// <see cref="QueueName.Failed"/> queues (an outbox, saved with the application's changes), the schedule state and
    /// the message locks. The same as <c>AddEntityFrameworkCoreTransport</c>, <c>AddEntityFrameworkCoreScheduleStore</c>
    /// and <c>AddEntityFrameworkCoreLockStore</c>; call those instead to keep only some of them.
    /// </summary>
    /// <typeparam name="TContext">The application's <see cref="DbContext"/>, whose model calls <c>AddMessenger</c>.</typeparam>
    /// <param name="messenger">The messenger builder.</param>
    /// <param name="configure">Sets polling interval, lock duration and batch size of the transport; the defaults apply without it.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messenger"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transport of <typeparamref name="TContext"/>, a schedule store or a lock store is already added, or a queue is
    /// already registered on a transport.
    /// </exception>
    public static MessengerBuilder AddEntityFrameworkCore<TContext>(
        this MessengerBuilder messenger,
        Action<EntityFrameworkCoreTransportOptions>? configure = null)
        where TContext : DbContext
        => messenger.AddEntityFrameworkCore<TContext>([], configure);

    /// <summary>
    /// Keeps everything in <typeparamref name="TContext"/>, on the given queues. See
    /// <see cref="AddEntityFrameworkCore{TContext}(MessengerBuilder, Action{EntityFrameworkCoreTransportOptions}?)"/>.
    /// </summary>
    /// <typeparam name="TContext">The application's <see cref="DbContext"/>, whose model calls <c>AddMessenger</c>.</typeparam>
    /// <param name="messenger">The messenger builder.</param>
    /// <param name="queues">
    /// The queues to store in the table, the failure queue among them; <see cref="QueueName.Async"/> and
    /// <see cref="QueueName.Failed"/> without any.
    /// </param>
    /// <param name="configure">Sets polling interval, lock duration and batch size of the transport; the defaults apply without it.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messenger"/>, <paramref name="queues"/> or one of them is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transport of <typeparamref name="TContext"/>, a schedule store or a lock store is already added, or a queue is
    /// already registered on a transport.
    /// </exception>
    public static MessengerBuilder AddEntityFrameworkCore<TContext>(
        this MessengerBuilder messenger,
        QueueName[] queues,
        Action<EntityFrameworkCoreTransportOptions>? configure = null)
        where TContext : DbContext
        => messenger
            .AddEntityFrameworkCoreTransport<TContext>(queues, configure ?? (_ => { }))
            .AddEntityFrameworkCoreScheduleStore<TContext>()
            .AddEntityFrameworkCoreLockStore<TContext>();
}