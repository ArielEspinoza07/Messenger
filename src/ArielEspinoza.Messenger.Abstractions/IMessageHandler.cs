using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Handles messages of type <typeparamref name="TMessage"/>. A message may have several handlers.</summary>
/// <typeparam name="TMessage">The message type.</typeparam>
public interface IMessageHandler<in TMessage>
    where TMessage : class
{
    /// <summary>Handles a message.</summary>
    /// <param name="message">The message.</param>
    /// <param name="ct">A token to cancel the handling.</param>
    /// <returns>
    /// The result of handling the message. In a worker, a failure whose error type has a 5xx, 408 or 429 status code is
    /// retried; any other failure goes to the failure queue without retries.
    /// </returns>
    Task<Result> HandleAsync(TMessage message, CancellationToken ct);
}