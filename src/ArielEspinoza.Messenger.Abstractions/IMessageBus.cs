using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Delivers messages to their handlers: synchronously when the message has no route, or through the queue its route
/// targets.
/// </summary>
/// <remarks>
/// A message is any class. Routing and handlers go by its runtime type. The bus returns no business response; for
/// request/response, use a command or query handler instead.
/// </remarks>
public interface IMessageBus
{
    /// <summary>Dispatches a message.</summary>
    /// <param name="message">The message; any class except an <see cref="Envelope"/>.</param>
    /// <param name="ct">A token to cancel the dispatch.</param>
    /// <returns>
    /// For a message without a route, the combined result of its handlers once they all ran. For a routed message,
    /// success once its queue accepted it, not once it was handled. A message with neither a route nor a handler
    /// fails.
    /// </returns>
    Task<Result> DispatchAsync(object message, CancellationToken ct = default);

    /// <summary>Dispatches a message with stamps, such as a <see cref="DelayStamp"/>.</summary>
    /// <param name="message">The message; any class except an <see cref="Envelope"/>.</param>
    /// <param name="stamps">Metadata added to the message's envelope.</param>
    /// <param name="ct">A token to cancel the dispatch.</param>
    /// <returns>The same result as <see cref="DispatchAsync(object, CancellationToken)"/>.</returns>
    Task<Result> DispatchAsync(object message, IEnumerable<IStamp> stamps, CancellationToken ct = default);
}