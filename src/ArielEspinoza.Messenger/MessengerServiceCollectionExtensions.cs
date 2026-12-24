using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Handling;
using ArielEspinoza.Messenger.Locking;
using ArielEspinoza.Messenger.Routing;
using ArielEspinoza.Messenger.Scheduling;
using ArielEspinoza.Messenger.Serialization;
using ArielEspinoza.Messenger.Worker;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace ArielEspinoza.Messenger;

/// <summary>Registers Messenger in an <see cref="IServiceCollection"/>.</summary>
public static class MessengerServiceCollectionExtensions
{
    /// <summary>
    /// Adds Messenger, configured by <paramref name="configure"/>, and a hosted service for each worker and for the
    /// schedule. Requires logging, which the generic host registers.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures handlers, transports, routes, aliases, middleware and workers.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Messenger is already added, or the configuration is invalid: a route, the failure queue or a worker targets a
    /// queue no transport holds, a worker consumes the failure queue or a transport that cannot receive, or a transport
    /// is not registered in the service collection.
    /// </exception>
    public static IServiceCollection AddMessenger(this IServiceCollection services, Action<MessengerBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        if (services.Any(d => d.ServiceType == typeof(MessengerConfiguration)))
            throw new InvalidOperationException("Messenger is already added; configure it in a single AddMessenger call.");

        var builder = new MessengerBuilder(services);
        configure(builder);

        var configuration = builder.Build();
        services.AddSingleton(configuration);
        services.AddSingleton(new MessengerQueues { FailureQueue = configuration.FailureQueue });
        services.AddSingleton<MessageRouter>();
        services.TryAddScoped<MessageContext>();
        services.TryAddScoped<IMessageContext>(sp => sp.GetRequiredService<MessageContext>());
        services.TryAddScoped<MessageHandling>();
        services.TryAddScoped<IMessageBus, MessageBus>();
        services.TryAddScoped<FailedMessages.FailedMessages>();
        services.TryAddScoped<IFailedMessageReader>(sp => sp.GetRequiredService<FailedMessages.FailedMessages>());
        services.TryAddScoped<IFailedMessageRetrier>(sp => sp.GetRequiredService<FailedMessages.FailedMessages>());
        services.TryAddScoped<IFailedMessageDiscarder>(sp => sp.GetRequiredService<FailedMessages.FailedMessages>());
        services.TryAddSingleton<IMessageSerializer, JsonMessageSerializer>();
        services.TryAddSingleton(TimeProvider.System);

        foreach (var (queue, options) in configuration.Workers)
        {
            services.AddSingleton<IHostedService>(sp =>
                ActivatorUtilities.CreateInstance<MessengerWorker>(sp, queue, options));
        }

        if (configuration.Overlapping.Count > 0)
            services.TryAddSingleton<IMessageLockStore, InMemoryMessageLockStore>();

        if (configuration.Schedule.Count > 0)
        {
            services.TryAddSingleton<IScheduleStateStore, InMemoryScheduleStateStore>();
            services.AddSingleton<IHostedService, MessengerScheduler>();
        }

        return services;
    }
}