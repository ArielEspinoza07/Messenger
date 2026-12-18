using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Handling;
using ArielEspinoza.Messenger.Routing;
using ArielEspinoza.Messenger.Serialization;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ArielEspinoza.Messenger;

/// <summary>Registers Messenger in an <see cref="IServiceCollection"/>.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds Messenger, configured by <paramref name="configure"/>.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures handlers, transports, routes, aliases and middleware.</param>
    /// <returns>The same <paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="configure"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// Messenger is already added, or the configuration is invalid: a route or the failure queue targets a queue no
    /// transport holds, or a transport is not registered in the service collection.
    /// </exception>
    public static IServiceCollection AddMessenger(this IServiceCollection services, Action<MessengerBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        if (services.Any(d => d.ServiceType == typeof(MessengerConfiguration)))
            throw new InvalidOperationException("Messenger is already added; configure it in a single AddMessenger call.");

        var builder = new MessengerBuilder(services);
        configure(builder);

        services.AddSingleton(builder.Build());
        services.AddSingleton<MessageRouter>();
        services.TryAddScoped<MessageContext>();
        services.TryAddScoped<IMessageContext>(sp => sp.GetRequiredService<MessageContext>());
        services.TryAddScoped<MessageHandling>();
        services.TryAddScoped<IMessageBus, MessageBus>();
        services.TryAddSingleton<IMessageSerializer, JsonMessageSerializer>();
        services.TryAddSingleton(TimeProvider.System);

        return services;
    }
}