namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Marks a message received by a worker, with the queue it came from.</summary>
/// <remarks>Added by the worker, so it does not travel with the message.</remarks>
/// <param name="Queue">The queue the message was received from.</param>
public sealed record ReceivedStamp(QueueName Queue) : IStamp
{
    /// <summary>The queue the message was received from.</summary>
    public QueueName Queue { get; } = Queue ?? throw new ArgumentNullException(nameof(Queue));
}