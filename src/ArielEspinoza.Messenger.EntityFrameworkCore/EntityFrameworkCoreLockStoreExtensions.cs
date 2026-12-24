using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

/// <summary>Registers the Entity Framework Core lock store.</summary>
public static class EntityFrameworkCoreLockStoreExtensions
{
    /// <summary>
    /// Keeps the locks of the messages declared with <c>WithoutOverlapping</c> in the locks table of
    /// <typeparamref name="TContext"/>, so they exclude each other across every process that shares the database. Each
    /// lock is saved at once, outside the transaction of the handler.
    /// </summary>
    /// <typeparam name="TContext">The application's <see cref="DbContext"/>, whose model calls <c>AddMessengerLocks</c>.</typeparam>
    /// <param name="messenger">The messenger builder.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messenger"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A lock store is already added.</exception>
    public static MessengerBuilder AddEntityFrameworkCoreLockStore<TContext>(this MessengerBuilder messenger)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(messenger);

        if (messenger.Services.Any(d => d.ServiceType == typeof(IMessageLockStore)))
            throw new InvalidOperationException("A lock store is already added; messages are locked in one store.");

        messenger.Services.AddSingleton<IMessageLockStore, EntityFrameworkCoreMessageLockStore<TContext>>();
        return messenger;
    }
}