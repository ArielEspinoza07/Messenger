namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>A message in the failure queue, as an application reviews it.</summary>
/// <param name="Id">Identifies the message in the failure queue, to retry or discard it.</param>
/// <param name="MessageType">The alias or type name of the message.</param>
/// <param name="Message">The message, or <see langword="null"/> when it cannot be deserialized.</param>
/// <param name="ErrorCode">The code of the error that sent it to the failure queue.</param>
/// <param name="ErrorDescription">The description of that error.</param>
/// <param name="Queue">The queue it failed in, or <see langword="null"/> when it is unknown, as for a message that cannot be deserialized.</param>
/// <param name="FailedAt">When it failed for good.</param>
/// <param name="RetryCount">How many times it was retried before.</param>
public sealed record FailedMessage(
    string Id,
    string MessageType,
    object? Message,
    string ErrorCode,
    string ErrorDescription,
    QueueName? Queue,
    DateTimeOffset FailedAt,
    int RetryCount);