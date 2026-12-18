namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// A sender that only stages messages, such as an outbox that adds them to the application's unit of work. In the
/// application, the unit of work saves them; the worker calls <see cref="CommitAsync"/> after the messages it sends
/// itself, such as retries.
/// </summary>
public interface ITransactionalMessageSender : IMessageSender
{
    /// <summary>Saves the messages staged by <see cref="IMessageSender.SendAsync"/> in the current scope.</summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A task that completes when the messages are saved.</returns>
    Task CommitAsync(CancellationToken ct);
}