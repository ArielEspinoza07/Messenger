using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Sends failed messages back to the queue they failed in, with their retries starting over. Handlers that finished
/// before the failure do not run again. Used by operators, and by scheduled jobs that retry transient errors.
/// </summary>
public interface IFailedMessageRetrier
{
    /// <summary>Retries a failed message.</summary>
    /// <param name="id">The id of the message in the failure queue.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// Success once the message is back in its queue; a not-found error; a conflict when it cannot be retried (it cannot
    /// be deserialized, its queue is not registered, or someone else is retrying or discarding it); or the failure that
    /// prevented it.
    /// </returns>
    Task<Result> RetryAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Retries every failed message selected by <paramref name="filter"/>, in batches. Messages that cannot be retried
    /// stay in the failure queue, and are logged. Messages retried before a cancellation or a failure stay retried.
    /// </summary>
    /// <param name="filter">Selects the messages to retry, or <see langword="null"/> for all.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>How many messages were retried, or the failure that stopped the operation.</returns>
    Task<Result<int>> RetryAllAsync(FailedMessageFilter? filter = null, CancellationToken ct = default);
}