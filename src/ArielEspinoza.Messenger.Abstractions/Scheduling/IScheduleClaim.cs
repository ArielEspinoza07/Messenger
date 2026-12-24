namespace ArielEspinoza.Messenger.Abstractions;

/// <summary>
/// An occurrence claimed by a scheduler. Complete it once its message is sent; disposing it without completing it
/// reverts the claim, so the occurrence is sent again.
/// </summary>
public interface IScheduleClaim : IAsyncDisposable
{
    /// <summary>Makes the claim permanent: the occurrence becomes the entry's last run.</summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A task that completes when the claim is permanent.</returns>
    Task CompleteAsync(CancellationToken ct = default);
}