using ArielEspinoza.Messenger.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ArielEspinoza.Messenger.EntityFrameworkCore;

/// <summary>Registers the Entity Framework Core schedule store.</summary>
public static class EntityFrameworkCoreScheduleStoreExtensions
{
    /// <summary>
    /// Keeps the schedule's state in the schedules table of <typeparamref name="TContext"/>, so missed runs are caught
    /// up after a restart and each occurrence is sent once across every process that runs the schedule. When the
    /// scheduled messages are routed to the Entity Framework Core transport of the same <typeparamref name="TContext"/>,
    /// each occurrence and its message are saved in one transaction.
    /// </summary>
    /// <typeparam name="TContext">The application's <see cref="DbContext"/>, whose model calls <c>AddMessengerSchedules</c>.</typeparam>
    /// <param name="messenger">The messenger builder.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messenger"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A schedule store is already added.</exception>
    public static MessengerBuilder AddEntityFrameworkCoreScheduleStore<TContext>(this MessengerBuilder messenger)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(messenger);

        if (messenger.Services.Any(d => d.ServiceType == typeof(IScheduleStateStore)))
            throw new InvalidOperationException("A schedule store is already added; the schedule keeps its state in one store.");

        messenger.Services.AddScoped<IScheduleStateStore, EntityFrameworkCoreScheduleStateStore<TContext>>();
        return messenger;
    }
}