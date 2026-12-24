namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// A lock acquired from an <see cref="IMessageLockStore"/>. Release it when the message is handled; disposing it without
/// releasing it releases it too.
/// </summary>
public interface IMessageLock : IAsyncDisposable
{
    /// <summary>The lock key.</summary>
    string Key { get; }

    /// <summary>When the lock expires unless it is released first.</summary>
    DateTimeOffset ExpiresAt { get; }

    /// <summary>Releases the lock, if it is still this one: an expired lock may have been acquired by someone else.</summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// <see langword="true"/> when the lock was released; <see langword="false"/> when it had expired and was no longer
    /// this one, so another message with the same key may have been handled at the same time.
    /// </returns>
    Task<bool> ReleaseAsync(CancellationToken ct = default);
}