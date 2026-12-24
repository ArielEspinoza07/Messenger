namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// Holds the locks that keep messages declared with <c>WithoutOverlapping</c> from being handled at the same time. Each
/// lock expires, so a worker that stops without releasing it does not hold its key forever.
/// </summary>
public interface IMessageLockStore
{
    /// <summary>Acquires the lock of a key, if no lock that has not expired holds it.</summary>
    /// <param name="key">The lock key: the message type, and the message's key when it has one.</param>
    /// <param name="duration">How long the lock holds unless it is released first; more than zero.</param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>The lock, or <see langword="null"/> when another lock holds the key.</returns>
    Task<IMessageLock?> TryAcquireAsync(string key, TimeSpan duration, CancellationToken ct = default);
}