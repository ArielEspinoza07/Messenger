namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Sends envelopes to the queues of a transport.</summary>
/// <remarks>Implementations throw on infrastructure failures; Messenger turns them into a failed result.</remarks>
public interface IMessageSender
{
    /// <summary>Sends an envelope to a queue, honoring its <see cref="DelayStamp"/> if it has one.</summary>
    /// <param name="queue">The destination queue.</param>
    /// <param name="envelope">The envelope to send.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A task that completes when the transport accepted the envelope.</returns>
    Task SendAsync(QueueName queue, Envelope envelope, CancellationToken ct);
}