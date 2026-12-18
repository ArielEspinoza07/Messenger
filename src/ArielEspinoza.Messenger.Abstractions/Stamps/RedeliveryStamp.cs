namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>Marks a message sent again after a failure, with the number of the retry.</summary>
public sealed record RedeliveryStamp : ISendableStamp
{
    /// <summary>Creates a redelivery stamp.</summary>
    /// <param name="retryCount">The number of this retry, starting at 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="retryCount"/> is less than 1.</exception>
    public RedeliveryStamp(int retryCount)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(retryCount, 1);
        RetryCount = retryCount;
    }

    /// <summary>The number of this retry, starting at 1.</summary>
    public int RetryCount { get; }
}