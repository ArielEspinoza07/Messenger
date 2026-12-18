namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>The queues Messenger is configured with, for transports that need them.</summary>
/// <param name="FailureQueue">
/// The queue that receives messages that failed for good, or <see langword="null"/> when there is none. A transport
/// may also move there the messages it cannot deserialize.
/// </param>
public sealed record MessengerQueues(QueueName? FailureQueue);