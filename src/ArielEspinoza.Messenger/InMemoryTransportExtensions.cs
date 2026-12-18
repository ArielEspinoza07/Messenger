using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Transports;

using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ArielEspinoza.Messenger;

/// <summary>Registers the in-memory transport.</summary>
public static class InMemoryTransportExtensions
{
    /// <summary>
    /// Adds queues held in memory, for tests and local development. Messages are serialized as on a real transport,
    /// but nothing is persisted: pending messages are lost when the application stops. Not for production.
    /// </summary>
    /// <param name="messenger">The messenger builder.</param>
    /// <param name="queues">The queues to hold in memory.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messenger"/>, <paramref name="queues"/> or one of them is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="queues"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">A queue is already registered on a transport.</exception>
    public static MessengerBuilder AddInMemoryTransport(this MessengerBuilder messenger, params QueueName[] queues)
    {
        ArgumentNullException.ThrowIfNull(messenger);

        messenger.Services.TryAddSingleton<InMemoryTransport>();
        return messenger.AddTransport<InMemoryTransport>(queues);
    }
}