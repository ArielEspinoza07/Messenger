using ArielEspinoza.Messenger.Abstractions;
using ArielEspinoza.Messenger.Routing;

namespace ArielEspinoza.Messenger;

/// <summary>Sets the route of a message type, its base class or interface.</summary>
public sealed class RouteBuilder
{
    private readonly MessengerBuilder _messenger;
    private readonly Type _messageType;

    internal RouteBuilder(MessengerBuilder messenger, Type messageType)
    {
        _messenger = messenger;
        _messageType = messageType;
    }

    /// <summary>Sends the messages to <paramref name="queue"/>; a worker handles them later.</summary>
    /// <param name="queue">A queue registered on a transport.</param>
    /// <returns>The messenger builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="queue"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The type already has a route.</exception>
    public MessengerBuilder To(QueueName queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return _messenger.AddRoute(_messageType, new MessageRoute(queue));
    }

    /// <summary>
    /// Handles the messages in the dispatch itself. Unrouted messages already are; use it to exclude a type from a
    /// route set on its base class or interface.
    /// </summary>
    /// <returns>The messenger builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">The type already has a route.</exception>
    public MessengerBuilder Sync() => _messenger.AddRoute(_messageType, MessageRoute.Sync);
}