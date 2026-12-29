namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// The name of a queue: a named destination on a transport. <see cref="Async"/> and <see cref="Failed"/> are the queues
/// used when none is named; declare any other once, for example in a static class of the application, and use that
/// value in routes and transports instead of repeating the string.
/// </summary>
/// <remarks>
/// The value is what transports store, so renaming the C# member that holds a queue name is safe; changing the value
/// orphans the messages waiting in the old queue. Values are limited to what every transport accepts: 1 to 80 ASCII
/// letters, digits, hyphens or underscores.
/// </remarks>
public sealed record QueueName
{
    private const int MaxLength = 80;

    /// <summary>The value of <see cref="Async"/>, for attributes, which take constants only.</summary>
    public const string AsyncValue = "async";

    /// <summary>The value of <see cref="Failed"/>, for attributes, which take constants only.</summary>
    public const string FailedValue = "failed";

    /// <summary>
    /// <c>async</c>: the queue of messages handled later, by a worker, instead of in the dispatch. Used by
    /// <c>Route&lt;T&gt;().Async()</c> and by a worker or transport added without a queue.
    /// </summary>
    public static QueueName Async { get; } = new(AsyncValue);

    /// <summary>
    /// <c>failed</c>: the queue of messages that failed for good, kept with their error. Used by a failure queue or
    /// transport added without a queue.
    /// </summary>
    public static QueueName Failed { get; } = new(FailedValue);

    /// <summary>Creates a queue name.</summary>
    /// <param name="value">1 to 80 ASCII letters, digits, hyphens or underscores.</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty, too long or has other characters.</exception>
    public QueueName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        if (value.Length > MaxLength || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException(
                $"Queue name '{value}' is invalid: use 1 to {MaxLength} ASCII letters, digits, hyphens or underscores.",
                nameof(value));

        Value = value;
    }

    /// <summary>The name stored by transports.</summary>
    public string Value { get; }

    /// <inheritdoc/>
    public override string ToString() => Value;
}