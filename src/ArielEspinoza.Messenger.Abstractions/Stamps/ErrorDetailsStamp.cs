namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Describes why a message failed, for messages sent to the failure queue.</summary>
public sealed record ErrorDetailsStamp : ISendableStamp
{
    /// <summary>Creates an error details stamp.</summary>
    /// <param name="code">The error code.</param>
    /// <param name="description">The error description.</param>
    /// <param name="queue">The queue the message failed in, where a retry sends it back.</param>
    /// <param name="failedAt">When the message failed for good.</param>
    /// <exception cref="ArgumentException"><paramref name="code"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="description"/> or <paramref name="queue"/> is <see langword="null"/>.</exception>
    public ErrorDetailsStamp(string code, string description, QueueName queue, DateTimeOffset failedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(queue);

        Code = code;
        Description = description;
        Queue = queue;
        FailedAt = failedAt;
    }

    /// <summary>The error code.</summary>
    public string Code { get; }

    /// <summary>The error description.</summary>
    public string Description { get; }

    /// <summary>The queue the message failed in, where a retry sends it back.</summary>
    public QueueName Queue { get; }

    /// <summary>When the message failed for good.</summary>
    public DateTimeOffset FailedAt { get; }
}