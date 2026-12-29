using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

/// <summary>Registers the Entity Framework Core transport.</summary>
public static class EntityFrameworkCoreTransportExtensions
{
    /// <summary>
    /// Adds queues stored in the messages table of <typeparamref name="TContext"/>. Dispatching a routed message adds
    /// it to the application's <typeparamref name="TContext"/>, so it is saved, or not, with the application's changes
    /// in <c>SaveChangesAsync</c>: a message dispatched without saving is never sent.
    /// </summary>
    /// <typeparam name="TContext">The application's <see cref="DbContext"/>, whose model calls <c>AddMessengerMessages</c>.</typeparam>
    /// <param name="messenger">The messenger builder.</param>
    /// <param name="queues">
    /// The queues to store in the table; <see cref="QueueName.Async"/> and <see cref="QueueName.Failed"/> without any.
    /// </param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messenger"/>, <paramref name="queues"/> or one of them is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transport of <typeparamref name="TContext"/> is already added, or a queue is already registered on a transport.
    /// </exception>
    public static MessengerBuilder AddEntityFrameworkCoreTransport<TContext>(this MessengerBuilder messenger, params QueueName[] queues)
        where TContext : DbContext
        => messenger.AddEntityFrameworkCoreTransport<TContext>(queues, _ => { });

    /// <summary>
    /// Adds the <see cref="QueueName.Async"/> and <see cref="QueueName.Failed"/> queues, stored in the messages table of
    /// <typeparamref name="TContext"/>, with settings for polling and reservations. See
    /// <see cref="AddEntityFrameworkCoreTransport{TContext}(MessengerBuilder, QueueName[])"/>.
    /// </summary>
    /// <typeparam name="TContext">The application's <see cref="DbContext"/>, whose model calls <c>AddMessengerMessages</c>.</typeparam>
    /// <param name="messenger">The messenger builder.</param>
    /// <param name="configure">Sets polling interval, lock duration and batch size.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transport of <typeparamref name="TContext"/> is already added, or a queue is already registered on a transport.
    /// </exception>
    public static MessengerBuilder AddEntityFrameworkCoreTransport<TContext>(
        this MessengerBuilder messenger,
        Action<EntityFrameworkCoreTransportOptions> configure)
        where TContext : DbContext
        => messenger.AddEntityFrameworkCoreTransport<TContext>([], configure);

    /// <summary>
    /// Adds queues stored in the messages table of <typeparamref name="TContext"/>, with settings for polling and
    /// reservations. See <see cref="AddEntityFrameworkCoreTransport{TContext}(MessengerBuilder, QueueName[])"/>.
    /// </summary>
    /// <typeparam name="TContext">The application's <see cref="DbContext"/>, whose model calls <c>AddMessengerMessages</c>.</typeparam>
    /// <param name="messenger">The messenger builder.</param>
    /// <param name="queues">
    /// The queues to store in the table; <see cref="QueueName.Async"/> and <see cref="QueueName.Failed"/> without any.
    /// </param>
    /// <param name="configure">Sets polling interval, lock duration and batch size.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException">An argument or one of the queues is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The transport of <typeparamref name="TContext"/> is already added, or a queue is already registered on a transport.
    /// </exception>
    public static MessengerBuilder AddEntityFrameworkCoreTransport<TContext>(
        this MessengerBuilder messenger,
        QueueName[] queues,
        Action<EntityFrameworkCoreTransportOptions> configure)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(messenger);
        ArgumentNullException.ThrowIfNull(queues);
        ArgumentNullException.ThrowIfNull(configure);

        if (messenger.Services.Any(d => d.ServiceType == typeof(TransportSettings<TContext>)))
            throw new InvalidOperationException(
                $"The Entity Framework Core transport of '{typeof(TContext).Name}' is already added; add all its queues in one call.");

        var options = new EntityFrameworkCoreTransportOptions();
        configure(options);

        messenger.AddTransport<EntityFrameworkCoreTransport<TContext>>(queues.Length == 0 ? [QueueName.Async, QueueName.Failed] : queues);
        messenger.Services.AddSingleton(new TransportSettings<TContext>(options));
        messenger.Services.TryAddSingleton<MessengerMessageSerializer>();
        messenger.Services.TryAddScoped<EntityFrameworkCoreSender<TContext>>();
        messenger.Services.TryAddSingleton<EntityFrameworkCoreReceiver<TContext>>();
        messenger.Services.TryAddSingleton<EntityFrameworkCoreQueueBrowser<TContext>>();
        messenger.Services.TryAddScoped<EntityFrameworkCoreTransport<TContext>>();

        return messenger;
    }
}