namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Receives envelopes from the queues of a transport.</summary>
/// <remarks>
/// Delivery is at least once: a received message stays in its queue until it is acknowledged, and comes back if the
/// worker stops before that. Implementations throw on infrastructure failures.
/// </remarks>
public interface IMessageReceiver
{
    /// <summary>Receives messages from a queue until <paramref name="ct"/> is canceled.</summary>
    /// <param name="queue">The queue to receive from.</param>
    /// <param name="ct">A token that stops receiving.</param>
    /// <returns>The received messages, as they arrive.</returns>
    IAsyncEnumerable<IReceivedMessage> ReceiveAsync(QueueName queue, CancellationToken ct);
}

/// <summary>A message received from a queue, which knows how to confirm itself to its transport.</summary>
public interface IReceivedMessage
{
    /// <summary>The received envelope.</summary>
    Envelope Envelope { get; }

    /// <summary>Confirms that the message was processed, so the transport removes it from the queue.</summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A task that completes when the transport confirmed it.</returns>
    Task AckAsync(CancellationToken ct);

    /// <summary>Removes the message from the queue without processing it, for example after sending it elsewhere.</summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A task that completes when the transport removed it.</returns>
    Task RejectAsync(CancellationToken ct);
}