namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// A transport that can browse a queue: count, list, find, reserve and delete its messages. Messenger uses it on the
/// failure queue to review and reprocess failed messages. Optional: a transport that cannot browse, such as a message
/// broker, does not implement it. Throws on infrastructure failures, like the other transport contracts.
/// </summary>
public interface IQueueBrowser
{
    /// <summary>Counts the messages in a queue.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="filter">Selects the messages, or <see langword="null"/> for all.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The count.</returns>
    Task<int> CountAsync(QueueName queue, FailedMessageFilter? filter, CancellationToken ct);

    /// <summary>Lists the messages in a queue, the most recently stored first.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="skip">How many messages to skip.</param>
    /// <param name="take">How many messages to return.</param>
    /// <param name="filter">Selects the messages, or <see langword="null"/> for all.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The messages.</returns>
    Task<IReadOnlyList<StoredMessage>> ListAsync(QueueName queue, int skip, int take, FailedMessageFilter? filter, CancellationToken ct);

    /// <summary>Finds a message in a queue.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="id">The id of the message.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The message, or <see langword="null"/> when the queue does not hold it.</returns>
    Task<StoredMessage?> FindAsync(QueueName queue, string id, CancellationToken ct);

    /// <summary>
    /// Reserves a message, so nobody else claims it until it is deleted or the reservation expires.
    /// </summary>
    /// <param name="queue">The queue.</param>
    /// <param name="id">The id of the message.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns><see langword="true"/> when reserved; <see langword="false"/> when it does not exist or is already reserved.</returns>
    Task<bool> ClaimAsync(QueueName queue, string id, CancellationToken ct);

    /// <summary>Reserves up to <paramref name="take"/> messages not reserved yet, the oldest first.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="take">How many messages to reserve at most.</param>
    /// <param name="filter">Selects the messages, or <see langword="null"/> for all.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The reserved messages; empty when none is left.</returns>
    Task<IReadOnlyList<StoredMessage>> ClaimBatchAsync(QueueName queue, int take, FailedMessageFilter? filter, CancellationToken ct);

    /// <summary>Deletes a message.</summary>
    /// <param name="queue">The queue.</param>
    /// <param name="id">The id of the message.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns><see langword="true"/> when deleted; <see langword="false"/> when the queue does not hold it.</returns>
    Task<bool> DeleteAsync(QueueName queue, string id, CancellationToken ct);
}

/// <summary>A message stored in a queue, as a browsing transport returns it.</summary>
/// <param name="Id">The id of the message in its queue.</param>
/// <param name="MessageType">The alias or type name of the message.</param>
/// <param name="Envelope">The message with its stamps, or <see langword="null"/> when it cannot be deserialized.</param>
/// <param name="StoredAt">When the message entered the queue.</param>
public sealed record StoredMessage(string Id, string MessageType, Envelope? Envelope, DateTimeOffset StoredAt);